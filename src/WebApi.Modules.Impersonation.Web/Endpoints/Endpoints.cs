using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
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
            .RequirePermission([.. MayAct.AnyOf, ImpersonationPermissions.Manage])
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
