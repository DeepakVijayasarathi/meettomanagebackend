using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.application.Common.Interfaces;

namespace iucs.meettomanage.api.Services
{
    /// <summary>
    /// Disk-backed storage for uploaded resources and class presentations, selected with
    /// Storage:Provider = "Local" (S3FileStorage is the default). Files land under Storage:LocalPath
    /// with the same flat "{guid}{ext}" keys S3FileStorage uses, so the database never changes when
    /// moving between the two (see StorageMigration).
    ///
    /// It also does everything IDirectUploadStorage needs, the way an object store would: large
    /// files are PUT by the browser in parts to short-lived signed URLs (served by
    /// LocalStorageController) and played back through a signed, seekable read URL. Signatures are
    /// HMACs over the request with Jwt:SigningKey, so a URL can't be forged or reused for another
    /// file and expires on its own.
    ///
    /// IMPORTANT for deploys: Storage:LocalPath must be a mounted host folder. Without one the files
    /// live in the container's writable layer and are lost on the next redeploy -- that's exactly why
    /// the app moved to S3 in the first place.
    /// </summary>
    public class LocalFileStorage : IFileStorage, IDirectUploadStorage
    {
        // Learning-resource types only: worksheets/books/slides, images, audio/video,
        // zipped bundles. Deliberately excludes executables and script/markup types
        // (.exe/.sh/.js/.html/.svg/...) that could be uploaded under a resource's file
        // slot and later served back with a client-supplied Content-Type.
        private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".pdf", ".doc", ".docx", ".ppt", ".pptx", ".xls", ".xlsx", ".txt", ".epub",
            ".jpg", ".jpeg", ".png", ".gif", ".webp",
            ".mp4", ".webm", ".mov", ".mp3", ".wav", ".zip",
        };

        /// <summary>Same part size as S3FileStorage, so the browser's upload code behaves identically.</summary>
        public const long PartSizeBytes = 64L * 1024 * 1024;

        /// <summary>Unfinished multipart uploads live here, one folder per upload, until completed or aborted.</summary>
        private const string PartsFolder = ".multipart";

        private static readonly Regex KeyPattern = new(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,200}$", RegexOptions.Compiled);
        private static readonly Regex UploadIdPattern = new(@"^[a-f0-9]{32}$", RegexOptions.Compiled);

        private readonly string _rootPath;
        private readonly byte[] _signingKey;
        private readonly string? _configuredBaseUrl;
        private readonly IHttpContextAccessor _httpContext;
        private readonly S3FileStorage? _fallback;
        private readonly string _keyPrefix = "";

        /// <param name="fallback">
        /// S3, when it's still configured: a file not found on this server is read from there, so
        /// switching to Local can't break a file that hasn't been synced yet.
        /// </param>
        public LocalFileStorage(IWebHostEnvironment environment, IConfiguration configuration, IHttpContextAccessor httpContext, S3FileStorage? fallback = null)
        {
            _fallback = fallback;
            _rootPath = Path.GetFullPath(configuration["Storage:LocalPath"] is { Length: > 0 } configured
                ? configured
                : Path.Combine(environment.ContentRootPath, "uploads"));
            var signingKey = configuration["Jwt:SigningKey"];
            if (string.IsNullOrWhiteSpace(signingKey) || Encoding.UTF8.GetByteCount(signingKey) < 32)
            {
                throw new InvalidOperationException(
                    "Local file URLs require Jwt:SigningKey to contain at least 32 bytes.");
            }
            _signingKey = Encoding.UTF8.GetBytes(signingKey);
            _configuredBaseUrl = configuration["Api:BaseUrl"]?.TrimEnd('/');
            _httpContext = httpContext;
            if (iucs.meettomanage.application.Common.TenantExecution.Current is { } tenant)
            {
                _rootPath = Path.Combine(_rootPath, tenant.Id.ToString("N"));
                _keyPrefix = tenant.Id.ToString("N") + "-";
                _signingKey = HMACSHA256.HashData(_signingKey, Encoding.UTF8.GetBytes(tenant.Id.ToString("N")));
            }
        }

        public string RootPath => _rootPath;

        /// <summary>
        /// True for a key the portal itself creates (a flat "{guid}{ext}" name). Anything else in the
        /// bucket -- e.g. class recordings under a "recordings/" prefix written by the video server --
        /// isn't a portal upload and is left where it is by the sync.
        /// </summary>
        public static bool IsPortalKey(string key) =>
            KeyPattern.IsMatch(key) && !key.Contains("..", StringComparison.Ordinal);

        /// <summary>True for an upload id this class issued (S3's look nothing like it) -- see RoutingFileStorage.</summary>
        public static bool IsLocalUploadId(string uploadId) => UploadIdPattern.IsMatch(uploadId);

