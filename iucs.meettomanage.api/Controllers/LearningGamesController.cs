using System.Text.Json;
using System.Text.RegularExpressions;
using iucs.meettomanage.api.Saas;
using iucs.meettomanage.api.Tenancy;
using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.domain.Data;
using iucs.meettomanage.domain.Entities.Saas;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.api.Controllers;

public sealed class LearningGameRequest
{
    public string Slug { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string Category { get; set; } = "Phonics";
    public string AgeLabel { get; set; } = "";
    public string DurationLabel { get; set; } = "";
    public string Skill { get; set; } = "";
    public string GameType { get; set; } = "choice";
    public JsonElement Content { get; set; }
    public bool IsActive { get; set; } = true;
    public int SortOrder { get; set; }
}

public sealed record LearningGameDto(Guid Id, string Slug, string Title, string Description, string Category, string AgeLabel,
    string DurationLabel, string Skill, string GameType, JsonElement Content, bool IsActive, int SortOrder, DateTime UpdatedAtUtc);

/// <summary>The platform-wide Learning Game Centre catalogue: operators manage it, every academy plays the active games.</summary>
internal static class LearningGameRules
{
    public static IReadOnlyList<string> Categories => iucs.meettomanage.api.Saas.EntitlementKeys.GameSubjects;
    private static readonly Regex SlugPattern = new("^[a-z0-9][a-z0-9-]{1,58}[a-z0-9]$", RegexOptions.Compiled);

    public static LearningGameDto ToDto(LearningGame g) => new(g.Id, g.Slug, g.Title, g.Description, g.Category, g.AgeLabel,
        g.DurationLabel, g.Skill, g.GameType, JsonDocument.Parse(g.ContentJson).RootElement.Clone(), g.IsActive, g.SortOrder, g.UpdatedAtUtc);

    /// <summary>Copies a validated request onto the entity; throws a 400 describing the first problem.</summary>
    public static void Apply(LearningGame game, LearningGameRequest r)
    {
        var slug = r.Slug.Trim().ToLowerInvariant();
        if (!SlugPattern.IsMatch(slug)) throw new DomainValidationException("The game ID must be 3–60 lowercase letters, numbers or hyphens.");
        var title = r.Title.Trim();
        if (title.Length is 0 or > 120) throw new DomainValidationException("Give the game a title of up to 120 characters.");
        if (!Categories.Contains(r.Category)) throw new DomainValidationException("Choose Phonics, Grammar, English or Abacus.");
        if (r.GameType is not ("choice" or "abacus")) throw new DomainValidationException("The game type must be choice or abacus.");
        if (r.Description.Length > 400 || r.AgeLabel.Length > 40 || r.DurationLabel.Length > 40 || r.Skill.Length > 80)
            throw new DomainValidationException("A field is too long.");
        if (r.Content.ValueKind != JsonValueKind.Object) throw new DomainValidationException("The game needs its rounds.");

        game.Slug = slug; game.Title = title; game.Description = r.Description.Trim(); game.Category = r.Category;
        game.AgeLabel = r.AgeLabel.Trim(); game.DurationLabel = r.DurationLabel.Trim(); game.Skill = r.Skill.Trim();
        game.GameType = r.GameType; game.IsActive = r.IsActive; game.SortOrder = r.SortOrder;
        game.ContentJson = r.GameType == "abacus" ? ValidateAbacus(r.Content) : ValidateChoice(r.Content);
        game.UpdatedAtUtc = DateTime.UtcNow;
    }

    private static string ValidateAbacus(JsonElement content)
    {
        if (!content.TryGetProperty("targets", out var t) || t.ValueKind != JsonValueKind.Array || t.GetArrayLength() is < 1 or > 30)
            throw new DomainValidationException("An abacus game needs between 1 and 30 target numbers.");
        var targets = new List<int>();
        foreach (var n in t.EnumerateArray())
        {
            if (n.ValueKind != JsonValueKind.Number || !n.TryGetInt32(out var v) || v is < 0 or > 99999)
                throw new DomainValidationException("Abacus targets must be whole numbers from 0 to 99999.");
            targets.Add(v);
        }
        return JsonSerializer.Serialize(new { targets });
    }

