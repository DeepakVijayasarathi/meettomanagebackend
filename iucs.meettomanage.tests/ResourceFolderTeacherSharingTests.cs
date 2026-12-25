using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.application.Dto.Resources;
using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Entities.Resources;
using iucs.meettomanage.domain.Entities.Users;
using iucs.meettomanage.domain.Enums;
using Xunit;

namespace iucs.meettomanage.tests;

/// <summary>Sharing a resource folder with a teacher directly, with no batch involved.</summary>
public sealed class ResourceFolderTeacherSharingTests : IDisposable
{
    private readonly TestDatabase _db = new();
    private readonly ResourceFolderService _folders;
    private readonly ResourceService _resources;

    public ResourceFolderTeacherSharingTests()
    {
        var audit = new AuditLogService(_db.UnitOfWork, _db.CurrentUser);
        _folders = new ResourceFolderService(_db.UnitOfWork, audit);
        _resources = new ResourceService(_db.UnitOfWork, audit);
    }

    public void Dispose() => _db.Dispose();

    private async Task<(User User, TeacherProfile Profile)> SeedTeacherAsync()
    {
        var user = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
        var profile = new TeacherProfile { UserId = user.Id };
        _db.Context.Add(profile);
        await _db.Context.SaveChangesAsync();
        _db.Context.ChangeTracker.Clear();
        return (user, profile);
    }

    [Fact]
    public async Task Teacher_sees_a_folder_and_its_subfolders_only_while_it_is_shared_with_them()
    {
        var (teacher, profile) = await SeedTeacherAsync();
        var (other, _) = await SeedTeacherAsync();
        var parent = await _folders.CreateAsync(new CreateResourceFolderRequest { Name = "Phonics" });
        var child = await _folders.CreateAsync(new CreateResourceFolderRequest { Name = "Level 1", ParentFolderId = parent.Id });
        var empty = await _folders.CreateAsync(new CreateResourceFolderRequest { Name = "Level 2", ParentFolderId = parent.Id });
        var unshared = await _folders.CreateAsync(new CreateResourceFolderRequest { Name = "Private" });
        var file = new Resource { Title = "Sheet", FileUrl = "k.pdf", FolderId = child.Id };
        _db.Context.Add(file);
        await _db.Context.SaveChangesAsync();
        _db.Context.ChangeTracker.Clear();

        Assert.Empty(await _resources.ListForTeacherUserAsync(teacher.Id, null));
        Assert.Empty(await _resources.ListFoldersForTeacherUserAsync(teacher.Id));

        var share = new SetResourceFolderTeacherAccessRequest { AddTeacherProfileIds = [profile.Id] };
        Assert.Single(await _folders.SetTeacherAccessAsync(parent.Id, teacher.Id, share));
        Assert.Equal(file.Id, Assert.Single(await _resources.ListForTeacherUserAsync(teacher.Id, null)).Id);
        Assert.Equal(file.Id, (await _resources.GetForTeacherDownloadAsync(teacher.Id, file.Id)).Id);
        Assert.Equal(
            new[] { parent.Id, child.Id, empty.Id }.OrderBy(id => id),
            (await _resources.ListFoldersForTeacherUserAsync(teacher.Id)).Select(folder => folder.Id).OrderBy(id => id));
        Assert.Equal(1, (await _folders.ListAsync()).Single(f => f.Id == parent.Id).SharedTeacherCount);
        Assert.Empty(await _resources.ListForTeacherUserAsync(other.Id, null));
        Assert.Empty(await _resources.ListFoldersForTeacherUserAsync(other.Id));
        await Assert.ThrowsAsync<ForbiddenException>(() => _resources.GetForTeacherDownloadAsync(other.Id, file.Id));

        await _folders.SetTeacherAccessAsync(parent.Id, teacher.Id, new SetResourceFolderTeacherAccessRequest { RemoveTeacherProfileIds = [profile.Id] });
        Assert.Empty(await _resources.ListForTeacherUserAsync(teacher.Id, null));
        Assert.Empty(await _resources.ListFoldersForTeacherUserAsync(teacher.Id));

        // Sharing again after removing must work, and a shared folder can still be deleted.
        Assert.Single(await _folders.SetTeacherAccessAsync(parent.Id, teacher.Id, share));
        // A real delete arrives as its own request, with nothing tracked from earlier ones.
        _db.Context.ChangeTracker.Clear();
        await _folders.DeleteAsync(parent.Id, deleteContents: true);
        await _folders.DeleteAsync(unshared.Id);
        Assert.Empty(await _folders.ListAsync());
    }
}