        /// <summary>
        /// Whether the storage folder is a mount from the host (a bind mount or Docker volume), so
        /// files survive a redeploy. Linux only (reads /proc/self/mountinfo); null when it can't tell.
        /// </summary>
        public bool? IsOnMountedVolume()
        {
            try
            {
                const string mountInfo = "/proc/self/mountinfo";
                if (!File.Exists(mountInfo))
                {
                    return null;
                }

                // Field 5 of each line is the mount point; the folder (or a parent of it, other than
                // "/") must be one of them.
                var mountPoints = File.ReadLines(mountInfo)
                    .Select(l => l.Split(' '))
                    .Where(f => f.Length > 4)
                    .Select(f => f[4].Replace("\\040", " "))
                    .Where(p => p != "/")
                    .ToList();
                return mountPoints.Any(p => _rootPath == p || _rootPath.StartsWith(p.TrimEnd('/') + "/", StringComparison.Ordinal));
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Free space on the storage folder's disk, in bytes (null if unknown).</summary>
        public long? FreeBytes()
        {
            try
            {
                Directory.CreateDirectory(_rootPath);
                return new DriveInfo(_rootPath).AvailableFreeSpace;
            }
            catch
            {
                return null;
            }
        }

        public async Task<StoredFile> StoreAsync(
            Stream content,
            string originalFileName,
            CancellationToken cancellationToken = default)
        {
            var key = NewKey(originalFileName);
            RemoveAbandonedUploads();
            var size = await SaveAsync(key, content, cancellationToken);
            return new StoredFile { RelativePath = key, SizeBytes = size };
        }

        /// <summary>Writes a file under an exact key (used by StoreAsync and the S3 -> local migration).</summary>
        public async Task<long> SaveAsync(string key, Stream content, CancellationToken cancellationToken = default)
        {
            var target = PathFor(key);
            Directory.CreateDirectory(_rootPath);
            // Written to a temp name and moved into place, so a half-written file is never served.
            var temp = target + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                await using (var file = File.Create(temp))
                {
                    await content.CopyToAsync(file, cancellationToken);
                }

                File.Move(temp, target, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }

            return new FileInfo(target).Length;
        }

        public Task ReplaceAsync(string key, Stream content, CancellationToken cancellationToken = default) =>
            SaveAsync(key, content, cancellationToken);

        public async Task<Stream?> OpenReadAsync(string relativePath, CancellationToken cancellationToken = default)
        {
            var path = TryPathFor(relativePath);
            if (path is not null && File.Exists(path))
            {
                return File.OpenRead(path);
            }

            // Not copied to this server yet (switched before the sync finished, or uploaded to S3
            // after it): read it from S3 rather than telling the family the file is gone.
            return _fallback is null ? null : await _fallback.OpenReadAsync(relativePath, cancellationToken);
        }

        public async Task<long?> GetSizeAsync(string relativePath, CancellationToken cancellationToken = default)
        {
            var path = TryPathFor(relativePath);
            if (path is not null && File.Exists(path)) return new FileInfo(path).Length;
            return _fallback is null ? null : await _fallback.GetSizeAsync(relativePath, cancellationToken);
        }

        /// <summary>The file's absolute path when it exists, for range-capable serving.</summary>
        public string? ExistingFilePath(string key)
        {
            var path = TryPathFor(key);
            return path is not null && File.Exists(path) ? path : null;
        }

        /// <summary>Every stored file's key (for StorageMigration), skipping in-progress uploads.</summary>
        public IEnumerable<string> ListKeys()
        {
            if (!Directory.Exists(_rootPath))
            {
                yield break;
            }

            foreach (var path in Directory.EnumerateFiles(_rootPath))
            {
                var name = Path.GetFileName(path);
                if (KeyPattern.IsMatch(name) && !name.Contains(".tmp-", StringComparison.Ordinal))
                {
                    yield return name;
                }
            }
        }

        // ---- IDirectUploadStorage ----

        public Task<DirectUploadSession> StartMultipartAsync(string originalFileName, string? contentType, CancellationToken cancellationToken = default)
        {
            var key = NewKey(originalFileName);
            RemoveAbandonedUploads();
            var uploadId = Guid.NewGuid().ToString("N");
            var folder = PartsFolderFor(uploadId);
            Directory.CreateDirectory(folder);
            // The key this upload belongs to, checked on every part and on completion.
            File.WriteAllText(Path.Combine(folder, "key"), key);
            return Task.FromResult(new DirectUploadSession { Key = key, UploadId = uploadId, PartSizeBytes = PartSizeBytes });
        }

        public IReadOnlyList<PresignedPart> GetPartUrls(string key, string uploadId, IEnumerable<int> partNumbers)
        {
            EnsureUploadBelongsTo(uploadId, key);
            var expires = DateTimeOffset.UtcNow.AddHours(2).ToUnixTimeSeconds(); // long enough for one 64 MB part on a slow line
            return partNumbers.Distinct().Select(n => new PresignedPart
            {
                PartNumber = n,
                Url = $"{BaseUrl()}/api/storage/local/parts/{uploadId}/{n}?key={Uri.EscapeDataString(key)}&exp={expires}" +
                      $"&sig={Sign(PartPayload(uploadId, key, n, expires))}",
            }).ToList();
        }

        /// <summary>Saves one uploaded part (called by LocalStorageController once the URL's signature checks out); returns its ETag.</summary>
        public async Task<string> SavePartAsync(string uploadId, string key, int partNumber, Stream content, CancellationToken cancellationToken)
        {
            EnsureUploadBelongsTo(uploadId, key);
            if (partNumber is < 1 or > 10_000)
            {
                throw new DomainValidationException("Invalid part number.");
            }

            var target = Path.Combine(PartsFolderFor(uploadId), $"part-{partNumber:D5}");
            var temp = target + ".tmp";
            using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
            long written = 0;
            await using (var file = File.Create(temp))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await content.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    written += read;
                    if (written > PartSizeBytes)
                    {
                        throw new DomainValidationException("This part is larger than the agreed part size.");
                    }

                    md5.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                }
            }

            File.Move(temp, target, overwrite: true);
            return $"\"{Convert.ToHexString(md5.GetHashAndReset()).ToLowerInvariant()}\"";
        }

