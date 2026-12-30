using System.Security.Claims;
using iucs.meettomanage.api.Controllers;
using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.domain.Data;
using iucs.meettomanage.domain.Entities.Saas;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace iucs.meettomanage.tests;

/// <summary>The two human gates of the automated fix pipeline: nothing is worked on before approval, nothing is released before review.</summary>
public sealed class AgentJobTests : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly MasterDbContext _db;
    private readonly PlatformAgentController _admin;
    private readonly AgentRunnerController _runner;
    private readonly ItTicket _ticket = new() { Number = 7, Title = "Broken button", Description = "It does nothing." };

    public AgentJobTests()
    {
        _connection.Open();
        _db = new MasterDbContext(new DbContextOptionsBuilder<MasterDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();
        // PostgreSQL numbers tickets itself; SQLite does not, so tickets created through the API get one here.
        var number = 100;
        _db.SavingChanges += (_, _) =>
        {
            foreach (var entry in _db.ChangeTracker.Entries<ItTicket>().Where(x => x.State == EntityState.Added && x.Entity.Number == 0).ToList())
                entry.Entity.Number = ++number;
        };
        _db.ItTickets.Add(_ticket);
        _db.SaveChanges();
        var user = new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.Name, "owner@example.test")], "test"));
        _admin = new PlatformAgentController(_db) { ControllerContext = new() { HttpContext = new DefaultHttpContext { User = user } } };
        _runner = new AgentRunnerController(_db);
    }

    public void Dispose() { _db.Dispose(); _connection.Dispose(); }

    private AgentJob Job => _db.AgentJobs.Single();
    private ItTicketStatus TicketStatus => _db.ItTickets.Single().Status;

    [Fact]
    public async Task Nothing_is_handed_to_the_runner_until_the_admin_approves()
    {
        Assert.IsType<NoContentResult>(await _runner.Claim(default));

        await _admin.Approve(_ticket.Id, new(), default);
        Assert.Equal(ItTicketStatus.InProgress, TicketStatus);
        Assert.IsType<OkObjectResult>(await _runner.Claim(default));
        Assert.Equal(AgentJobStatus.Working, Job.Status);
        Assert.IsType<NoContentResult>(await _runner.Claim(default));
    }

    [Fact]
    public async Task A_ticket_keeps_its_application_and_client_and_the_runner_learns_only_the_application()
    {
        var platform = new PlatformItTicketsController(_db);
        await platform.Create(new() { Title = "Slow page", Description = "Slow.", ApplicationName = " Shop ", ClientName = "Sample Client" }, default);
        var ticket = _db.ItTickets.Single(x => x.Title == "Slow page");
        Assert.Equal("Shop", ticket.ApplicationName);
        Assert.Equal("Sample Client", ticket.ClientName);

        await _admin.Approve(ticket.Id, new(), default);
        var claim = System.Text.Json.JsonSerializer.Serialize(Assert.IsType<OkObjectResult>(await _runner.Claim(default)).Value);
        Assert.Contains("\"application\":\"Shop\"", claim);
        Assert.DoesNotContain("Sample Client", claim);
    }

    [Fact]
    public async Task A_ticket_without_an_application_belongs_to_this_one()
    {
        await new PlatformItTicketsController(_db).Create(new() { Title = "Typo", Description = "Typo." }, default);
        Assert.Equal(ItTicket.DefaultApplication, _db.ItTickets.Single(x => x.Title == "Typo").ApplicationName);
    }

    [Fact]
    public async Task A_ticket_cannot_be_approved_twice()
    {
        await _admin.Approve(_ticket.Id, new(), default);
        await Assert.ThrowsAsync<ConflictException>(() => _admin.Approve(_ticket.Id, new(), default));
    }

    [Fact]
    public async Task Release_is_refused_until_checks_pass_then_needs_the_admin()
    {
        await _admin.Approve(_ticket.Id, new(), default);
        await _runner.Claim(default);
        await Assert.ThrowsAsync<ConflictException>(() => _admin.Release(Job.Id, default));

        await _runner.Result(Job.Id, new RunnerResult { Succeeded = true, Summary = "Fixed" }, default);
        Assert.Equal(AgentJobStatus.AwaitingRelease, Job.Status);
        Assert.IsType<NoContentResult>(await _runner.Claim(default));

        await _admin.Release(Job.Id, default);
        await _runner.Claim(default);
        await _runner.Result(Job.Id, new RunnerResult { Succeeded = true }, default);
        Assert.Equal(AgentJobStatus.Released, Job.Status);
        // Pushed is not deployed: the tenant sees "Done" only once the admin says it is live.
        Assert.Equal(ItTicketStatus.InProgress, TicketStatus);

        await _admin.Deployed(Job.Id, new() { Resolution = "The button works now." }, default);
        Assert.Equal(ItTicketStatus.Done, TicketStatus);
    }

    [Fact]
    public async Task A_failed_fix_returns_the_ticket_to_todo_and_can_be_approved_again()
    {
        await _admin.Approve(_ticket.Id, new(), default);
        await _runner.Claim(default);
        await _runner.Result(Job.Id, new RunnerResult { Error = "Tests failed" }, default);

        Assert.Equal(AgentJobStatus.Failed, Job.Status);
        Assert.Equal(ItTicketStatus.Todo, TicketStatus);
        await _admin.Approve(_ticket.Id, new(), default);
        Assert.Equal(2, _db.AgentJobs.Count());
    }

    [Fact]
    public async Task A_cancelled_job_cannot_become_releasable()
    {
        await _admin.Approve(_ticket.Id, new(), default);
        await _runner.Claim(default);
        await _admin.Cancel(Job.Id, default);
        await _runner.Result(Job.Id, new RunnerResult { Succeeded = true }, default);

        Assert.Equal(AgentJobStatus.Cancelled, Job.Status);
    }

    [Fact]
    public async Task A_release_that_pushed_nothing_can_be_retried()
    {
        await _admin.Approve(_ticket.Id, new(), default);
        await _runner.Claim(default);
        await _runner.Result(Job.Id, new RunnerResult { Succeeded = true }, default);
        await _admin.Release(Job.Id, default);
        await _runner.Claim(default);
        await _runner.Result(Job.Id, new RunnerResult { Error = "GitHub unreachable", KeepForRetry = true }, default);

        Assert.Equal(AgentJobStatus.AwaitingRelease, Job.Status);
    }
}
