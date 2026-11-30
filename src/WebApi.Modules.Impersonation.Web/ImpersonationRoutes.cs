using Carter;
using soft.square.net.WebApi.Modules.Impersonation.Web.Endpoints;

namespace soft.square.net.WebApi.Modules.Impersonation.Web;

/// <summary>
/// The module's route table, and its only Carter module (the runtime maps the Carter modules of the entry assembly,
/// under <c>/api/impersonation</c>). Every endpoint is listed here once, in the order of the OpenAPI document.
/// <para><c>sessions/{id}/ticket</c> and <c>sessions/{id}/end</c> are the host's fixed contract
/// (<c>ImpersonationRoutes</c> in ModularBlazor.Abstractions): the client's identity switch calls them, always with the
/// person's own token.</para>
/// </summary>
public sealed class ImpersonationRoutes : ICarterModule
{
    public void AddRoutes(IEndpointRouteBuilder app)
    {
        var candidates = app.MapGroup("/candidates").WithTags("Candidates").AddEndpointFilter<ImpersonationProblemsFilter>();
        ListCandidates.Map(candidates);

        var sessions = app.MapGroup("/sessions").WithTags("Sessions").AddEndpointFilter<ImpersonationProblemsFilter>();
        StartSession.Map(sessions);
        ListCurrentSessions.Map(sessions);
        IssueTicket.Map(sessions);
        EndSession.Map(sessions);
        ListSessions.Map(sessions);
        EndAllSessions.Map(sessions);

        var audit = app.MapGroup("/audit").WithTags("Audit").AddEndpointFilter<ImpersonationProblemsFilter>();
        ListWrites.Map(audit);
        ExportWrites.Map(audit);

        var notices = app.MapGroup("/notices").WithTags("Notices").AddEndpointFilter<ImpersonationProblemsFilter>();
        GetNotice.Map(notices);
        MarkNoticeRead.Map(notices);

        var settings = app.MapGroup("/settings").WithTags("Settings").AddEndpointFilter<ImpersonationProblemsFilter>();
        GetSettings.Map(settings);
        UpdateSettings.Map(settings);
    }
}