        public Task<IReadOnlyList<UploadedPart>> ListPartsAsync(string key, string uploadId, CancellationToken cancellationToken = default)
        {
            if (!UploadIdPattern.IsMatch(uploadId) || !Directory.Exists(PartsFolderFor(uploadId)))
            {
                return Task.FromResult<IReadOnlyList<UploadedPart>>([]);
            }

            EnsureUploadBelongsTo(uploadId, key);
            var parts = Directory.EnumerateFiles(PartsFolderFor(uploadId), "part-*")
                .Select(Path.GetFileName)
                .Where(name => name is not null && !name.EndsWith(".tmp", StringComparison.Ordinal))
                .Select(name => int.TryParse(name!["part-".Length..], out var n) ? n : 0)
                .Where(n => n > 0)
                .OrderBy(n => n)
                // Only the part number matters for joining local parts.
                .Select(n => new UploadedPart { PartNumber = n, ETag = string.Empty })
                .ToList();
            return Task.FromResult<IReadOnlyList<UploadedPart>>(parts);
        }

        public async Task<long> CompleteMultipartAsync(string key, string uploadId, IReadOnlyList<UploadedPart> parts, CancellationToken cancellationToken = default)
        {
            EnsureUploadBelongsTo(uploadId, key);
            var folder = PartsFolderFor(uploadId);
            var ordered = parts.Select(p => p.PartNumber).Distinct().OrderBy(n => n).ToList();
            if (ordered.Count == 0 || ordered[0] != 1 || ordered[^1] != ordered.Count)
            {
                throw new DomainValidationException("The upload is missing parts -- please try uploading the file again.");
            }

            var target = PathFor(key);
            var temp = target + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                await using (var output = File.Create(temp))
                {
                    foreach (var n in ordered)
                    {
                        var partPath = Path.Combine(folder, $"part-{n:D5}");
                        if (!File.Exists(partPath))
                        {
                            throw new DomainValidationException($"Part {n} of the upload never arrived -- please try uploading the file again.");
                        }

                        await using var part = File.OpenRead(partPath);
                        await part.CopyToAsync(output, cancellationToken);
                    }
                }

                File.Move(temp, target, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }

            Directory.Delete(folder, recursive: true);
            return new FileInfo(target).Length;
        }

        public Task AbortMultipartAsync(string key, string uploadId, CancellationToken cancellationToken = default)
        {
            if (UploadIdPattern.IsMatch(uploadId) && Directory.Exists(PartsFolderFor(uploadId)))
            {
                Directory.Delete(PartsFolderFor(uploadId), recursive: true);
            }

            return Task.CompletedTask;
        }

        public string GetReadUrl(string key, TimeSpan validFor, string? contentType)
        {
            if (_fallback is not null && ExistingFilePath(key) is null)
            {
                return _fallback.GetReadUrl(key, validFor, contentType); // still only in S3 (see OpenReadAsync)
            }

            var expires = DateTimeOffset.UtcNow.Add(validFor).ToUnixTimeSeconds();
            var type = contentType ?? string.Empty;
            return $"{BaseUrl()}/api/storage/local/files/{Uri.EscapeDataString(key)}?exp={expires}" +
                   (type.Length > 0 ? $"&ct={Uri.EscapeDataString(type)}" : string.Empty) +
                   $"&sig={Sign(ReadPayload(key, expires, type))}";
        }

        // ---- signatures (checked by LocalStorageController) ----

