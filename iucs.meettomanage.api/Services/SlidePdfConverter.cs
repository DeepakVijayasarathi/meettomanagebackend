using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace iucs.meettomanage.api.Services
{
    /// <summary>
    /// Turns a PowerPoint (or Word / Excel file) into a PDF with LibreOffice, so the platform's viewer
    /// can show it the way it was made (a browser cannot draw these itself). The stored file is never changed.
    /// Results are kept in the temp folder; a replaced resource gets a new key, so it converts again.
    /// </summary>
    public class SlidePdfConverter
    {
        // Word and Excel files too: staff open them to look, which a browser can only do with a PDF.
        private static readonly string[] Extensions = [".ppt", ".pptx", ".pps", ".ppsx", ".odp", ".doc", ".docx", ".xls", ".xlsx"];
        private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

        // One conversion at a time: LibreOffice is heavy and the server also runs live classes.
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly string _program;
        private readonly string _cacheFolder;
        private readonly ILogger<SlidePdfConverter> _logger;

        public SlidePdfConverter(IConfiguration configuration, ILogger<SlidePdfConverter> logger)
        {
            _program = configuration["Slides:Soffice"] ?? "soffice";
            _cacheFolder = configuration["Slides:CacheFolder"] ?? Path.Combine(Path.GetTempPath(), "slide-pdf");
            _logger = logger;
        }

        public static bool CanConvert(string fileKey) =>
            Extensions.Contains(Path.GetExtension(fileKey), StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The PDF for a stored presentation, or null when it cannot be made (LibreOffice missing, or a
        /// file it cannot read) — the caller then sends the original. <paramref name="source"/> is only
        /// opened when there is no cached copy.
        /// </summary>
        public async Task<Stream?> ConvertAsync(string fileKey, Func<Task<Stream?>> source, CancellationToken cancellationToken)
        {
            var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fileKey)));
            var cached = Path.Combine(_cacheFolder, name + ".pdf");
            if (File.Exists(cached)) return File.OpenRead(cached);

            await _gate.WaitAsync(cancellationToken);
            try
            {
                if (File.Exists(cached)) return File.OpenRead(cached);

                var work = Path.Combine(_cacheFolder, "work-" + name);
                Directory.CreateDirectory(work);
                try
                {
                    var input = Path.Combine(work, "in" + Path.GetExtension(fileKey).ToLowerInvariant());
                    await using (var from = await source())
                    {
                        if (from is null) return null;
                        await using var to = File.Create(input);
                        await from.CopyToAsync(to, cancellationToken);
                    }

                    // Not tied to the request: if the viewer gives up, the finished PDF is still wanted next time.
                    if (!await RunAsync(work, input)) return null;

                    var output = Path.Combine(work, "in.pdf");
                    if (!File.Exists(output))
                    {
                        _logger.LogWarning("LibreOffice produced no PDF for {FileKey}", fileKey);
                        return null;
                    }

                    File.Move(output, cached, overwrite: true);
                    return File.OpenRead(cached);
                }
                finally
                {
                    try { Directory.Delete(work, recursive: true); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
            finally
            {
                _gate.Release();
            }
        }

        private async Task<bool> RunAsync(string work, string input)
        {
            var start = new ProcessStartInfo(_program) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var argument in new[]
            {
                // Its own profile folder, so it needs no home directory.
                "-env:UserInstallation=" + new Uri(Path.Combine(work, "profile")).AbsoluteUri,
                "--headless", "--norestore", "--convert-to", "pdf", "--outdir", work, input,
            })
            {
                start.ArgumentList.Add(argument);
            }

            Process process;
            try
            {
                process = Process.Start(start)!;
            }
            catch (Win32Exception ex)
            {
                _logger.LogWarning("Slides are shown unconverted: LibreOffice could not start ({Reason})", ex.Message);
                return false;
            }

            using (process)
            using (var limit = new CancellationTokenSource(Timeout))
            {
                try
                {
                    await process.WaitForExitAsync(limit.Token);
                    return process.ExitCode == 0;
                }
                catch (OperationCanceledException)
                {
                    _logger.LogWarning("LibreOffice took longer than {Timeout} and was stopped", Timeout);
                    process.Kill(entireProcessTree: true);
                    return false;
                }
            }
        }
    }
}
