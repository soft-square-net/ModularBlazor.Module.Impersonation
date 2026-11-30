using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Data;
using soft.square.net.WebApi.Modules.Impersonation.Core.AuditAggregate;
using soft.square.net.WebApi.Modules.Impersonation.Core.SessionAggregate;
using soft.square.net.WebApi.Modules.Impersonation.Infrastructure.Data;
using soft.square.net.WebApi.Modules.Impersonation.UseCases.Audit;

namespace soft.square.net.WebApi.Modules.Impersonation.MigrationTests;

/// <summary>
/// One engine's migration set against a real database of that engine in Docker:
/// <list type="number">
/// <item>its model snapshot matches the model (no pending model changes; no database needed);</item>
/// <item>every migration applies to an empty database;</item>
/// <item>the audit's queries translate and answer right on this engine: the sessions with their correlated write count,
/// the running state, the case-insensitive search, the writes with the left join to their session, the filters, the
/// pages and the export cap, each tenant seeing only its own rows;</item>
/// <item>every migration's Down runs (down to an empty schema), and every Up again.</item>
/// </list>
/// Without Docker the database tests are skipped.
/// </summary>
public abstract class MigrationHarness
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);
    private static readonly SessionFilter AllSessions = new(null, null, null, null, null, null);
    private static readonly WriteFilter AllWrites = new(null, null, null, null, null, null, null);

    protected abstract DatabaseProvider Provider { get; }

    /// <summary>The engine's container (not started).</summary>
    protected abstract IDatabaseContainer CreateContainer();

    /// <summary>A connection string that is never opened (the model check needs none).</summary>
    protected abstract string OfflineConnection { get; }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void TheModelSnapshotMatchesTheModel()
    {
        using var context = Context(OfflineConnection, "acme");

        context.Database.HasPendingModelChanges().ShouldBeFalse($"{Provider}: the model has changes no migration has: add one.");
    }

    [Fact]
    public async Task AppliesEveryMigrationAndTheAuditQueriesRunHere()
    {
        await using var container = await StartAsync();
        var connection = container.GetConnectionString();

        await using (var context = Context(connection, "acme"))
            await context.Database.MigrateAsync(Ct);

        // Two tenants in one database: each sees only its own rows.
        var old = await SessionAsync(connection, "admin", "editor", Now.AddHours(-2), targetName: "Mona Ali");
        var running = await SessionAsync(connection, "lead", "writer", Now.AddMinutes(-5), targetName: "Sara");
        await SessionAsync(connection, "admin", "editor", Now, tenant: "globex");
        await WriteAsync(connection, old, "post", "/api/content/posts", Now.AddHours(-2));
        await WriteAsync(connection, old, "delete", "/api/content/posts/7", Now.AddHours(-2).AddMinutes(1));
        await WriteAsync(connection, running, "put", "/api/menus/main", Now.AddMinutes(-4));

        await using (var context = Context(connection, "acme"))
        {
            var reader = new AuditReader(context);

            var sessions = await reader.SessionsAsync(AllSessions, Now, 1, 50, Ct);
            sessions.Total.ShouldBe(2);
            sessions.Items.Select(s => s.Id).ShouldBe([running.Id, old.Id]); // newest first
            sessions.Items[0].Running.ShouldBeTrue();
            sessions.Items[1].Running.ShouldBeFalse(); // its 30 minutes ran out
            sessions.Items.Select(s => s.Writes).ShouldBe([1, 2]); // the correlated count

            (await reader.SessionsAsync(AllSessions with { Search = "MONA a" }, Now, 1, 50, Ct)).Items.Single().Id.ShouldBe(old.Id);
            (await reader.SessionsAsync(AllSessions with { ActorId = "lead" }, Now, 1, 50, Ct)).Total.ShouldBe(1);
            (await reader.SessionsAsync(AllSessions with { Running = true }, Now, 1, 50, Ct)).Total.ShouldBe(1);
            (await reader.SessionsAsync(AllSessions with { Running = false }, Now, 1, 50, Ct)).Total.ShouldBe(1);
            (await reader.SessionsAsync(AllSessions with { From = Now.AddHours(-1) }, Now, 1, 50, Ct)).Total.ShouldBe(1);
            (await reader.SessionsAsync(AllSessions, Now, 2, 1, Ct)).Items.Single().Id.ShouldBe(old.Id); // the second page

            var writes = await reader.WritesAsync(AllWrites, 1, 2, Ct);
            writes.Total.ShouldBe(3);
            writes.Items.Count.ShouldBe(2);
            writes.Items[0].Path.ShouldBe("/api/menus/main"); // newest first
            writes.Items[0].ActorName.ShouldBe("Name of lead"); // from the session, through the left join
            writes.Items[0].Reason.ShouldBe("Support ticket");

            (await reader.WritesAsync(AllWrites with { SessionId = old.Id }, 1, 50, Ct)).Total.ShouldBe(2);
            (await reader.WritesAsync(AllWrites with { Method = "delete" }, 1, 50, Ct)).Items.Single().Path.ShouldBe("/api/content/posts/7");
            (await reader.WritesAsync(AllWrites with { Path = "CONTENT" }, 1, 50, Ct)).Total.ShouldBe(2);
            (await reader.WritesAsync(AllWrites with { TargetUserId = "writer" }, 1, 50, Ct)).Total.ShouldBe(1);
            (await reader.WritesAsync(AllWrites with { To = Now.AddHours(-1) }, 1, 50, Ct)).Total.ShouldBe(2);

            var (rows, truncated) = await reader.ExportAsync(AllWrites, 2, Ct);
            rows.Select(r => r.Path).ShouldBe(["/api/content/posts", "/api/content/posts/7"]); // oldest first
            truncated.ShouldBeTrue();
            (await reader.ExportAsync(AllWrites, 3, Ct)).Truncated.ShouldBeFalse();
        }

        await using (var context = Context(connection, "globex"))
            (await new AuditReader(context).SessionsAsync(AllSessions, Now, 1, 50, Ct)).Total.ShouldBe(1);

        // Every Down, then every Up again.
        await using (var context = Context(connection, "acme"))
        {
            var migrator = context.GetService<IMigrator>();
            await migrator.MigrateAsync(Migration.InitialDatabase, cancellationToken: Ct);
            (await context.Database.GetAppliedMigrationsAsync(Ct)).ShouldBeEmpty();
            await migrator.MigrateAsync(cancellationToken: Ct);
            (await context.Database.GetPendingMigrationsAsync(Ct)).ShouldBeEmpty();
        }
    }

    private async Task<ImpersonationSession> SessionAsync(string connection, string actor, string target, DateTimeOffset at,
        string tenant = "acme", string targetName = "Mona")
    {
        await using var context = Context(connection, tenant);
        return await new EfRepository<ImpersonationSession>(context)
            .AddAsync(ImpersonationSession.Start(actor, $"Name of {actor}", target, targetName, "Support ticket", 30, false, at), Ct);
    }

    private async Task WriteAsync(string connection, ImpersonationSession session, string method, string path, DateTimeOffset at)
    {
        await using var context = Context(connection, "acme");
        await new EfRepository<ActingAuditEntry>(context)
            .AddAsync(ActingAuditEntry.Record(session.Id, session.ActorId, session.TargetUserId, method, path, null, 200, "corr", at), Ct);
    }

    private async Task<IDatabaseContainer> StartAsync()
    {
        IDatabaseContainer container;
        try
        {
            container = CreateContainer();
            await container.StartAsync(Ct);
        }
        catch (Exception e) when (e is DockerUnavailableException || e.InnerException is DockerUnavailableException)
        {
            Assert.Skip($"{Provider}: Docker is not available ({e.Message}).");
            throw; // not reached
        }
        return container;
    }

    /// <summary>A context on <paramref name="connection"/> with this engine's migration set, as the platform builds it.</summary>
    private ImpersonationDbContext Context(string connection, string tenant)
    {
        var services = new ServiceCollection();
        services.AddScoped<DomainEventDispatcher>();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        var provider = services.BuildServiceProvider().CreateScope().ServiceProvider;

        var options = new DbContextOptionsBuilder<ImpersonationDbContext>();
        DatabaseProviderAdapter.For(Provider).Use(options, connection, "impersonation_tests");
        options.ReplaceService<IMigrationsAssembly, ProviderMigrationsAssembly>();
        options.UseApplicationServiceProvider(provider);
        return new ImpersonationDbContext(options.Options, new TestTenant(tenant));
    }

    private sealed class TestTenant(string id) : ITenantContext
    {
        public TenantInfo? Tenant { get; } = new(id, id, TenantStatus.Active, [], "", "impersonation_tests");
        public string? ResolvedBy => "test";
    }
}
