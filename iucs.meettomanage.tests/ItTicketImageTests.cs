using iucs.meettomanage.api.Controllers;
using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.application.Common.Interfaces;
using iucs.meettomanage.domain.Data;
using iucs.meettomanage.domain.Entities.Saas;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace iucs.meettomanage.tests;

public sealed class ItTicketImageTests : IDisposable
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly MasterDbContext _db;
    private readonly PlatformItTicketsController _controller;
    private readonly MemoryStorage _storage = new();
    private readonly ItTicket _ticket = new() { Number = 1, Title = "Broken", Description = "Broken." };

    public ItTicketImageTests()
    {
        _connection.Open();
        _db = new MasterDbContext(new DbContextOptionsBuilder<MasterDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();
        _db.ItTickets.Add(_ticket);
        _db.SaveChanges();
        _controller = new PlatformItTicketsController(_db) { ControllerContext = new() { HttpContext = new DefaultHttpContext() } };
    }

    public void Dispose() { _db.Dispose(); _connection.Dispose(); }

    private Task<IActionResult> Add(byte[] bytes) =>
        _controller.AddImage(_ticket.Id, new FormFile(new MemoryStream(bytes), 0, bytes.Length, "file", "x.png"), _storage, default);

    private List<string> Saved => _db.ItTickets.AsNoTracking().Single().ImagePaths;

    [Fact]
    public async Task Several_images_are_kept_in_order_and_can_be_read_back()
    {
        await Add(Png);
        await Add([0xFF, 0xD8, 0xFF, 0xE0]);

        Assert.Equal(2, Saved.Count);
        var image = Assert.IsType<FileStreamResult>(await _controller.Image(_ticket.Id, 1, _storage, default));
        Assert.Equal("image/jpeg", image.ContentType);
        await Assert.ThrowsAsync<NotFoundException>(() => _controller.Image(_ticket.Id, 2, _storage, default));
    }

    [Fact]
    public async Task Anything_that_is_not_really_an_image_is_refused()
    {
        await Assert.ThrowsAsync<DomainValidationException>(() => Add("<html></html>"u8.ToArray()));
        Assert.Empty(Saved);
        Assert.Empty(_storage.Files);
    }

    [Fact]
    public async Task A_ticket_takes_no_more_than_five_images()
    {
        for (var i = 0; i < 5; i++) await Add(Png);
        await Assert.ThrowsAsync<DomainValidationException>(() => Add(Png));
        Assert.Equal(5, Saved.Count);
    }

    private sealed class MemoryStorage : IFileStorage
    {
        public Dictionary<string, byte[]> Files { get; } = [];

        public async Task<StoredFile> StoreAsync(Stream content, string originalFileName, CancellationToken cancellationToken = default)
        {
            using var copy = new MemoryStream();
            await content.CopyToAsync(copy, cancellationToken);
            var key = Guid.NewGuid().ToString("N") + Path.GetExtension(originalFileName);
            Files[key] = copy.ToArray();
            return new StoredFile { RelativePath = key, SizeBytes = copy.Length };
        }

        public Task<Stream?> OpenReadAsync(string relativePath, CancellationToken cancellationToken = default) =>
            Task.FromResult<Stream?>(Files.TryGetValue(relativePath, out var bytes) ? new MemoryStream(bytes) : null);
    }
}
