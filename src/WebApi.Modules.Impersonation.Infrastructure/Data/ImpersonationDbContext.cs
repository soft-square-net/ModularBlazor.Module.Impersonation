using System.Reflection;
using Microsoft.EntityFrameworkCore;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Data;
using soft.square.net.WebApi.Modules.Impersonation.Core.AuditAggregate;
using soft.square.net.WebApi.Modules.Impersonation.Core.SessionAggregate;
using soft.square.net.WebApi.Modules.Impersonation.Core.SettingsAggregate;

namespace soft.square.net.WebApi.Modules.Impersonation.Infrastructure.Data;

/// <summary>
/// The module's tenant data: schema "impersonation" in each tenant's database (table prefix on engines without schemas).
/// The sessions, the writes made while acting (the audit) and the tenant's limits. The platform's
/// <see cref="TenantDbContext"/> adds the tenant filter on every <c>ITenantOwned</c> entity and stamps the tenant on save.
/// <para><see cref="UsesIntegrationEvents"/> maps the platform's integration outbox and inbox: the module publishes the
/// notices of ended sessions as work items (My work).</para>
/// </summary>
public sealed class ImpersonationDbContext(DbContextOptions<ImpersonationDbContext> options, ITenantContext tenant) : TenantDbContext(options, tenant)
{
    protected override string Schema => "impersonation";

    protected override bool UsesIntegrationEvents => true;

    public DbSet<ImpersonationSession> Sessions => Set<ImpersonationSession>();

    public DbSet<ActingAuditEntry> Audit => Set<ActingAuditEntry>();

    public DbSet<ImpersonationSettings> Settings => Set<ImpersonationSettings>();

    protected override void ConfigureModel(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyConfigurationsFromAssembly(Assembly.GetExecutingAssembly());
}
