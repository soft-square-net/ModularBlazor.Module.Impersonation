using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using soft.square.net.WebApi.Contracts;
using soft.square.net.WebApi.Modules.Impersonation.Web.Configurations;

namespace soft.square.net.WebApi.Modules.Impersonation.Web;

/// <summary>
/// The module: its manifest (id, name, version, route prefix, default settings, permissions, work-item types) and its
/// services. The composition root: the runtime creates it, reads the manifest and calls <see cref="ConfigureServices"/>
/// on the module's own container; the endpoints are in <see cref="ImpersonationRoutes"/>, mapped under
/// <c>/api/impersonation</c>. Tenant data, schema "impersonation".
/// <para>The host owns the rest of impersonation (platform 1.0.0-preview.13): the token check on every request, the
/// blocked permissions, the write audit hook, the client's identity switch and the banner. This module is the session
/// source the host asks (<see cref="IActingSessionSource"/>).</para>
/// </summary>
public sealed class ImpersonationModule : IRuntimeModule
{
    public ModuleManifest Manifest { get; } = new("impersonation", "Impersonation", "0.1.0", "impersonation")
    {
        Description = "Act as another member for a limited time, with a reason, never with more rights than your own; every write is audited and the member is told afterwards.",
        DefaultSettings = new Dictionary<string, string?>
        {
            ["Impersonation:ClockInterval"] = "00:01:00",
            ["Impersonation:MaxCandidates"] = "200",
            ["Impersonation:Identity:ClientId"] = "webapi-impersonation",
            // Impersonation:Identity:Authority (default: the host's Auth:Authority) and ClientSecret are host overrides.
        },
        Permissions = ImpersonationPermissions.All,
        WorkItemTypes = ImpersonationEvents.WorkItemTypes,
    };

    public void ConfigureServices(IServiceCollection services, IConfiguration settings) => services.AddServiceConfigs(settings);
}
