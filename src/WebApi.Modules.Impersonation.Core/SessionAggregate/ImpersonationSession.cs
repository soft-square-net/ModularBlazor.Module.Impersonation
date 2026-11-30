namespace soft.square.net.WebApi.Modules.Impersonation.Core.SessionAggregate;

/// <summary>Why a session ended.</summary>
public static class SessionEndReasons
{
    /// <summary>The actor pressed "Return to me".</summary>
    public const string Returned = "returned";

    /// <summary>Someone with <c>impersonation.manage</c> ended it.</summary>
    public const string Ended = "ended";

    /// <summary>Its time ran out.</summary>
    public const string Expired = "expired";

    /// <summary>The actor started another session.</summary>
    public const string Replaced = "replaced";

    /// <summary>A renewal found that the rules no longer allow it (rights changed, account locked, membership ended).</summary>
    public const string Refused = "refused";
}

/// <summary>The states of the notice the target gets once a session has ended (a work item in their My work).</summary>
public static class NoticeStates
{
    public const string Unread = "Unread";
    public const string Read = "Read";
}

/// <summary>
/// One impersonation session: <see cref="ActorId"/> acts as <see cref="TargetUserId"/> in this tenant from
/// <see cref="StartedAt"/> until <see cref="ExpiresAt"/>, or until it is ended earlier. The host refuses every token of a
/// session that is not active (<see cref="IsActiveAt"/>). Once ended, the session is the target's notice: who acted as
/// them, when, why, and how many writes were made.
/// </summary>
public sealed class ImpersonationSession : AggregateRoot<Guid>, ITenantOwned
{
    public const int ReasonMaxLength = 500;
    public const int NameMaxLength = 200;

    /// <summary>The longest session, whatever the tenant's settings say.</summary>
    public const int HardMaxMinutes = 60;

    private ImpersonationSession() { } // EF Core

    public string TenantId { get; set; } = "";
    public string ActorId { get; private set; } = "";
    public string? ActorName { get; private set; }
    public string TargetUserId { get; private set; } = "";
    public string? TargetName { get; private set; }
    public string Reason { get; private set; } = "";

    /// <summary>The actor started it with the platform permission (any tenant), not with a tenant grant.</summary>
    public bool ByPlatformAdmin { get; private set; }

    public DateTimeOffset StartedAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset? EndedAt { get; private set; }
    public string? EndedBy { get; private set; }
    public string? EndReason { get; private set; }

    /// <summary>The target's notice: null while the session runs, then <see cref="NoticeStates.Unread"/> until read.</summary>
    public string? NoticeState { get; private set; }

    /// <summary>Bumped by every change; a concurrency token, so the clock and a "Return" never both end it.</summary>
    public int Version { get; private set; }

    public static ImpersonationSession Start(string actorId, string? actorName, string targetUserId, string? targetName, string reason,
        int minutes, bool byPlatformAdmin, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(actorId)) throw new DomainException("A session needs its actor.");
        if (string.IsNullOrWhiteSpace(targetUserId)) throw new DomainException("Choose the member to act as.");
        if (string.Equals(actorId, targetUserId, StringComparison.Ordinal)) throw new DomainException("You can not act as yourself.");
        if (string.IsNullOrWhiteSpace(reason)) throw new DomainException("Give the reason for acting as this member.");
        if (reason.Trim().Length > ReasonMaxLength) throw new DomainException($"The reason is at most {ReasonMaxLength} characters.");
        if (minutes is < 1 or > HardMaxMinutes) throw new DomainException($"A session lasts 1 to {HardMaxMinutes} minutes.");

        return new ImpersonationSession
        {
            Id = Guid.CreateVersion7(now),
            ActorId = actorId,
            ActorName = Trim(actorName),
            TargetUserId = targetUserId,
            TargetName = Trim(targetName),
            Reason = reason.Trim(),
            ByPlatformAdmin = byPlatformAdmin,
            StartedAt = now,
            ExpiresAt = now.AddMinutes(minutes),
        };
    }

    public bool IsEnded => EndedAt is not null;

    public bool IsActiveAt(DateTimeOffset now) => EndedAt is null && now < ExpiresAt;

    /// <summary>
    /// Ends the session (by <paramref name="by"/>, or by the clock when null) and opens the target's notice. Ending an
    /// ended session is refused, so only one ending publishes a notice.
    /// </summary>
    public void End(string? by, string reason, DateTimeOffset now)
    {
        if (IsEnded) throw new DomainException("This session has already ended.");
        // An expired session ended when its time ran out, whenever the clock notices.
        EndedAt = ExpiresAt < now ? ExpiresAt : now;
        EndedBy = by;
        EndReason = reason;
        NoticeState = NoticeStates.Unread;
        Version++;
    }

    /// <summary>The target read their notice; false when it was already read (or the session still runs).</summary>
    public bool MarkNoticeRead()
    {
        if (NoticeState != NoticeStates.Unread) return false;
        NoticeState = NoticeStates.Read;
        Version++;
        return true;
    }

    private static string? Trim(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var trimmed = name.Trim();
        return trimmed.Length > NameMaxLength ? trimmed[..NameMaxLength] : trimmed;
    }
}
