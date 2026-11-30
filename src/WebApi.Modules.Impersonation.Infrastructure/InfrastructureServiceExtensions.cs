using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Data;
using soft.square.net.WebApi.Modules.Impersonation.Infrastructure.Clock;
using soft.square.net.WebApi.Modules.Impersonation.Infrastructure.Data;
using soft.square.net.WebApi.Modules.Impersonation.Infrastructure.Identity;
using soft.square.net.WebApi.Modules.Impersonation.UseCases.Audit;
using soft.square.net.WebApi.Modules.Impersonation.UseCases.Identity;

namespace soft.square.net.WebApi.Modules.Impersonation.Infrastructure;

public static class InfrastructureServiceExtensions
{
    /// <summary>
    /// The module's infrastructure, in the module's own container:
    /// <list type="bullet">
    /// <item>the tenant DbContext, and through it <c>IRepository&lt;T&gt;</c> / <c>IReadRepository&lt;T&gt;</c> for the
    /// sessions, the audit and the settings, and the audit's read side (<see cref="AuditReader"/>);</item>
    /// <item>integration events (the notices go out through the outbox);</item>
    /// <item>the identity service's ticket client (<see cref="IdentityTicketClient"/>, a singleton with its token);</item>
    /// <item>the clock (<see cref="SessionClock"/>), which ends expired sessions.</item>
    /// </list>
    /// </summary>
    public static IServiceCollection AddInfrastructureServices(this IServiceCollection services, IConfiguration settings)
    {
        services.AddTenantDbContext<ImpersonationDbContext>();
        services.AddIntegrationEvents<ImpersonationDbContext>(o => o.Source = "impersonation");
        services.AddScoped<IAuditReader, AuditReader>();

        services.Configure<IdentityTicketOptions>(settings.GetSection("Impersonation:Identity"));
        services.AddSingleton<IdentityTicketClient>();
        services.AddSingleton<IIdentityTickets>(sp => sp.GetRequiredService<IdentityTicketClient>());

        services.AddSingleton<SessionClockTenants>();
        services.AddSingleton<ITenantInitializer>(sp => sp.GetRequiredService<SessionClockTenants>()); // last: migrated
        services.AddSingleton<SessionClock>();
        services.AddHostedService(sp => sp.GetRequiredService<SessionClock>());
        return services;
    }
}
