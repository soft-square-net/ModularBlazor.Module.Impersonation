using System.Collections.Concurrent;
using Mediator;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Modules.Impersonation.UseCases;
using soft.square.net.WebApi.Modules.Impersonation.UseCases.Sessions;

namespace soft.square.net.WebApi.Modules.Impersonation.Infrastructure.Clock;

/// <summary>
/// The tenants the module serves on this replica: added once the module's tenant initializers ran for one (registered
/// last, so its database has the module's tables), so the clock never queries a tenant that is not migrated yet.
/// </summary>
public sealed class SessionClockTenants : ITenantInitializer
{
    private readonly ConcurrentDictionary<string, bool> _ready = new(StringComparer.OrdinalIgnoreCase);

    public Task InitializeAsync(TenantInfo tenant, CancellationToken ct)
    {
        _ready[tenant.Id] = true;
        return Task.CompletedTask;
    }

    public bool IsReady(string tenantId) => _ready.ContainsKey(tenantId);
}

/// <summary>
/// The module's clock (a hosted service of the module's container, stopped on unload). Every
/// <see cref="ImpersonationOptions.ClockInterval"/> it ends, in every active tenant the module serves, the sessions whose
/// time ran out, and sends their notices (<see cref="ExpireSessionsCommand"/>). The host already refuses an expired
/// session's tokens by the clock; this only closes the rows and tells the members. Replicas may run it at the same
/// time: the session's concurrency token lets one ending win, and the loser tries again at the next tick.
/// </summary>
public sealed class SessionClock(IServiceProvider services, ITenantDirectory tenants, SessionClockTenants ready,
    IOptions<ImpersonationOptions> options, ILoggerFactory loggers) : BackgroundService
{
    private readonly ILogger _log = loggers.CreateLogger("soft.square.net.WebApi.Modules.Impersonation.Clock");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = options.Value.ClockInterval > TimeSpan.Zero ? options.Value.ClockInterval : TimeSpan.FromMinutes(1);
        using var timer = new PeriodicTimer(interval);
        do
        {
            try { await RunOnceAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception e) { _log.LogWarning(e, "The impersonation clock's tick failed; retrying in {Interval}.", interval); }
        } while (await WaitAsync(timer, stoppingToken));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken ct)
    {
        try { return await timer.WaitForNextTickAsync(ct); }
        catch (OperationCanceledException) { return false; }
    }

    /// <summary>One tick: every active tenant the module serves. Returns how many sessions ended.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var ended = 0;
        foreach (var tenant in tenants.All.Where(t => t.IsActive && ready.IsReady(t.Id)))
            ended += await TickAsync(tenant, ct);
        return ended;
    }

    private async Task<int> TickAsync(TenantInfo tenant, CancellationToken ct)
    {
        try
        {
            await using var scope = services.CreateTenantScope(tenant);
            var ended = await scope.ServiceProvider.GetRequiredService<ISender>().Send(new ExpireSessionsCommand(), ct);
            if (ended > 0) _log.LogInformation("Ended {Count} expired impersonation session(s) of tenant {Tenant}.", ended, tenant.Id);
            return ended;
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _log.LogWarning(e, "The impersonation clock could not run for tenant {Tenant}; it tries again at the next tick.", tenant.Id);
            return 0;
        }
    }
}
