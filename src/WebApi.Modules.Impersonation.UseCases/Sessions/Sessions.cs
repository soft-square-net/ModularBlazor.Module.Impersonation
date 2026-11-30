using soft.square.net.WebApi.Contracts.Messaging;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Modules.Impersonation.Core.SessionAggregate;
using soft.square.net.WebApi.Modules.Impersonation.Core.SessionAggregate.Specifications;
using soft.square.net.WebApi.Modules.Impersonation.Core.SettingsAggregate;
using soft.square.net.WebApi.Modules.Impersonation.UseCases.Identity;
using soft.square.net.WebApi.Modules.Impersonation.UseCases.Rules;

namespace soft.square.net.WebApi.Modules.Impersonation.UseCases.Sessions;

/// <summary>A session, as its actor sees it.</summary>
public sealed record SessionDto(
    Guid Id,
    string TargetUserId,
    string? TargetName,
    string Reason,
    DateTimeOffset StartedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? EndedAt,
    string? EndReason,
    bool ByPlatformAdmin)
{
    public static SessionDto From(ImpersonationSession s) =>
        new(s.Id, s.TargetUserId, s.TargetName, s.Reason, s.StartedAt, s.ExpiresAt, s.EndedAt, s.EndReason, s.ByPlatformAdmin);
}

/// <summary>
/// The answer of <c>POST sessions/{id}/ticket</c>, the host's fixed contract (<c>ImpersonationRoutes.Ticket</c>):
/// <c>{"ticket","sessionExpiresAt"}</c>.
/// </summary>
public sealed record TicketDto(string Ticket, DateTimeOffset SessionExpiresAt);

/// <summary>
/// Start acting as a member for <paramref name="Minutes"/> (the tenant's usual length when null), with a required
/// reason. Ends the actor's other open sessions first: one at a time. The browser then asks for a ticket.
/// </summary>
public sealed record StartSessionCommand(string TargetUserId, string Reason, int? Minutes, string? ActorName) : ICommand<Result<SessionDto>>;

public sealed class StartSessionHandler(
    ImpersonationRules rules, ITenantContext tenant, IRepository<ImpersonationSession> sessions,
    IReadRepository<ImpersonationSettings> settings, IUserNames names, IIntegrationEvents events, TimeProvider clock)
    : ICommandHandler<StartSessionCommand, Result<SessionDto>>
{
    public async ValueTask<Result<SessionDto>> Handle(StartSessionCommand command, CancellationToken ct)
    {
        var actor = await rules.ActorAsync(ct);
        if (!actor.IsSuccess) return actor.Map(_ => default(SessionDto)!);
        if (tenant.TenantId is null) return Result<SessionDto>.Invalid(new ValidationError("A session belongs to a tenant: choose one first."));
        if (string.IsNullOrWhiteSpace(command.Reason))
            return Result<SessionDto>.Invalid(new ValidationError(nameof(command.Reason), "Give the reason for acting as this member."));
        if (command.Reason.Trim().Length > ImpersonationSession.ReasonMaxLength)
            return Result<SessionDto>.Invalid(new ValidationError(nameof(command.Reason), $"The reason is at most {ImpersonationSession.ReasonMaxLength} characters."));

        var limits = await settings.GetByIdAsync(ImpersonationSettings.TheId, ct) ?? ImpersonationSettings.Defaults();
        if (limits.MinutesFor(command.Minutes) is not { } minutes)
            return Result<SessionDto>.Invalid(new ValidationError(nameof(command.Minutes), $"A session lasts 1 to {limits.MaxMinutes} minutes in this tenant."));

        var check = await rules.CheckTargetAsync(actor.Value, command.TargetUserId, ct);
        if (!check.Allowed) return Result<SessionDto>.Forbidden(check.Refusal!);

        var now = clock.GetUtcNow();
        foreach (var open in await sessions.ListAsync(new OpenSessionsOfActorSpec(actor.Value.UserId), ct))
        {
            open.End(actor.Value.UserId, open.IsActiveAt(now) ? SessionEndReasons.Replaced : SessionEndReasons.Expired, now);
            events.PublishNotice(open);
            await sessions.UpdateAsync(open, ct);
        }

        var targetName = await NameOfAsync(command.TargetUserId, ct);
        var session = ImpersonationSession.Start(actor.Value.UserId, command.ActorName, command.TargetUserId, targetName,
            command.Reason, minutes, actor.Value.Platform, now);
        await sessions.AddAsync(session, ct);
        return SessionDto.From(session);
    }

    // Best effort: a name makes the notice and the banner readable; the identity service may not name the member to a
    // platform admin who is not a member of the tenant.
    private async Task<string?> NameOfAsync(string userId, CancellationToken ct)
    {
        try { return (await names.ResolveAsync([userId], ct)).FirstOrDefault()?.DisplayName; }
        catch (Exception e) when (e is UserNamesUnavailableException or UnauthorizedAccessException) { return null; }
    }
}

/// <summary>
/// A one-time ticket for the session (at the start and at every renewal, about every 5 minutes). The rules are checked
/// again each time: when they no longer hold, the session ends ("refused") and the browser returns to the actor.
/// </summary>
public sealed record IssueTicketCommand(Guid SessionId) : ICommand<Result<TicketDto>>;

