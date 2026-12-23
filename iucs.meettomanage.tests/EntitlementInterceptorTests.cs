using iucs.meettomanage.api.Saas;
using iucs.meettomanage.api.Tenancy;
using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.domain.Data;
using iucs.meettomanage.domain.Data.Interceptors;
using iucs.meettomanage.domain.Entities.Saas;
using iucs.meettomanage.domain.Entities.Users;
using iucs.meettomanage.domain.Enums;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace iucs.meettomanage.tests;

/// <summary>
/// Plan seat limits (students, staff) are enforced on save. A seat must be counted whether the record is new or an
/// existing one switched back on, otherwise the limit is bypassed by creating records inactive and reactivating them.
/// </summary>
public sealed class EntitlementInterceptorTests : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly MeetToManageDbContext _db;

    private sealed class FixedEntitlements(TenantEntitlements value) : IEntitlementService
    {
        public Task<TenantEntitlements> GetAsync(Guid tenantId, CancellationToken ct = default) => Task.FromResult(value);
        public void Invalidate(Guid tenantId) { }
        public void InvalidateAll() { }
    }

    public EntitlementInterceptorTests()
    {
        _connection.Open();
        var tenant = new TenantContext();
        tenant.Bind(Guid.NewGuid(), "acme", "Host=unused;Database=mt_test");
        var limits = new TenantEntitlements(true, "starter", "Starter", SaasSubscriptionStatus.Active,
            new Dictionary<string, long> { [EntitlementKeys.MaxStudents] = 1, [EntitlementKeys.MaxStaff] = 1 });
        var http = new HttpContextAccessor { HttpContext = new DefaultHttpContext() };
        var interceptor = new EntitlementInterceptor(new FixedEntitlements(limits), tenant, http, NullLogger<EntitlementInterceptor>.Instance);
        _db = new MeetToManageDbContext(new DbContextOptionsBuilder<MeetToManageDbContext>().UseSqlite(_connection)
            .AddInterceptors(new AuditableEntityInterceptor(new FakeCurrentUser()), interceptor).Options);
        _db.Database.EnsureCreated();
    }

    public void Dispose() { _db.Dispose(); _connection.Dispose(); }

    private User NewUser(UserRole role, UserStatus status) => new()
    {
        Email = $"{Guid.NewGuid():N}@test.com", PinHash = "x", FirstName = "T", LastName = "U", Role = role, Status = status,
    };

    private async Task<Child> SeedChildAsync(bool active)
    {
        var parent = NewUser(UserRole.Parent, UserStatus.Active);
        var profile = new ParentProfile { User = parent };
        var child = new Child { ParentProfile = profile, FirstName = "Kid", LastName = Guid.NewGuid().ToString("N")[..6], IsActive = active };
        _db.AddRange(parent, profile, child);
        await _db.SaveChangesAsync();
        return child;
    }

    [Fact]
    public async Task Reactivating_a_student_beyond_the_plan_limit_is_refused()
    {
        await SeedChildAsync(active: true);            // the one allowed seat
        var parked = await SeedChildAsync(active: false); // inactive rows never take a seat

        parked.IsActive = true;
        await Assert.ThrowsAsync<PlanLimitException>(() => _db.SaveChangesAsync());
    }

    [Fact]
    public async Task Editing_an_already_active_student_is_not_counted_again()
    {
        var child = await SeedChildAsync(active: true);
        child.FirstName = "Renamed";
        await _db.SaveChangesAsync();
    }

    [Fact]
    public async Task Reactivating_staff_or_promoting_a_parent_to_staff_beyond_the_limit_is_refused()
    {
        _db.Users.Add(NewUser(UserRole.Admin, UserStatus.Active)); // the one allowed staff seat
        var inactiveTeacher = NewUser(UserRole.Teacher, UserStatus.Inactive);
        var parent = NewUser(UserRole.Parent, UserStatus.Active);
        _db.Users.AddRange(inactiveTeacher, parent);
        await _db.SaveChangesAsync();

        inactiveTeacher.Status = UserStatus.Active;
        await Assert.ThrowsAsync<PlanLimitException>(() => _db.SaveChangesAsync());
        await _db.Entry(inactiveTeacher).ReloadAsync(); // back to the stored (Inactive) row

        parent.Role = UserRole.Teacher;
        await Assert.ThrowsAsync<PlanLimitException>(() => _db.SaveChangesAsync());
    }

    [Fact]
    public async Task Suspending_and_restoring_a_counted_staff_member_is_not_a_new_seat()
    {
        var admin = NewUser(UserRole.Admin, UserStatus.Active);
        _db.Users.Add(admin);
        await _db.SaveChangesAsync();

        admin.Status = UserStatus.Suspended; // still counted (only Inactive frees a seat)
        await _db.SaveChangesAsync();
        admin.Status = UserStatus.Active;
        await _db.SaveChangesAsync();
    }
}
