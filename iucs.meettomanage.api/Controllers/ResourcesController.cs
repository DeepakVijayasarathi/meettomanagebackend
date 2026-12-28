using System.Security.Claims;
using iucs.meettomanage.api.Auth;
using iucs.meettomanage.api.Services;
using iucs.meettomanage.api.Tenancy;
using iucs.meettomanage.application.Common;
using iucs.meettomanage.application.Common.Interfaces;
using iucs.meettomanage.application.Dto.Resources;
using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace iucs.meettomanage.api.Controllers
{
    [ApiController]
    [Route("api/resources")]
    public class ResourcesController : ControllerBase
    {
        private const long MaxUploadBytes = 100 * 1024 * 1024;

        // Browser-to-bucket uploads (recordings) skip the API's body limit entirely; this is just a sanity cap.
        private const long MaxLargeUploadBytes = 20L * 1024 * 1024 * 1024;

        // Keys are always server-generated as <32 hex><ext>, prefixed "<tenant id>-" in multi-tenant
        // mode; anything else (including another tenant's key) is not one of ours.
        private static readonly System.Text.RegularExpressions.Regex StoredKeyPattern =
            new(@"^(?<tenant>[0-9a-f]{32}-)?[0-9a-f]{32}\.[a-z0-9]{2,5}$", System.Text.RegularExpressions.RegexOptions.Compiled);

        private bool IsOwnStoredKey(string key)
        {
            var match = StoredKeyPattern.Match(key);
            var tenantId = HttpContext.RequestServices.GetService<TenantContext>()?.TenantId;
            var expected = tenantId is { } id ? id.ToString("N") + "-" : "";
            return match.Success && match.Groups["tenant"].Value == expected;
        }

        private readonly IResourceService _resourceService;
        private readonly IFileStorage _fileStorage;
        private readonly IDirectUploadStorage _directUploads;
        private readonly SlidePdfConverter _slides;

        public ResourcesController(IResourceService resourceService, IFileStorage fileStorage, IDirectUploadStorage directUploads, SlidePdfConverter slides)
        {
            _slides = slides;
            _resourceService = resourceService;
            _fileStorage = fileStorage;
            _directUploads = directUploads;
        }

        // Admin console only: Teacher and Parent also carry ContentAccessManagement:View
        // (they need SOME grant in that module to reach their own scoped /mine and portal
        // routes), so HasPermission alone doesn't exclude them from this unscoped,
        // see/download-everything screen — the role check is what actually does. AdmissionTeam
        // is included deliberately (not just SubAdmin): it's a distinct backend role from
        // SubAdmin for real delegated-portal accounts (confirmed live), and /admission/resources
        // already exists in the menu system for any admin who grants ContentAccessManagement to
        // an admission account — without it here that account would 403 on the whole page.
        [HttpGet]
        [Authorize(Roles = $"{nameof(UserRole.Admin)},{nameof(UserRole.SubAdmin)},{nameof(UserRole.AdmissionTeam)}")]
        [HasPermission(PermissionModule.ContentAccessManagement, PermissionAction.View)]
        public async Task<ActionResult<IReadOnlyList<ResourceDto>>> List(
            [FromQuery] ResourceType? type,
            CancellationToken cancellationToken)
        {
            return Ok(await _resourceService.ListAsync(type, cancellationToken));
        }

        /// <summary>Teacher portal: resources tied to the signed-in teacher's own batches/courses.</summary>
        [HttpGet("mine")]
        [Authorize(Roles = nameof(UserRole.Teacher))]
        [AcademyFeaturePath("resources", "classes")]
        public async Task<ActionResult<IReadOnlyList<ResourceDto>>> Mine(
            [FromQuery] ResourceType? type,
            CancellationToken cancellationToken)
        {
            var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
            return Ok(await _resourceService.ListForTeacherUserAsync(userId, type, cancellationToken));
        }

        /// <summary>Teacher portal: folders shared with this teacher, including empty folders and their ancestors.</summary>
        [HttpGet("mine/folders")]
        [Authorize(Roles = nameof(UserRole.Teacher))]
        [AcademyFeaturePath("resources", "classes")]
        public async Task<ActionResult<IReadOnlyList<TeacherResourceFolderDto>>> MineFolders(CancellationToken cancellationToken)
        {
            var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
            return Ok(await _resourceService.ListFoldersForTeacherUserAsync(userId, cancellationToken));
        }

        /// <summary>Teacher portal: upload a resource to one of the teacher's own batches.</summary>
        [HttpPost("mine")]
        [Authorize(Roles = nameof(UserRole.Teacher))]
        [AcademyFeaturePath("resources")]
        [RequestSizeLimit(MaxUploadBytes)]
        public async Task<ActionResult<ResourceDto>> UploadMine(
            [FromForm] CreateResourceRequest request,
            IFormFile file,
            CancellationToken cancellationToken)
        {
            if (file.Length == 0)
            {
                return BadRequest(new ProblemDetails { Status = 400, Title = "Bad Request", Detail = "The uploaded file is empty." });
            }

            await using var stream = file.OpenReadStream();
            var stored = await _fileStorage.StoreAsync(stream, file.FileName, cancellationToken);
            var mimeType = string.IsNullOrWhiteSpace(file.ContentType) ? null : file.ContentType;

            var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
            var resource = await _resourceService.CreateForTeacherUserAsync(
                userId, request, stored.RelativePath, mimeType, stored.SizeBytes, cancellationToken);

            return CreatedAtAction(nameof(Mine), null, resource);
        }

        /// <summary>Teacher portal: download a resource the teacher owns (403 otherwise).</summary>
        [HttpGet("{id:guid}/mine/download")]
        [Authorize(Roles = nameof(UserRole.Teacher))]
        [AcademyFeaturePath("resources", "classes")]
        public async Task<IActionResult> DownloadMine(Guid id, CancellationToken cancellationToken, [FromQuery] bool asPdf = false)
        {
            var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
            var resource = await _resourceService.GetForTeacherDownloadAsync(userId, id, cancellationToken);
            if (asPdf && await SlidesAsPdfAsync(resource.FileUrl, resource.Title, cancellationToken) is { } pdf) return pdf;
            var stream = await _fileStorage.OpenReadAsync(resource.FileUrl, cancellationToken);

            if (stream is null)
            {
                return NotFound(new ProblemDetails { Status = 404, Title = "Not Found", Detail = "The stored file is missing." });
            }

            var mimeType = string.IsNullOrWhiteSpace(resource.MimeType) ? "application/octet-stream" : resource.MimeType;
            return File(stream, mimeType, $"{resource.Title}{Path.GetExtension(resource.FileUrl)}");
        }

        /// <summary>Files a registered class recording into a Content and Resources folder by
        /// reference (no copy), so it can be shared to many parents/batches like any other file.</summary>
        [HttpPost("from-recording")]
        [Authorize(Roles = $"{nameof(UserRole.Admin)},{nameof(UserRole.SubAdmin)},{nameof(UserRole.AdmissionTeam)}")]
        [HasPermission(PermissionModule.ContentAccessManagement, PermissionAction.Create)]
        public async Task<ActionResult<ResourceDto>> AddFromRecording(AddRecordingResourceRequest request, CancellationToken cancellationToken)
        {
            return Ok(await _resourceService.CreateFromRecordingAsync(request, cancellationToken));
        }

        [HttpPost]
        [Authorize(Roles = $"{nameof(UserRole.Admin)},{nameof(UserRole.SubAdmin)},{nameof(UserRole.AdmissionTeam)}")]
        [HasPermission(PermissionModule.ContentAccessManagement, PermissionAction.Create)]
        [RequestSizeLimit(MaxUploadBytes)]
        public async Task<ActionResult<ResourceDto>> Upload(
            [FromForm] CreateResourceRequest request,
            IFormFile file,
            CancellationToken cancellationToken)
        {
            if (file.Length == 0)
            {
                return BadRequest(new ProblemDetails { Status = 400, Title = "Bad Request", Detail = "The uploaded file is empty." });
            }

            await using var stream = file.OpenReadStream();
            var stored = await _fileStorage.StoreAsync(stream, file.FileName, cancellationToken);

            // Browsers/clients may send an empty Content-Type on the file part;
            // never persist "" (as opposed to null) or the download response fails to set one.
            var mimeType = string.IsNullOrWhiteSpace(file.ContentType) ? null : file.ContentType;
            var resource = await _resourceService.CreateAsync(
                request, stored.RelativePath, mimeType, stored.SizeBytes, cancellationToken);

            return CreatedAtAction(nameof(List), null, resource);
        }

        // ---- Large uploads (recordings): the browser sends parts straight to the bucket ----

        /// <summary>Starts a multipart upload; the client then PUTs each part to a presigned URL.</summary>
        [HttpPost("uploads")]
        [Authorize(Roles = $"{nameof(UserRole.Admin)},{nameof(UserRole.SubAdmin)},{nameof(UserRole.AdmissionTeam)}")]
        [HasPermission(PermissionModule.ContentAccessManagement, PermissionAction.Create)]
        public async Task<ActionResult<LargeUploadDto>> StartLargeUpload(StartLargeUploadRequest request, CancellationToken cancellationToken)
        {
            if (request.SizeBytes > MaxLargeUploadBytes)
            {
                return BadRequest(new ProblemDetails { Status = 400, Title = "Bad Request", Detail = "That file is larger than the 20 GB limit." });
            }

            var upload = await _directUploads.StartMultipartAsync(request.FileName, request.ContentType, cancellationToken);
            return Ok(new LargeUploadDto
            {
                Key = upload.Key,
                UploadId = upload.UploadId,
                PartSizeBytes = upload.PartSizeBytes,
                TotalParts = (int)Math.Ceiling(request.SizeBytes / (double)upload.PartSizeBytes),
            });
        }

        [HttpPost("uploads/parts")]
        [Authorize(Roles = $"{nameof(UserRole.Admin)},{nameof(UserRole.SubAdmin)},{nameof(UserRole.AdmissionTeam)}")]
        [HasPermission(PermissionModule.ContentAccessManagement, PermissionAction.Create)]
        public ActionResult<IReadOnlyList<LargeUploadPartUrlDto>> LargeUploadPartUrls(LargeUploadPartsRequest request)
        {
            if (!IsOwnStoredKey(request.Key) || request.PartNumbers.Any(n => n < 1 || n > 10000))
            {
                return BadRequest(new ProblemDetails { Status = 400, Title = "Bad Request", Detail = "Invalid upload reference." });
            }

            return Ok(_directUploads.GetPartUrls(request.Key, request.UploadId, request.PartNumbers)
                .Select(p => new LargeUploadPartUrlDto { PartNumber = p.PartNumber, Url = p.Url }).ToList());
        }

        /// <summary>Stitches the uploaded parts together and creates the resource, exactly like a normal upload.</summary>
        [HttpPost("uploads/complete")]
        [Authorize(Roles = $"{nameof(UserRole.Admin)},{nameof(UserRole.SubAdmin)},{nameof(UserRole.AdmissionTeam)}")]
        [HasPermission(PermissionModule.ContentAccessManagement, PermissionAction.Create)]
        public async Task<ActionResult<ResourceDto>> CompleteLargeUpload(CompleteLargeUploadRequest request, CancellationToken cancellationToken)
        {
            if (!IsOwnStoredKey(request.Key))
            {
                return BadRequest(new ProblemDetails { Status = 400, Title = "Bad Request", Detail = "Invalid upload reference." });
            }

            var size = await _directUploads.CompleteMultipartAsync(
                request.Key,
                request.UploadId,
                request.Parts.Select(p => new UploadedPart { PartNumber = p.PartNumber, ETag = p.ETag }).ToList(),
                cancellationToken);
            var mimeType = string.IsNullOrWhiteSpace(request.ContentType) ? null : request.ContentType;
            var resource = await _resourceService.CreateAsync(request, request.Key, mimeType, size, cancellationToken);
            return CreatedAtAction(nameof(List), null, resource);
        }

        [HttpPost("uploads/abort")]
        [Authorize(Roles = $"{nameof(UserRole.Admin)},{nameof(UserRole.SubAdmin)},{nameof(UserRole.AdmissionTeam)}")]
        [HasPermission(PermissionModule.ContentAccessManagement, PermissionAction.Create)]
        public async Task<IActionResult> AbortLargeUpload(AbortLargeUploadRequest request, CancellationToken cancellationToken)
        {
            if (!IsOwnStoredKey(request.Key))
            {
                return BadRequest(new ProblemDetails { Status = 400, Title = "Bad Request", Detail = "Invalid upload reference." });
            }

            await _directUploads.AbortMultipartAsync(request.Key, request.UploadId, cancellationToken);
            return NoContent();
        }

        /// <summary>A presentation as a PDF for the in-class viewer; null sends the original file instead.</summary>
        private async Task<IActionResult?> SlidesAsPdfAsync(string fileKey, string title, CancellationToken cancellationToken)
        {
            if (!SlidePdfConverter.CanConvert(fileKey)) return null;
            var pdf = await _slides.ConvertAsync(fileKey, () => _fileStorage.OpenReadAsync(fileKey, cancellationToken), cancellationToken);
            return pdf is null ? null : File(pdf, "application/pdf", $"{title}.pdf");
        }

        [HttpGet("{id:guid}/download")]
        [Authorize(Roles = $"{nameof(UserRole.Admin)},{nameof(UserRole.SubAdmin)},{nameof(UserRole.AdmissionTeam)}")]
        [HasPermission(PermissionModule.ContentAccessManagement, PermissionAction.View)]
        public async Task<IActionResult> Download(Guid id, CancellationToken cancellationToken, [FromQuery] bool asPdf = false)
        {
            var resource = await _resourceService.GetForDownloadAsync(id, cancellationToken);

            // A recording filed into Resources by reference points at the recording's own https
            // URL, not a key in this app's storage — hand that URL back as JSON (the client
            // fetches this with an auth header, which a cross-origin redirect would break).
            if (Uri.TryCreate(resource.FileUrl, UriKind.Absolute, out var external)
                && (external.Scheme == Uri.UriSchemeHttps || external.Scheme == Uri.UriSchemeHttp))
            {
                return Ok(new { externalUrl = external.ToString() });
            }

            if (asPdf && await SlidesAsPdfAsync(resource.FileUrl, resource.Title, cancellationToken) is { } pdf) return pdf;
            var stream = await _fileStorage.OpenReadAsync(resource.FileUrl, cancellationToken);

            if (stream is null)
            {
                return NotFound(new ProblemDetails { Status = 404, Title = "Not Found", Detail = "The stored file is missing." });
            }

            var mimeType = string.IsNullOrWhiteSpace(resource.MimeType) ? "application/octet-stream" : resource.MimeType;
            return File(stream, mimeType, $"{resource.Title}{Path.GetExtension(resource.FileUrl)}");
        }

        /// <summary>
        /// A short-lived direct link to view the file inline. Opening a big PDF by first pulling
        /// every byte through this API into the browser left the new tab blank for as long as that
        /// took (or forever on a slow link); a presigned storage URL streams straight from the
        /// bucket. Null when the file isn't something a browser shows inline (Word, PowerPoint...)
        /// — the client then falls back to /download.
        /// </summary>
        [HttpGet("{id:guid}/view-url")]
        [Authorize(Roles = $"{nameof(UserRole.Admin)},{nameof(UserRole.SubAdmin)},{nameof(UserRole.AdmissionTeam)}")]
        [HasPermission(PermissionModule.ContentAccessManagement, PermissionAction.View)]
        public async Task<ActionResult<ResourceViewUrlDto>> ViewUrl(Guid id, CancellationToken cancellationToken)
        {
            var resource = await _resourceService.GetForDownloadAsync(id, cancellationToken);

            if (Uri.TryCreate(resource.FileUrl, UriKind.Absolute, out var external)
                && (external.Scheme == Uri.UriSchemeHttps || external.Scheme == Uri.UriSchemeHttp))
            {
                return Ok(new ResourceViewUrlDto { Url = external.ToString() });
            }

            var mime = resource.MimeType ?? string.Empty;
            var inline = mime == "application/pdf" || mime.StartsWith("image/") || mime.StartsWith("video/")
                || mime.StartsWith("audio/") || mime == "text/plain";
            if (!inline)
            {
                return Ok(new ResourceViewUrlDto());
            }

            try
            {
                return Ok(new ResourceViewUrlDto { Url = _directUploads.GetReadUrl(resource.FileUrl, ResourceLinkLifetime.For(resource.MimeType), resource.MimeType) });
            }
            catch (NotSupportedException)
            {
                return Ok(new ResourceViewUrlDto());
            }
        }

        [HttpDelete("{id:guid}")]
        [Authorize(Roles = $"{nameof(UserRole.Admin)},{nameof(UserRole.SubAdmin)},{nameof(UserRole.AdmissionTeam)}")]
        [HasPermission(PermissionModule.ContentAccessManagement, PermissionAction.Delete)]
        public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
        {
            await _resourceService.DeleteAsync(id, cancellationToken);
            return NoContent();
        }

        [HttpPut("{id:guid}")]
        [Authorize(Roles = $"{nameof(UserRole.Admin)},{nameof(UserRole.SubAdmin)},{nameof(UserRole.AdmissionTeam)}")]
        [HasPermission(PermissionModule.ContentAccessManagement, PermissionAction.Edit)]
        public async Task<ActionResult<ResourceDto>> Update(
            Guid id,
            UpdateResourceRequest request,
            CancellationToken cancellationToken)
        {
            return Ok(await _resourceService.UpdateAsync(id, request, cancellationToken));
        }

        [HttpPost("{id:guid}/grants")]
        [Authorize(Roles = $"{nameof(UserRole.Admin)},{nameof(UserRole.SubAdmin)},{nameof(UserRole.AdmissionTeam)}")]
        [HasPermission(PermissionModule.ContentAccessManagement, PermissionAction.Edit)]
        public async Task<IActionResult> GrantAccess(
            Guid id,
            GrantResourceAccessRequest request,
            CancellationToken cancellationToken)
        {
            await _resourceService.GrantAccessAsync(id, request, cancellationToken);
            return NoContent();
        }
    }
}
