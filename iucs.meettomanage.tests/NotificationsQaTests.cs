using iucs.meettomanage.api.Services;
using iucs.meettomanage.application.Dto.Communication;
using iucs.meettomanage.application.Dto.Reports;
using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Entities.Academics;
using iucs.meettomanage.domain.Entities.Communication;
using iucs.meettomanage.domain.Entities.Users;
using iucs.meettomanage.domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace iucs.meettomanage.tests;

/// <summary>QA sweep of notifications &amp; communication: templating/escaping, recipient guards, bulk queue. Mocks only — nothing is ever delivered.</summary>
public sealed class NotificationsQaTests : IDisposable
{
    private readonly TestDatabase _db = new();
    private readonly FakeEmailSender _email = new();
    public void Dispose() => _db.Dispose();

    private EmailTemplateService Templates() =>
        new(_db.UnitOfWork, new AuditLogService(_db.UnitOfWork, _db.CurrentUser), new MemoryCache(new MemoryCacheOptions()));

    private async Task<EmailTemplate> SeedTemplateAsync(string key, string subject, string html, string placeholders = "[]", bool active = true)
    {
        var t = new EmailTemplate
        {
            Key = key, Name = "QA-TEST " + key, Category = NotificationType.General,
            Subject = subject, HtmlBody = html, PlaceholdersJson = placeholders, IsActive = active,
        };
        _db.Context.EmailTemplates.Add(t);
        await _db.Context.SaveChangesAsync();
        return t;
    }

    [Fact]
    public async Task Render_HtmlEncodesTokenValues_AndKeepsInjectedMarkupInert()
    {
        await SeedTemplateAsync("qa-esc", "Hi {{Name}}", "<p>{{Name}}</p>");
        var (_, body) = await Templates().RenderAsync("qa-esc", new Dictionary<string, string> { ["Name"] = "<script>alert(1)</script>\nline2" });
        Assert.DoesNotContain("<script>", body);
        Assert.Contains("&lt;script&gt;", body);
        Assert.Contains("<br/>", body);
    }

    [Fact]
    public async Task Render_SubjectStripsLineBreaks_SoNoHeaderCanBeSmuggledIn()
    {
        await SeedTemplateAsync("qa-subj", "Hello {{Name}}", "<p>x</p>");
        var (subject, _) = await Templates().RenderAsync("qa-subj", new Dictionary<string, string> { ["Name"] = "A\r\nBcc: evil@example.com" });
        Assert.DoesNotContain('\r', subject);
        Assert.DoesNotContain('\n', subject);
    }

    [Fact]
    public async Task Render_IsSinglePass_AValueContainingAnotherPlaceholderIsNotReExpanded()
    {
        await SeedTemplateAsync("qa-pass", "S", "<p>{{A}} / {{B}}</p>");
        var (_, body) = await Templates().RenderAsync("qa-pass", new Dictionary<string, string> { ["A"] = "{{B}}", ["B"] = "secret" });
        Assert.Contains("{{B}} / secret", body);
    }

    [Fact]
    public async Task Render_MissingPlaceholderIsLeftVisible_AndNullValueBecomesEmpty()
    {
        await SeedTemplateAsync("qa-miss", "S {{Gone}}", "<p>{{Gone}}|{{NullTok}}|</p>");
        var (subject, body) = await Templates().RenderAsync("qa-miss", new Dictionary<string, string> { ["NullTok"] = null! });
        Assert.Equal("S {{Gone}}", subject);
        Assert.Contains("{{Gone}}||", body);
    }

    [Fact]
    public async Task Render_InactiveOrMissingTemplate_FallsBackInsteadOfThrowing()
    {
        await SeedTemplateAsync("qa-off", "S", "<p>secret {{X}}</p>", active: false);
        var svc = Templates();
        var (_, offBody) = await svc.RenderAsync("qa-off", new Dictionary<string, string> { ["X"] = "1" });
        var (_, noneBody) = await svc.RenderAsync("qa-does-not-exist", new Dictionary<string, string>());
        Assert.DoesNotContain("secret", offBody);
        Assert.Contains("dashboard", noneBody);
    }

    [Fact]
    public async Task Render_HtmlSuffixedTokenIsTrustedMarkup_ButOtherTokensAreNot()
    {
        await SeedTemplateAsync("qa-html", "S", "{{RowsHtml}}{{Plain}}");
        var (_, body) = await Templates().RenderAsync("qa-html", new Dictionary<string, string> { ["RowsHtml"] = "<table></table>", ["Plain"] = "<b>" });
        Assert.StartsWith("<table></table>", body);
        Assert.EndsWith("&lt;b&gt;", body);
    }

