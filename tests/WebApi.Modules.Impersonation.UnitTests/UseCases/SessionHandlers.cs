using Ardalis.Specification;
using soft.square.net.WebApi.Contracts.Messaging;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Modules.Impersonation.Core.AuditAggregate;
using soft.square.net.WebApi.Modules.Impersonation.Core.SessionAggregate;
using soft.square.net.WebApi.Modules.Impersonation.Core.SettingsAggregate;
using soft.square.net.WebApi.Modules.Impersonation.UseCases;
using soft.square.net.WebApi.Modules.Impersonation.UseCases.Acting;
using soft.square.net.WebApi.Modules.Impersonation.UseCases.Identity;
using soft.square.net.WebApi.Modules.Impersonation.UseCases.Notices;
using soft.square.net.WebApi.Modules.Impersonation.UseCases.Rules;
using soft.square.net.WebApi.Modules.Impersonation.UseCases.Sessions;

namespace soft.square.net.WebApi.Modules.Impersonation.UnitTests.UseCases;

/// <summary>The session use cases over substituted repositories and platform contracts: no database, no host.</summary>
public class SessionHandlers
{
    private readonly IRepository<ImpersonationSession> _sessions = Substitute.For<IRepository<ImpersonationSession>>();
    private readonly IReadRepository<ImpersonationSettings> _settings = Substitute.For<IReadRepository<ImpersonationSettings>>();
    private readonly IRepository<ActingAuditEntry> _audit = Substitute.For<IRepository<ActingAuditEntry>>();
    private readonly IAccessScopes _access = Substitute.For<IAccessScopes>();
    private readonly IGrantStore _grants = Substitute.For<IGrantStore>();
    private readonly IUserNames _names = Substitute.For<IUserNames>();
    private readonly IIntegrationEvents _events = Substitute.For<IIntegrationEvents>();
    private readonly IIdentityTickets _tickets = Substitute.For<IIdentityTickets>();
    private readonly ITenantContext _tenant = Substitute.For<ITenantContext>();
    private readonly TestClock _clock = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public SessionHandlers()
    {
        _tenant.TenantId.Returns("acme");
        _grants.ListAsync(Arg.Any<string?>(), null, Arg.Any<CancellationToken>()).Returns([]);
        _sessions.ListAsync(Arg.Any<ISpecification<ImpersonationSession>>(), Arg.Any<CancellationToken>()).Returns([]);
        _sessions.AddAsync(Arg.Any<ImpersonationSession>(), Arg.Any<CancellationToken>()).Returns(call => call.Arg<ImpersonationSession>());
        _names.ResolveAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(call => call.Arg<IReadOnlyCollection<string>>().Select(id => new UserDisplayName(id, $"Name of {id}")).ToList());
    }

    private ImpersonationRules Rules => new(_access, _grants, _clock);

    private void SignedInAs(string user, bool use = true, bool manage = false)
    {
        _access.UserId.Returns(user);
        _access.HasPermissionAsync(ImpersonationPermissions.Use, Arg.Any<CancellationToken>()).Returns(use);
        _access.HasPermissionAsync(ImpersonationPermissions.Manage, Arg.Any<CancellationToken>()).Returns(manage);
    }

    private ImpersonationSession Stored(string actor = "admin", string target = "editor", int minutes = 30)
    {
        var session = ImpersonationSession.Start(actor, "Ahmed", target, "Mona", "Support ticket", minutes, false, _clock.Now);
        _sessions.FirstOrDefaultAsync(Arg.Any<ISpecification<ImpersonationSession>>(), Arg.Any<CancellationToken>()).Returns(session);
        return session;
    }

    private StartSessionHandler Start => new(Rules, _tenant, _sessions, _settings, _names, _events, _clock);
    private IssueTicketHandler Ticket => new(Rules, _tenant, _sessions, _tickets, _events, _access, _clock);
    private EndSessionHandler End => new(_sessions, _events, _access, _clock);

