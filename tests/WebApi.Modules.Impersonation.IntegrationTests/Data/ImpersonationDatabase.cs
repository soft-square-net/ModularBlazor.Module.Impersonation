using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Modules.Impersonation.Infrastructure.Data;

namespace soft.square.net.WebApi.Modules.Impersonation.IntegrationTests.Data;

/// <summary>
/// One in-memory SQLite database with the module's model (EnsureCreated, not the per-provider migrations: those are
/// checked with <c>dotnet ef migrations has-pending-model-changes</c>). Each <see cref="For"/> call is a new context,
/// as a new request would get, for the given tenant.
/// </summary>
public sealed class ImpersonationDatabase : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly DbContextOptions<ImpersonationDbContext> _options;

    public ImpersonationDatabase()
    {
        _connection.Open();
        _options = new DbContextOptionsBuilder<ImpersonationDbContext>().UseSqlite(_connection)
            .ReplaceService<IModelCustomizer, SortableTimes>().Options;
        using var context = For("acme");
        context.Database.EnsureCreated();
    }

    /// <summary>SQLite cannot compare or order DateTimeOffset, which every engine the module runs on can: stored as a number here.</summary>
    private sealed class SortableTimes(ModelCustomizerDependencies dependencies) : RelationalModelCustomizer(dependencies)
    {
        public override void Customize(ModelBuilder modelBuilder, DbContext context)
        {
            base.Customize(modelBuilder, context);
            foreach (var property in modelBuilder.Model.GetEntityTypes().SelectMany(t => t.GetProperties())
                         .Where(p => (Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType) == typeof(DateTimeOffset)))
                property.SetValueConverter(new DateTimeOffsetToBinaryConverter());
        }
    }

    public ImpersonationDbContext For(string? tenantId) => new(_options, new TestTenant(tenantId));

    public void Dispose() => _connection.Dispose();

    private sealed class TestTenant(string? id) : ITenantContext
    {
        public TenantInfo? Tenant { get; } = id is null ? null : new TenantInfo(id, id, TenantStatus.Active, [], "", "");
        public string? ResolvedBy => "test";
    }
}