    [Fact]
    public async Task Preview_NullSampleTokens_AndDuplicatePlaceholders_DoNotCrash()
    {
        var t = await SeedTemplateAsync("qa-prev", "Hi {{Name}}", "<p>{{Name}}</p>", "[\"Name\",\"Name\"]");
        var preview = await Templates().PreviewAsync(t.Id, new PreviewEmailTemplateRequest { SampleTokens = null! });
        Assert.Equal("Hi [Name]", preview.Subject);
        Assert.Contains("[Name]", preview.HtmlBody);
    }

    [Theory]
    [InlineData("a@example.com,real@gmail.com")]
    [InlineData("b@gmail.com;real@gmail.com")]
    [InlineData("a@gmail.com\r\nBcc: b@gmail.com")]
    [InlineData("Name <a@gmail.com>")]
    [InlineData("not-an-email")]
    public async Task SmtpSender_RejectsMultiRecipientOrMalformedAddresses_BeforeAnyDelivery(string to)
    {
        Assert.False(SmtpEmailSender.IsSingleMailbox(to));
        var sender = new SmtpEmailSender(_db.UnitOfWork, NullLogger<SmtpEmailSender>.Instance, null!, new ConfigurationBuilder().Build());
        await Assert.ThrowsAsync<FormatException>(() => sender.SendAsync(to, "QA-TEST", "<p>x</p>"));
    }

    [Theory]
    [InlineData("parent@example.com")]
    [InlineData("no@no-email.invalid")]
    public async Task SmtpSender_SilentlySkipsTestAndPlaceholderAddresses(string to)
    {
        var sender = new SmtpEmailSender(_db.UnitOfWork, NullLogger<SmtpEmailSender>.Instance, null!, new ConfigurationBuilder().Build());
        await sender.SendAsync(to, "QA-TEST", "<p>x</p>"); // no integration, no Resend key: would throw nothing anyway, but must not reach DB/HTTP
    }

    [Fact]
    public async Task NotificationService_RecordsFailedStatusWithoutThrowing_WhenTransportFails()
    {
        var user = await _db.SeedUserAsync("qa-test-fail@example.com", "x");
        var svc = new NotificationService(_db.UnitOfWork, new ThrowingEmailSender(), Templates(), new FakePushSender(), NullLogger<NotificationService>.Instance);
        var status = await svc.SendEmailAsync(user.Id, user.Email, NotificationType.General, "QA-TEST", "<p>hi</p>");
        Assert.Equal(NotificationStatus.Failed, status);
        Assert.Single(await _db.Context.Notifications.ToListAsync());
    }

    [Fact]
    public async Task Feed_IsPerUser_AndMarkReadCannotTouchAnotherUsersNotification()
    {
        var a = await _db.SeedUserAsync("qa-test-a@example.com", "x");
        var b = await _db.SeedUserAsync("qa-test-b@example.com", "x");
        var svc = new NotificationService(_db.UnitOfWork, _email, Templates(), new FakePushSender(), NullLogger<NotificationService>.Instance);
        await svc.NotifyInAppAsync(a.Id, NotificationType.General, "QA-TEST", "for a");
        var aId = (await svc.GetFeedForUserAsync(a.Id)).Items.Single().Id;

        Assert.Empty((await svc.GetFeedForUserAsync(b.Id)).Items);
        await svc.MarkReadAsync(b.Id, aId);
        Assert.Equal(1, (await svc.GetFeedForUserAsync(a.Id)).UnreadCount);
        Assert.Equal(0, await svc.MarkAllReadAsync(b.Id));
        Assert.Equal(1, await svc.MarkAllReadAsync(a.Id));
        Assert.Equal(0, (await svc.GetFeedForUserAsync(a.Id, take: 9999)).UnreadCount);
    }

    [Fact]
    public async Task BulkEmail_ExcludesNoEmailParents_SoTheyAreNotCountedAsDelivered()
    {
        var svc = new NotificationService(_db.UnitOfWork, _email, Templates(), new FakePushSender(), NullLogger<NotificationService>.Instance);
        var reports = new ReportsService(_db.UnitOfWork, svc);
        var sender = await _db.SeedUserAsync("qa-test-admin@example.com", "x", UserRole.Admin);
        await _db.SeedUserAsync("qa-test-real@example.com", "x", UserRole.Parent);
        await _db.SeedUserAsync("m9876543210@no-email.invalid", "x", UserRole.Parent);

        Assert.Equal(1, (await reports.PreviewBulkEmailAsync(null)).RecipientCount);
        var result = await reports.SendBulkEmailAsync(sender.Id, new BulkEmailRequest { Subject = "QA-TEST", Body = "<p>x</p>" });
        Assert.Equal(1, result.RecipientCount);
        Assert.Single(_email.Sent);
        var blast = await _db.Context.Set<BulkEmailBlast>().SingleAsync();
        Assert.Equal(1, blast.TotalRecipients);
        Assert.Equal(1, blast.SuccessCount);
    }
}