    [Fact]
    public async Task StartRefusesAMemberWithMoreRights()
    {
        SignedInAs("admin");
        _grants.ListAsync("editor", null, Arg.Any<CancellationToken>())
            .Returns([new AccessGrant(Guid.NewGuid(), "acme", "editor", "shifts.lead", AccessScope.Tenant, null, null, GrantSources.Standing, _clock.Now, null)]);

        var result = await Start.Handle(new StartSessionCommand("editor", "Support ticket", null, "Ahmed"), Ct);

        result.Status.ShouldBe(ResultStatus.Forbidden);
        await _sessions.DidNotReceiveWithAnyArgs().AddAsync(default!, Ct);
    }

    [Fact]
    public async Task StartNeedsAReasonAndALengthWithinTheTenantsLimit()
    {
        SignedInAs("admin");
        var limits = ImpersonationSettings.Defaults();
        limits.Change(10, 20, "manager", _clock.Now);
        _settings.GetByIdAsync(ImpersonationSettings.TheId, Arg.Any<CancellationToken>()).Returns(limits);

        (await Start.Handle(new StartSessionCommand("editor", " ", null, null), Ct)).Status.ShouldBe(ResultStatus.Invalid);
        (await Start.Handle(new StartSessionCommand("editor", "why", 21, null), Ct)).Status.ShouldBe(ResultStatus.Invalid);

        var started = await Start.Handle(new StartSessionCommand("editor", "why", null, "Ahmed"), Ct);
        started.IsSuccess.ShouldBeTrue();
        started.Value.ExpiresAt.ShouldBe(_clock.Now.AddMinutes(10));
    }

