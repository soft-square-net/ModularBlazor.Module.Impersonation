namespace soft.square.net.WebApi.Modules.Impersonation.Core.SessionAggregate.Specifications;

/// <summary>One session by id.</summary>
public sealed class SessionByIdSpec : SingleResultSpecification<ImpersonationSession>
{
    public SessionByIdSpec(Guid id) => Query.Where(s => s.Id == id);
}

/// <summary>The sessions an actor has not ended (the clock may not have ended expired ones yet), newest first.</summary>
public sealed class OpenSessionsOfActorSpec : Specification<ImpersonationSession>
{
    public OpenSessionsOfActorSpec(string actorId) =>
        Query.Where(s => s.ActorId == actorId && s.EndedAt == null).OrderByDescending(s => s.StartedAt);
}

/// <summary>Sessions whose time ran out and that nothing has ended yet (for the clock), oldest first, a batch at a time.</summary>
public sealed class ExpiredOpenSessionsSpec : Specification<ImpersonationSession>
{
    public ExpiredOpenSessionsSpec(DateTimeOffset now, int take) =>
        Query.Where(s => s.EndedAt == null && s.ExpiresAt <= now).OrderBy(s => s.ExpiresAt).Take(take);
}

/// <summary>Sessions not ended yet (expired ones too: ending them sends their notices now), optionally of one actor or member.</summary>
public sealed class RunningSessionsSpec : Specification<ImpersonationSession>
{
    public RunningSessionsSpec(string? actorId, string? targetUserId)
    {
        Query.Where(s => s.EndedAt == null);
        if (!string.IsNullOrWhiteSpace(actorId)) Query.Where(s => s.ActorId == actorId);
        if (!string.IsNullOrWhiteSpace(targetUserId)) Query.Where(s => s.TargetUserId == targetUserId);
    }
}