public sealed class IssueTicketHandler(
    ImpersonationRules rules, ITenantContext tenant, IRepository<ImpersonationSession> sessions, IIdentityTickets tickets,
    IIntegrationEvents events, IAccessScopes access, TimeProvider clock)
    : ICommandHandler<IssueTicketCommand, Result<TicketDto>>
{
    public async ValueTask<Result<TicketDto>> Handle(IssueTicketCommand command, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } me) return Result<TicketDto>.Unauthorized("Sign in first.");
        if (access.IsActing) return Result<TicketDto>.Forbidden("Ask for a ticket with your own sign-in, not while acting.");

        var session = await sessions.FirstOrDefaultAsync(new SessionByIdSpec(command.SessionId), ct);
        if (session is null || session.ActorId != me) return Result<TicketDto>.NotFound("There is no such session of yours.");
        var now = clock.GetUtcNow();
        if (!session.IsActiveAt(now)) return Result<TicketDto>.NotFound("This session has ended.");

        var actor = await rules.ActorAsync(ct);
        if (!actor.IsSuccess) return await RefuseAsync(session, string.Join(" ", actor.Errors), now, ct);
        var check = await rules.CheckTargetAsync(actor.Value, session.TargetUserId, ct);
        if (!check.Allowed) return await RefuseAsync(session, check.Refusal!, now, ct);

        var ticket = await tickets.IssueAsync(new IdentityTicketRequest(tenant.TenantId!, me, session.TargetUserId,
            session.Id.ToString(), session.ExpiresAt), ct);
        if (ticket.Status == ResultStatus.Conflict) return await RefuseAsync(session, string.Join(" ", ticket.Errors), now, ct);
        if (!ticket.IsSuccess) return ticket.Map(_ => default(TicketDto)!);
        return new TicketDto(ticket.Value.Ticket, session.ExpiresAt);
    }

    private async Task<Result<TicketDto>> RefuseAsync(ImpersonationSession session, string why, DateTimeOffset now, CancellationToken ct)
    {
        session.End(null, SessionEndReasons.Refused, now);
        events.PublishNotice(session);
        await sessions.UpdateAsync(session, ct);
        return Result<TicketDto>.Forbidden($"The session has ended: {why}");
    }
}

/// <summary>
/// Ends a session: "Return to me" by its actor, or anyone's with <see cref="ImpersonationPermissions.Manage"/>. 404 when
/// it does not exist or has already ended.
/// </summary>
public sealed record EndSessionCommand(Guid SessionId) : ICommand<Result>;

public sealed class EndSessionHandler(IRepository<ImpersonationSession> sessions, IIntegrationEvents events, IAccessScopes access, TimeProvider clock)
    : ICommandHandler<EndSessionCommand, Result>
{
    public async ValueTask<Result> Handle(EndSessionCommand command, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } me) return Result.Unauthorized("Sign in first.");
        if (access.IsActing) return Result.Forbidden("End the session with your own sign-in, not while acting.");

        var session = await sessions.FirstOrDefaultAsync(new SessionByIdSpec(command.SessionId), ct);
        var mine = session?.ActorId == me;
        if (session is null || (!mine && !await access.HasPermissionAsync(ImpersonationPermissions.Manage, ct)))
            return Result.NotFound("There is no such session.");
        if (session.IsEnded) return Result.NotFound("This session has already ended.");

        var now = clock.GetUtcNow();
        session.End(me, !session.IsActiveAt(now) ? SessionEndReasons.Expired : mine ? SessionEndReasons.Returned : SessionEndReasons.Ended, now);
        events.PublishNotice(session);
        await sessions.UpdateAsync(session, ct);
        return Result.Success();
    }
}

/// <summary>The caller's sessions that are still running, newest first (normally none or one).</summary>
public sealed record ListCurrentSessionsQuery : IQuery<Result<IReadOnlyList<SessionDto>>>;

public sealed class ListCurrentSessionsHandler(IReadRepository<ImpersonationSession> sessions, IAccessScopes access, TimeProvider clock)
    : IQueryHandler<ListCurrentSessionsQuery, Result<IReadOnlyList<SessionDto>>>
{
    public async ValueTask<Result<IReadOnlyList<SessionDto>>> Handle(ListCurrentSessionsQuery query, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } me) return Result<IReadOnlyList<SessionDto>>.Unauthorized("Sign in first.");
        var now = clock.GetUtcNow();
        return (await sessions.ListAsync(new OpenSessionsOfActorSpec(me), ct)).Where(s => s.IsActiveAt(now)).Select(SessionDto.From).ToList();
    }
}

/// <summary>
/// The clock's work in one tenant: ends the sessions whose time ran out and sends their notices. Returns how many ended.
/// </summary>
public sealed record ExpireSessionsCommand(int BatchSize = 100) : ICommand<int>;

public sealed class ExpireSessionsHandler(IRepository<ImpersonationSession> sessions, IIntegrationEvents events, TimeProvider clock)
    : ICommandHandler<ExpireSessionsCommand, int>
{
    public async ValueTask<int> Handle(ExpireSessionsCommand command, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var expired = await sessions.ListAsync(new ExpiredOpenSessionsSpec(now, command.BatchSize), ct);
        foreach (var session in expired)
        {
            session.End(null, SessionEndReasons.Expired, now);
            events.PublishNotice(session);
        }
        if (expired.Count > 0) await sessions.UpdateRangeAsync(expired, ct);
        return expired.Count;
    }
}
