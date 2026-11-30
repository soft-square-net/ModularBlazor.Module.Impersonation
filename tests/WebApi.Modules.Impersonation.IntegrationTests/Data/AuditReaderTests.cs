using soft.square.net.WebApi.Data;
using soft.square.net.WebApi.Modules.Impersonation.Core.AuditAggregate;
using soft.square.net.WebApi.Modules.Impersonation.Core.SessionAggregate;
using soft.square.net.WebApi.Modules.Impersonation.Infrastructure.Data;
using soft.square.net.WebApi.Modules.Impersonation.UseCases.Audit;

namespace soft.square.net.WebApi.Modules.Impersonation.IntegrationTests.Data;

/// <summary>The audit's read side on a real database: filters, write counts, the join to the sessions, pages and the export cap.</summary>
public sealed class AuditReaderTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);
    private static readonly SessionFilter AllSessions = new(null, null, null, null, null, null);
    private static readonly WriteFilter AllWrites = new(null, null, null, null, null, null, null);
    private readonly ImpersonationDatabase _database = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _database.Dispose();

    private async Task<ImpersonationSession> SessionAsync(string actor, string target, DateTimeOffset at, int minutes = 30, string tenant = "acme",
        string targetName = "Mona")
    {
        await using var context = _database.For(tenant);
        return await new EfRepository<ImpersonationSession>(context)
            .AddAsync(ImpersonationSession.Start(actor, $"Name of {actor}", target, targetName, "Support ticket", minutes, false, at), Ct);
    }

    private async Task WriteAsync(ImpersonationSession session, string method, string path, DateTimeOffset at, string tenant = "acme")
    {
        await using var context = _database.For(tenant);
        await new EfRepository<ActingAuditEntry>(context)
            .AddAsync(ActingAuditEntry.Record(session.Id, session.ActorId, session.TargetUserId, method, path, null, 200, "corr", at), Ct);
    }

    [Fact]
    public async Task ListsSessionsNewestFirstWithTheirWriteCountsAndState()
    {
        var old = await SessionAsync("admin", "editor", Now.AddHours(-2));
        var running = await SessionAsync("lead", "writer", Now.AddMinutes(-5));
        await WriteAsync(old, "post", "/api/content/posts", Now.AddHours(-2));
        await WriteAsync(old, "put", "/api/content/posts/1", Now.AddHours(-2).AddMinutes(1));
        await SessionAsync("admin", "editor", Now, tenant: "globex");

        await using var context = _database.For("acme");
        var page = await new AuditReader(context).SessionsAsync(AllSessions, Now, 1, 50, Ct);

        page.Total.ShouldBe(2);
        page.Items.Select(s => s.Id).ShouldBe([running.Id, old.Id]);
        page.Items[0].Running.ShouldBeTrue();
        page.Items[1].Running.ShouldBeFalse(); // its 30 minutes ran out, though the clock has not ended it yet
        page.Items[1].Writes.ShouldBe(2);
    }

    [Fact]
    public async Task FiltersSessionsByPersonStateAndDay()
    {
        await SessionAsync("admin", "editor", Now.AddDays(-3));
        var mona = await SessionAsync("admin", "writer", Now.AddMinutes(-1), targetName: "Mona Ali");
        await SessionAsync("lead", "editor", Now.AddMinutes(-2), targetName: "Sara");

        await using var context = _database.For("acme");
        var reader = new AuditReader(context);
        (await reader.SessionsAsync(AllSessions with { Search = "MONA a" }, Now, 1, 50, Ct)).Items.Select(s => s.Id).ShouldBe([mona.Id]);
        (await reader.SessionsAsync(AllSessions with { ActorId = "lead" }, Now, 1, 50, Ct)).Total.ShouldBe(1);
        (await reader.SessionsAsync(AllSessions with { Running = true }, Now, 1, 50, Ct)).Total.ShouldBe(2);
        (await reader.SessionsAsync(AllSessions with { Running = false }, Now, 1, 50, Ct)).Total.ShouldBe(1);
        (await reader.SessionsAsync(AllSessions with { From = Now.AddDays(-1) }, Now, 1, 50, Ct)).Total.ShouldBe(2);
        (await reader.SessionsAsync(AllSessions with { To = Now.AddDays(-1) }, Now, 1, 50, Ct)).Total.ShouldBe(1);
    }

    [Fact]
    public async Task ListsWritesWithTheirSessionsNamesAndFilters()
    {
        var session = await SessionAsync("admin", "editor", Now.AddMinutes(-10));
        var other = await SessionAsync("lead", "writer", Now.AddMinutes(-10));
        await WriteAsync(session, "post", "/api/content/posts", Now.AddMinutes(-9));
        await WriteAsync(session, "delete", "/api/content/posts/7", Now.AddMinutes(-8));
        await WriteAsync(other, "put", "/api/menus/main", Now.AddMinutes(-7));

        await using var context = _database.For("acme");
        var reader = new AuditReader(context);
        var all = await reader.WritesAsync(AllWrites, 1, 2, Ct);
        all.Total.ShouldBe(3);
        all.Items.Count.ShouldBe(2);
        all.Items[0].Path.ShouldBe("/api/menus/main"); // newest first
        all.Items[0].ActorName.ShouldBe("Name of lead");
        all.Items[0].Reason.ShouldBe("Support ticket");

        (await reader.WritesAsync(AllWrites with { SessionId = session.Id }, 1, 50, Ct)).Total.ShouldBe(2);
        (await reader.WritesAsync(AllWrites with { Method = "delete" }, 1, 50, Ct)).Items.Single().Path.ShouldBe("/api/content/posts/7");
        (await reader.WritesAsync(AllWrites with { Path = "CONTENT" }, 1, 50, Ct)).Total.ShouldBe(2);
        (await reader.WritesAsync(AllWrites with { TargetUserId = "writer" }, 1, 50, Ct)).Total.ShouldBe(1);
        (await reader.WritesAsync(AllWrites with { From = Now.AddMinutes(-8) }, 1, 50, Ct)).Total.ShouldBe(2);
    }

    [Fact]
    public async Task ExportsOldestFirstAndSaysWhenItWasCut()
    {
        var session = await SessionAsync("admin", "editor", Now.AddMinutes(-10));
        for (var i = 0; i < 3; i++) await WriteAsync(session, "post", $"/api/x/{i}", Now.AddMinutes(-9 + i));

        await using var context = _database.For("acme");
        var reader = new AuditReader(context);
        var (rows, truncated) = await reader.ExportAsync(AllWrites, 2, Ct);
        rows.Select(r => r.Path).ShouldBe(["/api/x/0", "/api/x/1"]);
        truncated.ShouldBeTrue();
        (await reader.ExportAsync(AllWrites, 3, Ct)).Truncated.ShouldBeFalse();
    }
}
