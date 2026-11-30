using soft.square.net.WebApi.Contracts.Messaging;
using soft.square.net.WebApi.Modules.Impersonation.Core.AuditAggregate;
using soft.square.net.WebApi.Modules.Impersonation.Core.AuditAggregate.Specifications;
using soft.square.net.WebApi.Modules.Impersonation.Core.SessionAggregate;
using soft.square.net.WebApi.Modules.Impersonation.Core.SessionAggregate.Specifications;

namespace soft.square.net.WebApi.Modules.Impersonation.UseCases.Notices;

/// <summary>What the member who was acted as is told: who, when, why, how it ended and how many writes were made.</summary>
public sealed record NoticeDto(
    Guid Id,
    string ActorId,
    string? ActorName,
    bool ByPlatformAdmin,
    string Reason,
    DateTimeOffset StartedAt,
    DateTimeOffset EndedAt,
    string EndReason,
    int Writes,
    bool Read);

/// <summary>The caller's notice of a session that acted as them (404 for anyone else, and while the session runs).</summary>
public sealed record GetNoticeQuery(Guid Id) : IQuery<Result<NoticeDto>>;

public sealed class GetNoticeHandler(IReadRepository<ImpersonationSession> sessions, IReadRepository<ActingAuditEntry> audit, IAccessScopes access)
    : IQueryHandler<GetNoticeQuery, Result<NoticeDto>>
{
    public async ValueTask<Result<NoticeDto>> Handle(GetNoticeQuery query, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } me) return Result<NoticeDto>.Unauthorized("Sign in first.");
        if (access.IsActing) return Result<NoticeDto>.Forbidden("Notices are read with your own sign-in.");
        var session = await sessions.FirstOrDefaultAsync(new SessionByIdSpec(query.Id), ct);
        if (session is not { IsEnded: true } || session.TargetUserId != me) return Result<NoticeDto>.NotFound("There is no such notice.");
        var writes = await audit.CountAsync(new AuditOfSessionSpec(session.Id), ct);
        return new NoticeDto(session.Id, session.ActorId, session.ActorName, session.ByPlatformAdmin, session.Reason, session.StartedAt,
            session.EndedAt!.Value, session.EndReason!, writes, session.NoticeState == NoticeStates.Read);
    }
}

/// <summary>Marks the caller's notice read, which closes it in My work. Reading it twice is fine.</summary>
public sealed record MarkNoticeReadCommand(Guid Id) : ICommand<Result>;

public sealed class MarkNoticeReadHandler(IRepository<ImpersonationSession> sessions, IIntegrationEvents events, IAccessScopes access)
    : ICommandHandler<MarkNoticeReadCommand, Result>
{
    public async ValueTask<Result> Handle(MarkNoticeReadCommand command, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } me) return Result.Unauthorized("Sign in first.");
        if (access.IsActing) return Result.Forbidden("Notices are read with your own sign-in.");
        var session = await sessions.FirstOrDefaultAsync(new SessionByIdSpec(command.Id), ct);
        if (session is not { IsEnded: true } || session.TargetUserId != me) return Result.NotFound("There is no such notice.");
        if (session.MarkNoticeRead())
        {
            events.PublishNoticeRead(session);
            await sessions.UpdateAsync(session, ct);
        }
        return Result.Success();
    }
}
