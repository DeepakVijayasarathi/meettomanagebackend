using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Flows;
using Google.Apis.Auth.OAuth2.Responses;
using Google.Apis.Drive.v3;
using Google.Apis.Services;
using DriveFile = Google.Apis.Drive.v3.Data.File;

namespace iucs.meettomanage.api.Saas;

public sealed record BackupDriveFile(string Id, string Name, long Size, DateTime? CreatedTime, string? Db);

/// <summary>Google Drive access for backups, authenticated as the Google account whose refresh token was saved.</summary>
public sealed class PlatformBackupDrive
{
    private const string Tool = "meettomanage-backup";

    private static DriveService Create(PlatformBackupSettings s)
    {
        var flow = new GoogleAuthorizationCodeFlow(new GoogleAuthorizationCodeFlow.Initializer
        {
            ClientSecrets = new ClientSecrets { ClientId = s.DriveClientId, ClientSecret = s.DriveClientSecret },
            Scopes = [DriveService.Scope.Drive],
        });
        var credential = new UserCredential(flow, "backup", new TokenResponse { RefreshToken = s.DriveRefreshToken });
        return new DriveService(new BaseClientService.Initializer { HttpClientInitializer = credential, ApplicationName = "Meet to Manage backups" });
    }

    /// <summary>Confirms the credentials work and the folder is reachable; returns the folder name.</summary>
    public async Task<string> CheckAsync(PlatformBackupSettings s, CancellationToken ct)
    {
        using var drive = Create(s);
        var get = drive.Files.Get(s.DriveFolderId); get.Fields = "id,name,mimeType"; get.SupportsAllDrives = true;
        var folder = await get.ExecuteAsync(ct);
        if (folder.MimeType != "application/vnd.google-apps.folder") throw new InvalidOperationException("That Drive ID is not a folder.");
        return folder.Name;
    }

    public async Task<string> UploadAsync(PlatformBackupSettings s, string filePath, string name, string db, CancellationToken ct)
    {
        using var drive = Create(s);
        var meta = new DriveFile { Name = name, Parents = [s.DriveFolderId], AppProperties = new Dictionary<string, string> { ["backupDb"] = db, ["backupTool"] = Tool } };
        await using var stream = File.OpenRead(filePath);
        var upload = drive.Files.Create(meta, stream, "application/octet-stream");
        upload.Fields = "id,name,size"; upload.SupportsAllDrives = true;
        var result = await upload.UploadAsync(ct);
        if (result.Status != Google.Apis.Upload.UploadStatus.Completed) throw new InvalidOperationException("Drive upload failed: " + (result.Exception?.Message ?? result.Status.ToString()));
        return upload.ResponseBody.Id;
    }

    public async Task<List<BackupDriveFile>> ListAsync(PlatformBackupSettings s, string? db, CancellationToken ct)
    {
        using var drive = Create(s);
        var list = new List<BackupDriveFile>();
        string? page = null;
        do
        {
            var req = drive.Files.List();
            req.Q = $"'{s.DriveFolderId}' in parents and trashed = false and appProperties has {{ key='backupTool' and value='{Tool}' }}"
                + (db is null ? "" : $" and appProperties has {{ key='backupDb' and value='{db.Replace("'", "")}' }}");
            req.Fields = "nextPageToken, files(id,name,size,createdTime,appProperties)";
            req.OrderBy = "createdTime desc"; req.PageSize = 200; req.PageToken = page;
            req.SupportsAllDrives = true; req.IncludeItemsFromAllDrives = true;
            var res = await req.ExecuteAsync(ct);
            list.AddRange(res.Files.Select(f => new BackupDriveFile(f.Id, f.Name, f.Size ?? 0, f.CreatedTimeDateTimeOffset?.UtcDateTime,
                f.AppProperties is not null && f.AppProperties.TryGetValue("backupDb", out var d) ? d : null)));
            page = res.NextPageToken;
        } while (page is not null);
        return list;
    }

    public async Task DeleteAsync(PlatformBackupSettings s, string id, CancellationToken ct)
    {
        using var drive = Create(s);
        var del = drive.Files.Delete(id); del.SupportsAllDrives = true;
        await del.ExecuteAsync(ct);
    }
}
