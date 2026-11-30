using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using soft.square.net.WebApi.Modules.Impersonation.UseCases.Audit;
using soft.square.net.WebApi.Modules.Impersonation.UseCases.Candidates;
using soft.square.net.WebApi.Modules.Impersonation.UseCases.Notices;
using soft.square.net.WebApi.Modules.Impersonation.UseCases.Sessions;
using soft.square.net.WebApi.Modules.Impersonation.UseCases.Settings;

namespace soft.square.net.WebApi.Modules.Impersonation.Web.Endpoints;

/// <summary>
/// The permission to start acting: the tenant's <see cref="ImpersonationPermissions.Use"/>, or the platform's own. Both
/// are blocked while acting.
/// </summary>
internal static class MayAct
{
    public static readonly string[] AnyOf = [ImpersonationPermissions.Use, PlatformPermissions.Impersonate];
}

/// <summary>The permission to read the audit: <see cref="ImpersonationPermissions.AuditRead"/> or <see cref="ImpersonationPermissions.Manage"/>.</summary>
internal static class MayAudit
{
    public static readonly string[] AnyOf = [ImpersonationPermissions.AuditRead, ImpersonationPermissions.Manage];
}

/// <summary>GET /candidates?search=: the members who hold rights now, each with whether the caller may act as them.</summary>
public sealed class ListCandidates : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
        group.MapGet("/", HandleAsync)
            .RequirePermission(MayAct.AnyOf)
            .WithName("Impersonation_ListCandidates")
            .WithSummary("The members the caller might act as, with the rules' answer for each.");

    private static async Task<Results<Ok<IReadOnlyList<CandidateDto>>, ProblemHttpResult>> HandleAsync(string? search, ISender sender, CancellationToken ct) =>
        (await sender.Send(new ListCandidatesQuery(search), ct)).ToOkResult();
}

/// <summary>POST /sessions: start acting as a member; 201 with the session. Then ask for its ticket.</summary>
public sealed class StartSession : IEndpoint
{
    /// <summary>The request body: who, why (required), and for how many minutes (the tenant's usual length when null).</summary>
    public sealed record NewSession(string TargetUserId, string Reason, int? Minutes);

    public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
        group.MapPost("/", HandleAsync)
            .RequirePermission(MayAct.AnyOf)
            .WithName("Impersonation_StartSession")
            .WithSummary("Start acting as a member, with a reason, for a limited time.");

    private static async Task<Results<Created<SessionDto>, ProblemHttpResult>> HandleAsync(NewSession request, ClaimsPrincipal user, ISender sender,
        CancellationToken ct) =>
        (await sender.Send(new StartSessionCommand(request.TargetUserId, request.Reason, request.Minutes,
            user.FindFirst(PlatformClaims.Name)?.Value), ct)).ToCreatedResult(s => $"sessions/{s.Id}");
}

/// <summary>GET /sessions/current: the caller's running sessions.</summary>
public sealed class ListCurrentSessions : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
        group.MapGet("/current", HandleAsync)
            .RequireAuthorization()
            .WithName("Impersonation_ListCurrentSessions")
            .WithSummary("The caller's running sessions (as the actor).");

    private static async Task<Results<Ok<IReadOnlyList<SessionDto>>, ProblemHttpResult>> HandleAsync(ISender sender, CancellationToken ct) =>
        (await sender.Send(new ListCurrentSessionsQuery(), ct)).ToOkResult();
}

/// <summary>
/// POST /sessions/{id}/ticket: a one-time ticket for the token exchange, at the start and at every renewal. Any 4xx
/// means the session is not active for the caller (the host's contract); a 403 also ends it.
/// </summary>
public sealed class IssueTicket : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
        group.MapPost("/{id:guid}/ticket", HandleAsync)
            // Not a permission check here: a caller who lost the right must reach the handler, which ends the session.
            .RequireAuthorization()
            .WithName("Impersonation_IssueTicket")
            .WithSummary("A one-time ticket for the identity service's token exchange; the rules are checked again.");

    private static async Task<Results<Ok<TicketDto>, ProblemHttpResult>> HandleAsync(Guid id, ISender sender, CancellationToken ct) =>
        (await sender.Send(new IssueTicketCommand(id), ct)).ToOkResult();
}

/// <summary>POST /sessions/{id}/end: "Return to me", or a manager ends anyone's; 204, 404 when it is already gone.</summary>
public sealed class EndSession : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
        group.MapPost("/{id:guid}/end", HandleAsync)
            .RequireAuthorization()
            .WithName("Impersonation_EndSession")
            .WithSummary("End a session: its actor, or anyone with impersonation.manage.");

    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(Guid id, ISender sender, CancellationToken ct) =>
        (await sender.Send(new EndSessionCommand(id), ct)).ToNoContentResult();
}

/// <summary>GET /sessions: the tenant's sessions, newest first, with their number of writes (the audit).</summary>
public sealed class ListSessions : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
        group.MapGet("/", HandleAsync)
            .RequirePermission(MayAudit.AnyOf)
            .WithName("Impersonation_ListSessions")
            .WithSummary("The tenant's sessions, filtered by person, state and start time; a page at a time.");

    private static async Task<Results<Ok<Page<SessionRow>>, ProblemHttpResult>> HandleAsync(
        string? search, string? actorId, string? targetUserId, bool? running, DateTimeOffset? from, DateTimeOffset? to,
        ISender sender, CancellationToken ct, int page = 1, int pageSize = 50) =>
        (await sender.Send(new ListSessionsQuery(new SessionFilter(search, actorId, targetUserId, running, from, to), page, pageSize), ct)).ToOkResult();
}

