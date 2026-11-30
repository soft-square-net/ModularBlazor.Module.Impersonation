using Microsoft.EntityFrameworkCore;
using soft.square.net.WebApi.Data;
using soft.square.net.WebApi.Modules.Impersonation.Core.AuditAggregate;
using soft.square.net.WebApi.Modules.Impersonation.Core.AuditAggregate.Specifications;
using soft.square.net.WebApi.Modules.Impersonation.Core.SessionAggregate;
using soft.square.net.WebApi.Modules.Impersonation.Core.SessionAggregate.Specifications;

namespace soft.square.net.WebApi.Modules.Impersonation.IntegrationTests.Data;

/// <summary>The module's mapping and specifications through the platform's repository, on a real database.</summary>
public sealed class EfRepositorySessions : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);
    private readonly ImpersonationDatabase _database = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _database.Dispose();

    private async Task<ImpersonationSession> AddAsync(string actor = "admin", string target = "editor", int minutes = 30,
        DateTimeOffset? at = null, string tenant = "acme")
    {
        await using var context = _database.For(tenant);
        return await new EfRepository<ImpersonationSession>(context)
            .AddAsync(ImpersonationSession.Start(actor, "Ahmed", target, "Mona", "Support ticket", minutes, false, at ?? Now), Ct);
    }

    [Fact]
    public async Task StoresASessionForItsTenantOnly()
    {
        var saved = await AddAsync();

        await using (var acme = _database.For("acme"))
        {
            var session = await new EfRepository<ImpersonationSession>(acme).FirstOrDefaultAsync(new SessionByIdSpec(saved.Id), Ct);
            session.ShouldNotBeNull();
            session.TenantId.ShouldBe("acme");
            session.Reason.ShouldBe("Support ticket");
        }
        await using (var globex = _database.For("globex"))
            (await new EfRepository<ImpersonationSession>(globex).FirstOrDefaultAsync(new SessionByIdSpec(saved.Id), Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task FindsTheActorsOpenSessionsAndTheExpiredOnes()
    {
        var old = await AddAsync(minutes: 5, at: Now.AddMinutes(-10));
        var running = await AddAsync(minutes: 30);
        var ended = await AddAsync(target: "writer");
        await AddAsync(actor: "lead");
        await using (var context = _database.For("acme"))
        {
            var repository = new EfRepository<ImpersonationSession>(context);
            var toEnd = await repository.FirstOrDefaultAsync(new SessionByIdSpec(ended.Id), Ct);
            toEnd!.End("admin", SessionEndReasons.Returned, Now);
            await repository.UpdateAsync(toEnd, Ct);
        }

        await using var reader = _database.For("acme");
        var sessions = new EfRepository<ImpersonationSession>(reader);
        (await sessions.ListAsync(new OpenSessionsOfActorSpec("admin"), Ct)).Select(s => s.Id).ShouldBe([running.Id, old.Id]);
        (await sessions.ListAsync(new ExpiredOpenSessionsSpec(Now, 10), Ct)).Select(s => s.Id).ShouldBe([old.Id]);
    }

    [Fact]
    public async Task OnlyOneOfTwoConcurrentEndingsWins()
    {
        var saved = await AddAsync();
        await using var first = _database.For("acme");
        await using var second = _database.For("acme");
        var a = await new EfRepository<ImpersonationSession>(first).FirstOrDefaultAsync(new SessionByIdSpec(saved.Id), Ct);
        var b = await new EfRepository<ImpersonationSession>(second).FirstOrDefaultAsync(new SessionByIdSpec(saved.Id), Ct);

        a!.End("admin", SessionEndReasons.Returned, Now);
        await new EfRepository<ImpersonationSession>(first).UpdateAsync(a, Ct);
        b!.End(null, SessionEndReasons.Expired, Now.AddMinutes(31));

        await Should.ThrowAsync<DbUpdateConcurrencyException>(() => new EfRepository<ImpersonationSession>(second).UpdateAsync(b, Ct));
    }

    [Fact]
    public async Task CountsTheWritesOfASession()
    {
        var saved = await AddAsync();
        await using (var context = _database.For("acme"))
        {
            var audit = new EfRepository<ActingAuditEntry>(context);
            for (var i = 0; i < 3; i++)
                await audit.AddAsync(ActingAuditEntry.Record(saved.Id, "admin", "editor", "post", $"/api/content/posts/{i}", null, 200, "c", Now.AddSeconds(i)), Ct);
            await audit.AddAsync(ActingAuditEntry.Record(Guid.CreateVersion7(), "admin", "writer", "put", "/x", null, 204, "c", Now), Ct);
        }

        await using var reader = _database.For("acme");
        (await new EfRepository<ActingAuditEntry>(reader).CountAsync(new AuditOfSessionSpec(saved.Id), Ct)).ShouldBe(3);
        (await new EfRepository<ActingAuditEntry>(reader).ListAsync(new AuditOfSessionSpec(saved.Id), Ct)).First().Method.ShouldBe("POST");
    }
}
