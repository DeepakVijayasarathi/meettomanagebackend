using System.Security.Claims;
using System.Text.Json;
using iucs.meettomanage.api.Tenancy;
using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.domain.Data;
using iucs.meettomanage.domain.Entities.Learning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.api.Controllers
{
    /// <summary>
    /// The phonics quest a child plays from the family's student view: a level map that unlocks in order,
    /// stars to spend on the owl, and a report by sound. Only for academies with the kids' games switched on.
    /// The words and pictures live in the website; the server owns order, stars and prices.
    /// </summary>
    [ApiController, Route("api/quest"), Authorize]
    public sealed class QuestController(MeetToManageDbContext db, TenantContext? tenant = null) : ControllerBase
    {
        public const int Levels = 6;
        public const int StepsPerLevel = 6;
        private const int MaxQuestions = 20;

        public static readonly IReadOnlyDictionary<string, int> Shop = new Dictionary<string, int>
        {
            ["balloon"] = 5, ["flower"] = 6, ["glasses"] = 8, ["hat"] = 12, ["crown"] = 20, ["rocket"] = 25,
        };

        public sealed record Answer(List<string> Sounds, List<string> Missed);
        public sealed record AttemptRequest(Guid ChildId, int Level, int Step, List<Answer> Answers);
        public sealed record PurchaseRequest(Guid ChildId, string Item);
        public sealed record StepStars(int Level, int Step, int Stars);
        public sealed record SoundScore(string Sound, int Right, int Total);
        public sealed record Progress(bool Enabled, List<StepStars> Steps, int Stars, List<string> Owned, List<SoundScore> Sounds);

        private bool Enabled => tenant is { GiveTurnEnabled: true };

        /// <summary>Three stars for at least 8 in 10 right first time, two for half; finishing always earns one.</summary>
        public static int StarsFor(int firstTime, int total) => firstTime * 10 >= total * 8 ? 3 : firstTime * 2 >= total ? 2 : 1;

        [HttpGet]
        public async Task<ActionResult<Progress>> Get([FromQuery] Guid childId, CancellationToken ct)
        {
            if (!Enabled) return new Progress(false, [], 0, [], []);
            await RequireOwnChildAsync(childId, ct);
            return await ProgressAsync(childId, ct);
        }

        [HttpPost("attempts")]
        public async Task<ActionResult<Progress>> Attempt(AttemptRequest request, CancellationToken ct)
        {
            RequireEnabled();
            await RequireOwnChildAsync(request.ChildId, ct);
            if (request.Level is < 1 or > Levels || request.Step is < 1 or > StepsPerLevel)
                throw new DomainValidationException("There is no such step.");
            if (request.Answers is not { Count: > 0 and <= MaxQuestions }
                || request.Answers.Any(a => a.Sounds is not { Count: <= 12 } || a.Missed is not { Count: <= 12 }
                    || a.Sounds.Concat(a.Missed).Any(s => s is not { Length: > 0 and <= 16 })))
                throw new DomainValidationException("The answers for this step are not valid.");

            var index = (request.Level - 1) * StepsPerLevel + request.Step - 1;
            if (index > 0)
            {
                var previousLevel = (index - 1) / StepsPerLevel + 1;
                var previousStep = (index - 1) % StepsPerLevel + 1;
                if (!await db.QuestAttempts.AnyAsync(a => a.ChildId == request.ChildId && a.Level == previousLevel && a.Step == previousStep, ct))
                    throw new DomainValidationException("That step is still locked.");
            }

            db.QuestAttempts.Add(new QuestAttempt
            {
                ChildId = request.ChildId, Level = request.Level, Step = request.Step,
                Stars = StarsFor(request.Answers.Count(a => a.Missed.Count == 0), request.Answers.Count),
                ResultsJson = JsonSerializer.Serialize(request.Answers),
            });
            await db.SaveChangesAsync(ct);
            return await ProgressAsync(request.ChildId, ct);
        }

        [HttpPost("purchases")]
        public async Task<ActionResult<Progress>> Buy(PurchaseRequest request, CancellationToken ct)
        {
            RequireEnabled();
            await RequireOwnChildAsync(request.ChildId, ct);
            if (!Shop.TryGetValue(request.Item ?? "", out var cost)) throw new DomainValidationException("That item is not in the shop.");
            var progress = await ProgressAsync(request.ChildId, ct);
            if (progress.Owned.Contains(request.Item!)) return progress;
            if (progress.Stars < cost) throw new DomainValidationException("Not enough stars yet.");
            db.QuestPurchases.Add(new QuestPurchase { ChildId = request.ChildId, ItemKey = request.Item!, Cost = cost });
            await db.SaveChangesAsync(ct);
            return await ProgressAsync(request.ChildId, ct);
        }

        private void RequireEnabled()
        {
            if (!Enabled) throw new ForbiddenException("The kids' games are not switched on for this academy.");
        }

        private async Task RequireOwnChildAsync(Guid childId, CancellationToken ct)
        {
            var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
            // Another family's child looks exactly like a missing one.
            if (!await db.Children.AnyAsync(c => c.Id == childId && db.ParentProfiles.Any(p => p.Id == c.ParentProfileId && p.UserId == userId), ct))
                throw new NotFoundException("Child", childId);
        }

        private async Task<Progress> ProgressAsync(Guid childId, CancellationToken ct)
        {
            var attempts = await db.QuestAttempts.AsNoTracking().Where(a => a.ChildId == childId)
                .Select(a => new { a.Level, a.Step, a.Stars, a.ResultsJson }).ToListAsync(ct);
            var bought = await db.QuestPurchases.AsNoTracking().Where(p => p.ChildId == childId)
                .Select(p => new { p.ItemKey, p.Cost }).ToListAsync(ct);
            // Only the best play of a step counts, so replaying an easy one can't farm stars.
            var steps = attempts.GroupBy(a => (a.Level, a.Step))
                .Select(g => new StepStars(g.Key.Level, g.Key.Step, g.Max(a => a.Stars))).ToList();
            var sounds = attempts.SelectMany(a => JsonSerializer.Deserialize<List<Answer>>(a.ResultsJson) ?? [])
                .SelectMany(a => a.Sounds.Distinct().Select(s => (Sound: s, Right: !a.Missed.Contains(s))))
                .GroupBy(x => x.Sound)
                .Select(g => new SoundScore(g.Key, g.Count(x => x.Right), g.Count()))
                .OrderBy(x => (double)x.Right / x.Total).ThenBy(x => x.Sound).ToList();
            return new Progress(true, steps, steps.Sum(s => s.Stars) - bought.Sum(b => b.Cost), bought.Select(b => b.ItemKey).ToList(), sounds);
        }
    }
}
