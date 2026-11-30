namespace soft.square.net.WebApi.Modules.Impersonation.UseCases.Identity;

/// <summary>What the identity service needs for a ticket (its <c>POST /api/service/impersonation/tickets</c>).</summary>
public sealed record IdentityTicketRequest(string Tenant, string ActorUserId, string TargetUserId, string SessionId, DateTimeOffset SessionExpiresAt);

/// <summary>A one-time ticket (60 s) the browser exchanges, with the actor's own token, for a token as the target.</summary>
public sealed record IdentityTicket(string Ticket, DateTimeOffset ExpiresAt, DateTimeOffset SessionExpiresAt);

/// <summary>
/// The identity service's ticket API, with the module's client-credentials token (client <c>webapi-impersonation</c>).
/// A refusal about the accounts (locked, not a member, platform role, ...) is <see cref="ResultStatus.Conflict"/> with
/// the service's message: the session can not go on. A service that is down or not configured is
/// <see cref="ResultStatus.Unavailable"/>: try again.
/// </summary>
public interface IIdentityTickets
{
    Task<Result<IdentityTicket>> IssueAsync(IdentityTicketRequest request, CancellationToken ct);
}
