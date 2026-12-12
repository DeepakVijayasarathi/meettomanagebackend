using iucs.meettomanage.application.Dto.Sessions;

namespace iucs.meettomanage.application.Services
{
    public interface IGamificationService
    {
        /// <summary>
        /// Persists an award; star grants auto-create milestone awards when the
        /// participant's session stars cross 3/6/10. callerUserId gates it: a session-scoped
        /// award requires genuine participation in that session (Admin/assigned teacher/
        /// enrolled parent), a Badge requires Teacher/Admin, and Milestone can never be
        /// requested directly — it's server-computed only.
        /// </summary>
        Task<IReadOnlyList<AwardDto>> GrantAsync(Guid callerUserId, GrantAwardRequest request, CancellationToken cancellationToken = default);

        /// <summary>Aggregated stars + badges per participant — session-scoped or all-time.</summary>
        Task<IReadOnlyList<LeaderboardEntryDto>> GetLeaderboardAsync(Guid? sessionId, int top, CancellationToken cancellationToken = default);

        /// <summary>
        /// A parent's own child's all-time stars + badges. Another family's child looks like a missing one.
        /// Awards are stored under the participant's full name, so that is what is matched.
        /// </summary>
        Task<ChildRewardsDto> GetChildRewardsAsync(Guid parentUserId, Guid childId, CancellationToken cancellationToken = default);

        /// <summary>Records experience points for a finished Learning Game, for a parent's own child, within a daily limit.</summary>
        Task<GameCompletionResultDto> CompleteGameAsync(Guid parentUserId, GameCompletionRequest request, CancellationToken cancellationToken = default);

        /// <summary>All-time XP ranking across every child: class stars (10 XP each) plus Learning Game XP.</summary>
        Task<XpLeaderboardDto> GetXpLeaderboardAsync(Guid parentUserId, Guid? childId, int top, CancellationToken cancellationToken = default);
    }
}