        public bool IsValidPartSignature(string uploadId, string key, int partNumber, long expires, string? signature) =>
            NotExpired(expires) && SignatureMatches(PartPayload(uploadId, key, partNumber, expires), signature);

        public bool IsValidReadSignature(string key, long expires, string? contentType, string? signature) =>
            NotExpired(expires) && SignatureMatches(ReadPayload(key, expires, contentType ?? string.Empty), signature);

        private static string PartPayload(string uploadId, string key, int partNumber, long expires) => $"put|{uploadId}|{key}|{partNumber}|{expires}";

        private static string ReadPayload(string key, long expires, string contentType) => $"get|{key}|{expires}|{contentType}";

        private static bool NotExpired(long expires) => DateTimeOffset.UtcNow.ToUnixTimeSeconds() <= expires;

        private string Sign(string payload) =>
            Convert.ToHexString(HMACSHA256.HashData(_signingKey, Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();

        private bool SignatureMatches(string payload, string? signature) =>
            signature is not null
            && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Sign(payload)), Encoding.ASCII.GetBytes(signature.ToLowerInvariant()));

        // ---- helpers ----

        /// <summary>
        /// Links point back at this API. The current request's own host (behind the proxy, via the
        /// forwarded headers) is preferred so UAT and live each link to themselves; Api:BaseUrl is
        /// the fallback outside a request.
        /// </summary>
        private string BaseUrl()
        {
            var request = _httpContext.HttpContext?.Request;
            if (request is not null && request.Host.HasValue)
            {
                return iucs.meettomanage.application.Common.TenantExecution.Url($"{request.Scheme}://{request.Host}{request.PathBase}");
            }

            return iucs.meettomanage.application.Common.TenantExecution.Url(_configuredBaseUrl ?? string.Empty);
        }

        private string NewKey(string originalFileName)
        {
            var extension = Path.GetExtension(originalFileName);
            if (string.IsNullOrEmpty(extension) || !AllowedExtensions.Contains(extension))
            {
                throw new DomainValidationException(
                    $"File type '{extension}' is not allowed. Supported types: " +
                    string.Join(", ", AllowedExtensions.OrderBy(e => e)) + ".");
            }

            return $"{_keyPrefix}{Guid.NewGuid():N}{extension.ToLowerInvariant()}";
        }

        private string PathFor(string key) =>
            TryPathFor(key) ?? throw new DomainValidationException("Invalid file name.");

        /// <summary>Keys are flat file names; anything else (folders, "..") is refused so a key can never point outside the storage folder.</summary>
        private string? TryPathFor(string key)
        {
            if (string.IsNullOrWhiteSpace(key) || !KeyPattern.IsMatch(key) || key.Contains("..", StringComparison.Ordinal))
            {
                return null;
            }

            var path = Path.GetFullPath(Path.Combine(_rootPath, key));
            return path.StartsWith(_rootPath + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? path : null;
        }

        private string PartsFolderFor(string uploadId) => Path.Combine(_rootPath, PartsFolder, uploadId);

        /// <summary>
        /// An upload whose tab was closed midway never completes or aborts, and its parts (up to many
        /// GB) would sit on disk forever. Part URLs live 2 hours, so a folder untouched for a day is
        /// dead; cleared whenever a new upload starts.
        /// </summary>
        private void RemoveAbandonedUploads()
        {
            try
            {
                var cutoff = DateTime.UtcNow.AddDays(-1);

                // Half-written temp files from a save interrupted by a crash or restart.
                if (Directory.Exists(_rootPath))
                {
                    foreach (var temp in Directory.EnumerateFiles(_rootPath, "*.tmp-*"))
                    {
                        if (File.GetLastWriteTimeUtc(temp) < cutoff)
                        {
                            File.Delete(temp);
                        }
                    }
                }

                var parts = Path.Combine(_rootPath, PartsFolder);
                if (!Directory.Exists(parts))
                {
                    return;
                }

                foreach (var folder in Directory.EnumerateDirectories(parts))
                {
                    var lastTouched = Directory.EnumerateFiles(folder)
                        .Select(File.GetLastWriteTimeUtc)
                        .DefaultIfEmpty(Directory.GetLastWriteTimeUtc(folder))
                        .Max();
                    if (lastTouched < cutoff)
                    {
                        Directory.Delete(folder, recursive: true);
                    }
                }
            }
            catch (IOException)
            {
                // best effort -- a folder in use is simply tried again next time
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        private void EnsureUploadBelongsTo(string uploadId, string key)
        {
            var marker = UploadIdPattern.IsMatch(uploadId) ? Path.Combine(PartsFolderFor(uploadId), "key") : null;
            if (marker is null || !File.Exists(marker) || File.ReadAllText(marker) != key)
            {
                throw new DomainValidationException("This upload has expired or doesn't exist -- please start the upload again.");
            }
        }
    }
}
