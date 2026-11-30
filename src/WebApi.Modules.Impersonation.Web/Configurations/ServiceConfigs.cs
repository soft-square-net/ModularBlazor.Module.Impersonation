using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using soft.square.net.WebApi.Modules.Impersonation.Infrastructure;
using soft.square.net.WebApi.Modules.Impersonation.UseCases;
using soft.square.net.WebApi.Modules.Impersonation.UseCases.Acting;
using soft.square.net.WebApi.Modules.Impersonation.UseCases.Rules;

namespace soft.square.net.WebApi.Modules.Impersonation.Web.Configurations;

public static class ServiceConfigs
{
    /// <summary>
    /// Everything the module registers, in the module's own container (never the host's): settings, data access, the
    /// identity ticket client and the clock, the rules, the host's session source, and the mediator with every handler.
    /// </summary>
    public static IServiceCollection AddServiceConfigs(this IServiceCollection services, IConfiguration settings)
    {
        services.Configure<ImpersonationOptions>(settings.GetSection("Impersonation"));
        services.AddInfrastructureServices(settings);

        services.AddScoped<ImpersonationRules>();
        // Exactly one in the whole platform: without it every impersonated token is refused.
        services.AddScoped<IActingSessionSource, ActingSessionSource>();

        services.AddMediatorSourceGen();
        return services;
    }
}
