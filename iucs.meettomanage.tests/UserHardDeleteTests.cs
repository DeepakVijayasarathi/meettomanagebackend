using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Entities.Academics;
using iucs.meettomanage.domain.Entities.Admission;
using iucs.meettomanage.domain.Entities.Billing;
using iucs.meettomanage.domain.Entities.Communication;
using iucs.meettomanage.domain.Entities.Learning;
using iucs.meettomanage.domain.Entities.Marketing;
using iucs.meettomanage.domain.Entities.Resources;
using iucs.meettomanage.domain.Entities.Users;
using iucs.meettomanage.domain.Enums;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace iucs.meettomanage.tests;

/// <summary>
/// "Delete All Data" against a student/parent who has a row in every table that points at them.
/// The database enforces those foreign keys, so a table the cascade forgets fails the delete.
/// </summary>
public sealed class UserHardDeleteTests : IDisposable
{
    private readonly TestDatabase _db = new();
    private readonly UserDeletionService _service;

    public UserHardDeleteTests()
    {
        _service = new UserDeletionService(_db.UnitOfWork, new AuditLogService(_db.UnitOfWork, _db.CurrentUser));
    }

    public void Dispose() => _db.Dispose();

    private async Task<(User Parent, Child Child, SupportTicket Ticket)> SeedFamilyAsync()
    {
        var context = _db.Context;
        var department = await context.Departments.FirstAsync();
        var user = await _db.SeedUserAsync($"p-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
        var staff = await _db.SeedUserAsync($"s-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
        var parent = new ParentProfile { UserId = user.Id };
        var child = new Child { ParentProfile = parent, FirstName = "Student", LastName = "One" };

        var course = new Course { CourseCategory = new CourseCategory { Name = "cc", Department = department }, Name = "c", Department = department };
        var teacher = new TeacherProfile { User = staff };
        var batch = new Batch { Course = course, TeacherProfile = teacher, Name = "b" };
        var account = new PaymentAccount { Name = "pa", Department = department, GatewayProvider = "g", GatewayAccountRef = "r" };
        var subscription = new Subscription { ParentProfile = parent, Child = child, PackagePlan = new PackagePlan { Name = "plan" } };
        Invoice NewInvoice(string number, Child? forChild) => new()
        {
            InvoiceNumber = number, ParentProfile = parent, Child = forChild, Subscription = subscription,
            Course = course, Department = department, PaymentAccount = account,
        };
        var invoice = NewInvoice("INV-1", child);
        // Family-level invoice that bills the child's subscription.
        var familyInvoice = NewInvoice("INV-2", null);
        var discount = new DiscountCode { Code = "SAVE" };
        var ticket = new SupportTicket { ParentUser = user, Child = child };
        var blast = new BulkEmailBlast { SentByUser = staff, Subject = "s", Body = "b" };
        var recipient = new BulkEmailRecipient { BulkEmailBlast = blast, RecipientUser = user, Email = user.Email };

        var transaction = new PaymentTransaction { Invoice = invoice, PaymentAccount = account };
        var schedule = new InstallmentSchedule { InstallmentPlan = new InstallmentPlan { Invoice = invoice }, Sequence = 1 };
        var curriculum = new CurriculumItem { Course = course, Title = "t" };
        var campaign = new AdmissionCampaign { Name = "n", TriggerCourse = course, Subject = "s", Message = "m" };
        var otherParent = new ParentProfile { UserId = (await _db.SeedUserAsync($"o-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent)).Id };
        var program = new ReferralProgram { Name = "r" };
        var made = new Referral { ReferralProgram = program, ReferrerParentProfile = parent, Code = "A" };
        var received = new Referral { ReferralProgram = program, ReferrerParentProfile = otherParent, ReferredParentProfile = parent, Code = "B" };
        var payout = new ReferralPayout { ParentProfile = parent };
        context.AddRange(
            new CurrencySettlement { PaymentTransaction = transaction, ChargedCurrency = "INR", SettlementCurrency = "INR" },
            new PaymentAllocation { PaymentTransaction = transaction, InstallmentSchedule = schedule },
            new StudentCurriculumProgress { Child = child, CurriculumItem = curriculum },
            new AdmissionCampaignRecipient { AdmissionCampaign = campaign, Child = child, ParentProfile = parent },
            new ReferralLedgerEntry { Referral = made, ParentProfile = parent, ReferralPayout = payout, Description = "d" },
            new ReferralLedgerEntry { Referral = received, ParentProfile = otherParent, Description = "d" },
            parent, child, subscription, invoice, familyInvoice,
            new BatchEnrollment { Batch = batch, Child = child },
            new EnrollmentForm { ParentProfile = parent, Child = child },
            new DiscountRedemption { DiscountCode = discount, Invoice = invoice, ParentProfile = parent },
            new BatchWaitlistEntry { Batch = batch, Child = child },
            new AssignmentSubmission { Assignment = new Assignment { Batch = batch, TeacherProfile = teacher, Title = "a" }, Child = child },
            new Certificate { Child = child, Code = "C1", StudentName = "Student One", CourseName = "c" },
            new MitoUsageDay { Child = child },
            new MitoAnswerFlag { Child = child, Question = "q", Answer = "a" },
            new ParentFeedback { ParentUser = user, Child = child },
            new SupportTicketMessage { SupportTicket = ticket, AuthorUser = staff, IsStaff = true, Body = "reply" },
            new ResourceFolderAccess { Folder = new ResourceFolder { Name = "f" }, ParentProfile = parent },
            new BulkEmailReply { BulkEmailRecipient = recipient, ParentUser = user, Message = "m" },
            new MobileAppInstallation { User = user, InstallationId = "i", Role = "Parent", Platform = "android", AppVersion = "1" },
            new MobileAppDailyActivity { User = user, Role = "Parent" });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        return (user, child, ticket);
    }

    [Fact]
    public async Task DeleteStudent_RemovesTheChild_AndKeepsTheParentsOwnRecords()
    {
        var (parent, child, ticket) = await SeedFamilyAsync();

        await _service.DeleteStudentAsync(child.Id, Guid.NewGuid());

        var context = _db.Context;
        Assert.False(await context.Set<Child>().IgnoreQueryFilters().AnyAsync(c => c.Id == child.Id));
        Assert.True(await context.Users.AnyAsync(u => u.Id == parent.Id));
        Assert.Null((await context.Set<SupportTicket>().AsNoTracking().SingleAsync(t => t.Id == ticket.Id)).ChildId);
        Assert.Null((await context.Set<Invoice>().AsNoTracking().SingleAsync()).SubscriptionId);
    }

    [Fact]
    public async Task DeleteParent_RemovesTheWholeFamily()
    {
        var (parent, _, _) = await SeedFamilyAsync();

        await _service.DeleteParentAsync(parent.Id, Guid.NewGuid());

        var context = _db.Context;
        Assert.False(await context.Users.IgnoreQueryFilters().AnyAsync(u => u.Id == parent.Id));
        Assert.False(await context.Set<Child>().IgnoreQueryFilters().AnyAsync());
        Assert.False(await context.Set<Invoice>().IgnoreQueryFilters().AnyAsync());
        Assert.False(await context.Set<SupportTicket>().IgnoreQueryFilters().AnyAsync());
        // The other family keeps its referral reward, minus the link to the deleted parent.
        Assert.Null((await context.Set<Referral>().AsNoTracking().SingleAsync()).ReferredParentProfileId);
        Assert.Single(await context.Set<ReferralLedgerEntry>().AsNoTracking().ToListAsync());
    }
}
