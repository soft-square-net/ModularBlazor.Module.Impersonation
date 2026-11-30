using soft.square.net.WebApi.Modules.Impersonation.Core.AuditAggregate;
using soft.square.net.WebApi.Modules.Impersonation.Core.SessionAggregate;
using soft.square.net.WebApi.Modules.Impersonation.Core.SessionAggregate.Specifications;

namespace soft.square.net.WebApi.Modules.Impersonation.UseCases.Acting;

/// <summary>
/// The module's answer to the host (the platform's <see cref="IActingSessionSource"/>, registered once, scoped, in the
/// module's container; the host asks it in a tenant scope of the module):
/// <list type="bullet">
/// <item>is a token's session active, for exactly this actor and target (the host caches the answer 15 s);</item>
/// <item>records each write made while acting, after it ran, in this module's audit table.</item>
/// </list>
/// </summary>
public sealed class ActingSessionSource(IReadRepository<ImpersonationSession> sessions, IRepository<ActingAuditEntry> audit, TimeProvider clock)
    : IActingSessionSource
{
    public async Task<ActingSessionStatus> CheckAsync(ActingSessionQuery query, CancellationToken ct)
    {
        if (!Guid.TryParse(query.SessionId, out var id)) return ActingSessionStatus.Inactive;
        var session = await sessions.FirstOrDefaultAsync(new SessionByIdSpec(id), ct);
        if (session is null || session.TenantId != query.TenantId || session.ActorId != query.ActorId
            || session.TargetUserId != query.TargetUserId || !session.IsActiveAt(clock.GetUtcNow()))
            return ActingSessionStatus.Inactive;
        return new ActingSessionStatus(true, session.ExpiresAt);
    }

    public async Task RecordWriteAsync(ActingWrite write, CancellationToken ct)
    {
        // The host checked the session before the request ran; a token with an unreadable session id never got this far.
        if (!Guid.TryParse(write.SessionId, out var id)) return;
        await audit.AddAsync(ActingAuditEntry.Record(id, write.ActorId, write.TargetUserId, write.Method, write.Path, write.Endpoint,
            write.StatusCode, write.CorrelationId, write.At), ct);
    }
}
