using System.Security.Claims;
using iucs.meettomanage.application.Dto.Sessions;
using iucs.meettomanage.application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace iucs.meettomanage.api.Controllers
{
    /// <summary>
    /// Persistent gamification: stars/badges/milestones earned in live classes.
    /// A session participant can post their own star awards from the classroom; a
    /// Badge/session-less award requires Teacher/Admin. The leaderboard is readable
    /// by every portal (names only, no PII).
    /// </summary>
    [ApiController]
    [Route("api/gamification")]
    [Authorize]
    public class GamificationController : ControllerBase
    {
        private readonly IGamificationService _gamificationService;

        public GamificationController(IGamificationService gamificationService)
        {
            _gamificationService = gamificationService;
        }

        [HttpPost("awards")]
        public async Task<ActionResult<IReadOnlyList<AwardDto>>> Grant(
            GrantAwardRequest request,
            CancellationToken cancellationToken)
        {
            var callerUserId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
            return Ok(await _gamificationService.GrantAsync(callerUserId, request, cancellationToken));
        }

        /// <summary>A parent reports a finished Learning Game for their own child; the server decides the XP.</summary>
        [HttpPost("game-xp")]
        public async Task<ActionResult<GameCompletionResultDto>> CompleteGame(
            GameCompletionRequest request,
            CancellationToken cancellationToken)
        {
            var callerUserId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
            return Ok(await _gamificationService.CompleteGameAsync(callerUserId, request, cancellationToken));
        }

        /// <summary>All-time XP ranking of every child; pass childId to include the caller's own child's row.</summary>
        [HttpGet("xp-leaderboard")]
        public async Task<ActionResult<XpLeaderboardDto>> XpLeaderboard(
            [FromQuery] Guid? childId,
            [FromQuery] int top = 20,
            CancellationToken cancellationToken = default)
        {
            var callerUserId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
            return Ok(await _gamificationService.GetXpLeaderboardAsync(callerUserId, childId, top, cancellationToken));
        }

        [HttpGet("leaderboard")]
        public async Task<ActionResult<IReadOnlyList<LeaderboardEntryDto>>> Leaderboard(
            [FromQuery] Guid? sessionId,
            [FromQuery] int top = 10,
            CancellationToken cancellationToken = default)
        {
            return Ok(await _gamificationService.GetLeaderboardAsync(sessionId, top, cancellationToken));
        }
    }
}