/// <summary>POST /sessions/end-all: a manager ends every running session, or only an actor's or a member's.</summary>
public sealed class EndAllSessions : IEndpoint
{
    public sealed record EndAll(string? ActorId, string? TargetUserId);

    public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
        group.MapPost("/end-all", HandleAsync)
            .RequirePermission(ImpersonationPermissions.Manage)
            .WithName("Impersonation_EndAllSessions")
            .WithSummary("End every running session of the tenant (or an actor's, or a member's); returns how many ended.");

    private static async Task<Results<Ok<int>, ProblemHttpResult>> HandleAsync([FromBody] EndAll request, ISender sender, CancellationToken ct) =>
        (await sender.Send(new EndAllSessionsCommand(request.ActorId, request.TargetUserId), ct)).ToOkResult();
}

/// <summary>GET /audit: the writes made while acting, newest first.</summary>
public sealed class ListWrites : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
        group.MapGet("/", HandleAsync)
            .RequirePermission(MayAudit.AnyOf)
            .WithName("Impersonation_ListWrites")
            .WithSummary("The writes made while acting, filtered by session, person, route, method and time; a page at a time.");

    private static async Task<Results<Ok<Page<WriteRow>>, ProblemHttpResult>> HandleAsync(
        Guid? sessionId, string? actorId, string? targetUserId, string? path, string? method, DateTimeOffset? from, DateTimeOffset? to,
        ISender sender, CancellationToken ct, int page = 1, int pageSize = 50) =>
        (await sender.Send(new ListWritesQuery(new WriteFilter(sessionId, actorId, targetUserId, path, method, from, to), page, pageSize), ct)).ToOkResult();
}

/// <summary>
/// GET /audit/export: the same writes as a CSV file, oldest first, at most 50 000 rows. The header
/// <c>X-Audit-Truncated: true</c> says more matched.
/// </summary>
public sealed class ExportWrites : IEndpoint
{
    public const string TruncatedHeader = "X-Audit-Truncated";

    public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
        group.MapGet("/export", HandleAsync)
            .RequirePermission(MayAudit.AnyOf)
            .Produces(StatusCodes.Status200OK, contentType: "text/csv")
            .WithName("Impersonation_ExportWrites")
            .WithSummary("The writes made while acting, as CSV (UTF-8), with the same filters as the list.");

    private static async Task<Results<FileContentHttpResult, ProblemHttpResult>> HandleAsync(
        Guid? sessionId, string? actorId, string? targetUserId, string? path, string? method, DateTimeOffset? from, DateTimeOffset? to,
        HttpResponse response, ISender sender, CancellationToken ct)
    {
        var result = await sender.Send(new ExportWritesQuery(new WriteFilter(sessionId, actorId, targetUserId, path, method, from, to)), ct);
        if (!result.IsSuccess) return result.ToProblem();
        response.Headers[TruncatedHeader] = result.Value.Truncated ? "true" : "false";
        return TypedResults.File(result.Value.Content, "text/csv; charset=utf-8", result.Value.FileName);
    }
}

/// <summary>GET /notices/{id}: the caller's notice of a session that acted as them.</summary>
public sealed class GetNotice : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
        group.MapGet("/{id:guid}", HandleAsync)
            .RequireAuthorization()
            .WithName("Impersonation_GetNotice")
            .WithSummary("Who acted as the caller, when, why, and how many writes they made.");

    private static async Task<Results<Ok<NoticeDto>, ProblemHttpResult>> HandleAsync(Guid id, ISender sender, CancellationToken ct) =>
        (await sender.Send(new GetNoticeQuery(id), ct)).ToOkResult();
}

/// <summary>POST /notices/{id}/read: marks the notice read (it leaves My work); 204.</summary>
public sealed class MarkNoticeRead : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
        group.MapPost("/{id:guid}/read", HandleAsync)
            .RequireAuthorization()
            .WithName("Impersonation_MarkNoticeRead")
            .WithSummary("Marks the caller's notice read.");

    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(Guid id, ISender sender, CancellationToken ct) =>
        (await sender.Send(new MarkNoticeReadCommand(id), ct)).ToNoContentResult();
}

/// <summary>GET /settings: the tenant's limits.</summary>
public sealed class GetSettings : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
        group.MapGet("/", HandleAsync)
            .RequirePermission([.. MayAct.AnyOf, ImpersonationPermissions.Manage, PlatformPermissions.TenantsManage])
            .WithName("Impersonation_GetSettings")
            .WithSummary("The tenant's limits: the usual and the longest session.");

    private static async Task<Results<Ok<SettingsDto>, ProblemHttpResult>> HandleAsync(ISender sender, CancellationToken ct) =>
        (await sender.Send(new GetSettingsQuery(), ct)).ToOkResult();
}

/// <summary>PUT /settings: change the tenant's limits; 409 when they changed since <c>version</c>.</summary>
public sealed class UpdateSettings : IEndpoint
{
    public sealed record NewSettings(int DefaultMinutes, int MaxMinutes, int Version);

    public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
        group.MapPut("/", HandleAsync)
            .RequirePermission(ImpersonationPermissions.Manage, PlatformPermissions.TenantsManage)
            .WithName("Impersonation_UpdateSettings")
            .WithSummary("Change the tenant's limits (at most 60 minutes).");

    private static async Task<Results<Ok<SettingsDto>, ProblemHttpResult>> HandleAsync([FromBody] NewSettings request, ISender sender, CancellationToken ct) =>
        (await sender.Send(new UpdateSettingsCommand(request.DefaultMinutes, request.MaxMinutes, request.Version), ct)).ToOkResult();
}