    private static string ValidateChoice(JsonElement content)
    {
        if (!content.TryGetProperty("rounds", out var rs) || rs.ValueKind != JsonValueKind.Array || rs.GetArrayLength() is < 1 or > 50)
            throw new DomainValidationException("A game needs between 1 and 50 rounds.");
        var rounds = new List<object>();
        var index = 0;
        foreach (var round in rs.EnumerateArray())
        {
            index++;
            string Text(string name, int max, bool required)
            {
                var value = round.ValueKind == JsonValueKind.Object && round.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString()!.Trim() : "";
                if (required && value.Length == 0) throw new DomainValidationException($"Round {index}: {name} is required.");
                if (value.Length > max) throw new DomainValidationException($"Round {index}: {name} is too long.");
                return value;
            }
            var prompt = Text("prompt", 200, true);
            var visual = Text("visual", 60, true);
            var emoji = Text("emoji", 16, false);
            var speech = Text("speech", 240, false);
            var answer = Text("answer", 60, true);
            var choices = new List<string>();
            if (round.TryGetProperty("choices", out var cs) && cs.ValueKind == JsonValueKind.Array)
                foreach (var c in cs.EnumerateArray())
                    if (c.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(c.GetString())) choices.Add(c.GetString()!.Trim());
            if (choices.Count is < 2 or > 5) throw new DomainValidationException($"Round {index}: give 2 to 5 choices.");
            if (choices.Any(c => c.Length > 60)) throw new DomainValidationException($"Round {index}: a choice is too long.");
            if (!choices.Contains(answer, StringComparer.OrdinalIgnoreCase)) throw new DomainValidationException($"Round {index}: the answer must be one of the choices.");
            if (choices.Distinct(StringComparer.OrdinalIgnoreCase).Count() != choices.Count) throw new DomainValidationException($"Round {index}: choices must be different.");
            rounds.Add(new { prompt, visual, emoji, speech, answer, choices });
        }
        return JsonSerializer.Serialize(new { rounds });
    }
}

[ApiController, Route("api/platform/learning-games"), Authorize(Policy = "PlatformAdmin")]
public sealed class PlatformLearningGamesController(IDbContextFactory<MasterDbContext> factory, IEntitlementService entitlements) : ControllerBase
{
    [HttpGet, ResponseCache(NoStore = true)]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var rows = await db.LearningGames.AsNoTracking().OrderBy(x => x.SortOrder).ThenBy(x => x.Title).ToListAsync(ct);
        return Ok(rows.Select(LearningGameRules.ToDto));
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] LearningGameRequest request, CancellationToken ct)
    {
        var game = new LearningGame();
        LearningGameRules.Apply(game, request);
        await using var db = await factory.CreateDbContextAsync(ct);
        if (await db.LearningGames.AnyAsync(x => x.Slug == game.Slug, ct)) throw new ConflictException("A game with that ID already exists.");
        db.LearningGames.Add(game);
        await db.SaveChangesAsync(ct);
        return Ok(LearningGameRules.ToDto(game));
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] LearningGameRequest request, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var game = await db.LearningGames.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Learning game", id);
        LearningGameRules.Apply(game, request);
        if (await db.LearningGames.AnyAsync(x => x.Slug == game.Slug && x.Id != id, ct)) throw new ConflictException("A game with that ID already exists.");
        await db.SaveChangesAsync(ct);
        return Ok(LearningGameRules.ToDto(game));
    }

    /// <summary>Which Learning Game Centre subjects each academy can see, resolved from its plan and overrides.</summary>
    [HttpGet("access"), ResponseCache(NoStore = true)]
    public async Task<IActionResult> Access(CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var tenants = await db.Tenants.AsNoTracking().OrderBy(x => x.Name).Select(x => new { x.Id, x.Name, x.Code }).ToListAsync(ct);
        var rows = new List<object>();
        foreach (var tenant in tenants)
        {
            var granted = await entitlements.GetAsync(tenant.Id, ct);
            rows.Add(new
            {
                tenantId = tenant.Id, tenant.Name, tenant.Code, managed = granted.Managed, plan = granted.PlanName,
                subjects = EntitlementKeys.GameSubjects.ToDictionary(s => s, s => granted.HasModule(EntitlementKeys.SubjectKey(s))),
            });
        }
        return Ok(new { subjects = EntitlementKeys.GameSubjects, tenants = rows });
    }

    public sealed class AccessRequest { public Dictionary<string, bool> Subjects { get; set; } = []; }

    /// <summary>Sets which subjects one academy can play. Stored as per-academy overrides, so the plan itself is untouched.</summary>
    [HttpPut("access/{tenantId:guid}")]
    public async Task<IActionResult> SetAccess(Guid tenantId, [FromBody] AccessRequest request, CancellationToken ct)
    {
        if (request.Subjects.Keys.Any(k => !EntitlementKeys.GameSubjects.Contains(k)))
            throw new DomainValidationException("Unknown subject. Choose from Phonics, Grammar, English and Abacus.");
        await using var db = await factory.CreateDbContextAsync(ct);
        if (!await db.Tenants.AnyAsync(x => x.Id == tenantId, ct)) throw new NotFoundException("Tenant", tenantId);
        var sub = await db.TenantSubscriptions.SingleOrDefaultAsync(x => x.TenantId == tenantId, ct)
            ?? throw new ConflictException("Assign this academy a plan before choosing its subjects.");
        var existing = await db.TenantEntitlementOverrides.Where(x => x.TenantId == tenantId).ToListAsync(ct);
        foreach (var (subject, enabled) in request.Subjects)
        {
            var key = EntitlementKeys.SubjectKey(subject);
            var row = existing.SingleOrDefault(x => x.Key == key);
            if (row is null)
                db.TenantEntitlementOverrides.Add(new TenantEntitlementOverride { TenantId = tenantId, Key = key, ValueType = EntitlementValueType.Bool, Value = enabled ? 1 : 0, Reason = "Learning subjects" });
            else { row.Value = enabled ? 1 : 0; row.ExpiresAtUtc = null; }
        }
        db.TenantSubscriptionEvents.Add(new TenantSubscriptionEvent { TenantId = tenantId, SubscriptionId = sub.Id, EventType = "overrides_changed", Detail = "Learning subjects", Actor = User.Identity?.Name ?? "platform" });
        await db.SaveChangesAsync(ct);
        entitlements.Invalidate(tenantId);
        return NoContent();
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var removed = await db.LearningGames.Where(x => x.Id == id).ExecuteDeleteAsync(ct);
        return removed == 0 ? throw new NotFoundException("Learning game", id) : NoContent();
    }
}

/// <summary>What an academy's Learning Game Centre plays: the active catalogue, limited to the subjects its plan includes.</summary>
[ApiController, Route("api/learning-games"), Authorize]
public sealed class LearningGamesController(IDbContextFactory<MasterDbContext> factory, IEntitlementService entitlements, TenantContext tenant) : ControllerBase
{
    [HttpGet, ResponseCache(Duration = 60, Location = ResponseCacheLocation.Client)]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var granted = tenant.TenantId is { } id ? await entitlements.GetAsync(id, ct) : TenantEntitlements.Unmanaged;
        var subjects = EntitlementKeys.GameSubjects.Where(s => granted.HasModule(EntitlementKeys.SubjectKey(s))).ToList();
        await using var db = await factory.CreateDbContextAsync(ct);
        var rows = await db.LearningGames.AsNoTracking().Where(x => x.IsActive && subjects.Contains(x.Category))
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Title).ToListAsync(ct);
        return Ok(new { subjects, games = rows.Select(LearningGameRules.ToDto) });
    }
}