    [Fact]
    public async Task StartEndsTheActorsOtherSessionAndTellsItsMember()
    {
        SignedInAs("admin");
        var earlier = ImpersonationSession.Start("admin", "Ahmed", "writer", null, "Earlier", 30, false, _clock.Now);
        _sessions.ListAsync(Arg.Any<ISpecification<ImpersonationSession>>(), Arg.Any<CancellationToken>()).Returns([earlier]);

        var result = await Start.Handle(new StartSessionCommand("editor", "Support ticket", 15, "Ahmed"), Ct);

        result.IsSuccess.ShouldBeTrue();
        result.Value.TargetName.ShouldBe("Name of editor");
        earlier.EndReason.ShouldBe(SessionEndReasons.Replaced);
        _events.Received(1).Publish("impersonation.work-item-assigned.v1", Arg.Any<object>(), $"impersonation:notice:{earlier.Id}",
            Arg.Any<string?>(), Arg.Any<string?>());
        await _sessions.Received(1).AddAsync(Arg.Is<ImpersonationSession>(s => s.TargetUserId == "editor" && s.ActorName == "Ahmed"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ATicketIsForTheActorOfAnActiveSessionOnly()
    {
        var session = Stored();

        SignedInAs("someone-else");
        (await Ticket.Handle(new IssueTicketCommand(session.Id), Ct)).Status.ShouldBe(ResultStatus.NotFound);

        SignedInAs("admin");
        _clock.Advance(TimeSpan.FromMinutes(31));
        (await Ticket.Handle(new IssueTicketCommand(session.Id), Ct)).Status.ShouldBe(ResultStatus.NotFound);
        await _tickets.DidNotReceiveWithAnyArgs().IssueAsync(default!, Ct);
    }

    [Fact]
    public async Task ATicketCarriesTheSessionToTheIdentityService()
    {
        var session = Stored();
        SignedInAs("admin");
        _tickets.IssueAsync(Arg.Any<IdentityTicketRequest>(), Arg.Any<CancellationToken>())
            .Returns(new IdentityTicket("t-1", _clock.Now.AddSeconds(60), session.ExpiresAt));

        var result = await Ticket.Handle(new IssueTicketCommand(session.Id), Ct);

        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldBe(new TicketDto("t-1", session.ExpiresAt));
        await _tickets.Received(1).IssueAsync(new IdentityTicketRequest("acme", "admin", "editor", session.Id.ToString(), session.ExpiresAt),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ARenewalEndsTheSessionWhenTheActorLostTheRight()
    {
        var session = Stored();
        SignedInAs("admin", use: false);

        var result = await Ticket.Handle(new IssueTicketCommand(session.Id), Ct);

        result.Status.ShouldBe(ResultStatus.Forbidden);
        session.EndReason.ShouldBe(SessionEndReasons.Refused);
        _events.ReceivedWithAnyArgs(1).Publish(default!, default!, default!);
        await _sessions.Received(1).UpdateAsync(session, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ARefusalOfTheIdentityServiceEndsTheSessionButAnOutageDoesNot()
    {
        var session = Stored();
        SignedInAs("admin");
        _tickets.IssueAsync(Arg.Any<IdentityTicketRequest>(), Arg.Any<CancellationToken>())
            .Returns(Result<IdentityTicket>.Unavailable("down"), Result<IdentityTicket>.Conflict("The member's account is locked."));

        (await Ticket.Handle(new IssueTicketCommand(session.Id), Ct)).Status.ShouldBe(ResultStatus.Unavailable);
        session.IsEnded.ShouldBeFalse();

        var refused = await Ticket.Handle(new IssueTicketCommand(session.Id), Ct);
        refused.Status.ShouldBe(ResultStatus.Forbidden);
        refused.Errors.Single().ShouldContain("locked");
        session.EndReason.ShouldBe(SessionEndReasons.Refused);
    }

    [Fact]
    public async Task NoTicketWhileActing()
    {
        var session = Stored();
        SignedInAs("admin");
        _access.IsActing.Returns(true);

        (await Ticket.Handle(new IssueTicketCommand(session.Id), Ct)).Status.ShouldBe(ResultStatus.Forbidden);
        session.IsEnded.ShouldBeFalse();
    }

    [Fact]
    public async Task TheActorReturnsAManagerEndsAndOthersSeeNothing()
    {
        var session = Stored();

        SignedInAs("stranger");
        (await End.Handle(new EndSessionCommand(session.Id), Ct)).Status.ShouldBe(ResultStatus.NotFound);

        SignedInAs("admin");
        (await End.Handle(new EndSessionCommand(session.Id), Ct)).IsSuccess.ShouldBeTrue();
        session.EndReason.ShouldBe(SessionEndReasons.Returned);
        (await End.Handle(new EndSessionCommand(session.Id), Ct)).Status.ShouldBe(ResultStatus.NotFound);

        var other = Stored(actor: "lead");
        SignedInAs("manager", use: false, manage: true);
        (await End.Handle(new EndSessionCommand(other.Id), Ct)).IsSuccess.ShouldBeTrue();
        other.EndReason.ShouldBe(SessionEndReasons.Ended);
        other.EndedBy.ShouldBe("manager");
    }

    [Fact]
    public async Task TheClockEndsExpiredSessionsAndSendsTheirNotices()
    {
        var a = ImpersonationSession.Start("admin", null, "editor", null, "why", 5, false, _clock.Now);
        var b = ImpersonationSession.Start("lead", null, "writer", null, "why", 10, false, _clock.Now);
        _sessions.ListAsync(Arg.Any<ISpecification<ImpersonationSession>>(), Arg.Any<CancellationToken>()).Returns([a, b]);
        _clock.Advance(TimeSpan.FromMinutes(11));

        var ended = await new ExpireSessionsHandler(_sessions, _events, _clock).Handle(new ExpireSessionsCommand(), Ct);

        ended.ShouldBe(2);
        a.EndedAt.ShouldBe(a.ExpiresAt);
        b.EndReason.ShouldBe(SessionEndReasons.Expired);
        _events.ReceivedWithAnyArgs(2).Publish(default!, default!, default!);
        await _sessions.Received(1).UpdateRangeAsync(Arg.Any<IEnumerable<ImpersonationSession>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TheNoticeIsTheTargetsOnlyAndOnlyOnceTheSessionEnded()
    {
        var session = Stored();
        var reader = Substitute.For<IReadRepository<ImpersonationSession>>();
        reader.FirstOrDefaultAsync(Arg.Any<ISpecification<ImpersonationSession>>(), Arg.Any<CancellationToken>()).Returns(session);
        var audit = Substitute.For<IReadRepository<ActingAuditEntry>>();
        audit.CountAsync(Arg.Any<ISpecification<ActingAuditEntry>>(), Arg.Any<CancellationToken>()).Returns(3);
        var get = new GetNoticeHandler(reader, audit, _access);

        SignedInAs("editor");
        (await get.Handle(new GetNoticeQuery(session.Id), Ct)).Status.ShouldBe(ResultStatus.NotFound); // still running

        session.End("admin", SessionEndReasons.Returned, _clock.Now);
        var notice = await get.Handle(new GetNoticeQuery(session.Id), Ct);
        notice.IsSuccess.ShouldBeTrue();
        notice.Value.Writes.ShouldBe(3);
        notice.Value.Read.ShouldBeFalse();

        SignedInAs("admin");
        (await get.Handle(new GetNoticeQuery(session.Id), Ct)).Status.ShouldBe(ResultStatus.NotFound);

        SignedInAs("editor");
        (await new MarkNoticeReadHandler(_sessions, _events, _access).Handle(new MarkNoticeReadCommand(session.Id), Ct)).IsSuccess.ShouldBeTrue();
        session.NoticeState.ShouldBe(NoticeStates.Read);
        _events.Received(1).Publish("impersonation.work-item-state-changed.v1", Arg.Any<object>(), Arg.Any<string>(),
            Arg.Any<string?>(), Arg.Any<string?>());
    }

    [Fact]
    public async Task TheHostIsToldASessionIsActiveForItsOwnActorAndTargetOnly()
    {
        var session = Stored();
        session.TenantId = "acme";
        var reader = Substitute.For<IReadRepository<ImpersonationSession>>();
        reader.FirstOrDefaultAsync(Arg.Any<ISpecification<ImpersonationSession>>(), Arg.Any<CancellationToken>()).Returns(session);
        var source = new ActingSessionSource(reader, _audit, _clock);
        var id = session.Id.ToString();

        (await source.CheckAsync(new ActingSessionQuery("acme", id, "admin", "editor"), Ct)).ShouldBe(new ActingSessionStatus(true, session.ExpiresAt));
        (await source.CheckAsync(new ActingSessionQuery("acme", id, "someone", "editor"), Ct)).Active.ShouldBeFalse();
        (await source.CheckAsync(new ActingSessionQuery("acme", id, "admin", "writer"), Ct)).Active.ShouldBeFalse();
        (await source.CheckAsync(new ActingSessionQuery("globex", id, "admin", "editor"), Ct)).Active.ShouldBeFalse();
        (await source.CheckAsync(new ActingSessionQuery("acme", "not-a-guid", "admin", "editor"), Ct)).Active.ShouldBeFalse();

        _clock.Advance(TimeSpan.FromMinutes(30));
        (await source.CheckAsync(new ActingSessionQuery("acme", id, "admin", "editor"), Ct)).Active.ShouldBeFalse();
    }

    [Fact]
    public async Task EachWriteIsRecorded()
    {
        var source = new ActingSessionSource(Substitute.For<IReadRepository<ImpersonationSession>>(), _audit, _clock);
        var session = Guid.CreateVersion7();

        await source.RecordWriteAsync(new ActingWrite("acme", session.ToString(), "admin", "editor", "post", "/api/content/posts",
            "POST /api/content/posts", 201, "corr-1", _clock.Now), Ct);

        await _audit.Received(1).AddAsync(Arg.Is<ActingAuditEntry>(e => e.SessionId == session && e.Method == "POST"
            && e.StatusCode == 201 && e.ActorId == "admin" && e.TargetUserId == "editor"), Arg.Any<CancellationToken>());
    }
}
