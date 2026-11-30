using soft.square.net.WebApi.Modules.Impersonation.UseCases;
using soft.square.net.WebApi.Modules.Impersonation.UseCases.Rules;

namespace soft.square.net.WebApi.Modules.Impersonation.UnitTests.UseCases;

/// <summary>Who may act, and as whom: the "never higher" rule over substituted grants and access scopes.</summary>
public class RulesTests
{
    private readonly IAccessScopes _access = Substitute.For<IAccessScopes>();
    private readonly IGrantStore _grants = Substitute.For<IGrantStore>();
    private readonly TestClock _clock = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ImpersonationRules Rules => new(_access, _grants, _clock);

    private AccessGrant Grant(string user, string permission, string scope = AccessScope.Tenant, DateTimeOffset? to = null) =>
        new(Guid.NewGuid(), "acme", user, permission, scope, null, to, GrantSources.Standing, _clock.Now, null);

    private void Holds(string user, params AccessGrant[] grants)
    {
        _grants.ListAsync(user, null, Arg.Any<CancellationToken>()).Returns(grants);
    }

    private void CallerHolds(params (string Permission, string Scope)[] held)
    {
        _access.HasPermissionAsync(Arg.Any<string>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(call => held.Any(h => h.Permission == call.ArgAt<string>(0)
                && (h.Scope == AccessScope.Tenant || call.ArgAt<IReadOnlyCollection<string>>(1).Contains(h.Scope))));
    }

    [Fact]
    public async Task AnActorNeedsASignInThePermissionAndNotToBeActing()
    {
        (await Rules.ActorAsync(Ct)).Status.ShouldBe(ResultStatus.Unauthorized);

        _access.UserId.Returns("admin");
        (await Rules.ActorAsync(Ct)).Status.ShouldBe(ResultStatus.Forbidden);

        _access.HasPermissionAsync(ImpersonationPermissions.Use, Arg.Any<CancellationToken>()).Returns(true);
        var tenantActor = await Rules.ActorAsync(Ct);
        tenantActor.IsSuccess.ShouldBeTrue();
        tenantActor.Value.Platform.ShouldBeFalse();

        _access.ActorId.Returns("someone");
        _access.IsActing.Returns(true);
        (await Rules.ActorAsync(Ct)).Status.ShouldBe(ResultStatus.Forbidden);
    }

    [Fact]
    public async Task APlatformAdminActsWithThePlatformPermission()
    {
        _access.UserId.Returns("root");
        _access.HasPermissionAsync(PlatformPermissions.Impersonate, Arg.Any<CancellationToken>()).Returns(true);

        var actor = await Rules.ActorAsync(Ct);

        actor.IsSuccess.ShouldBeTrue();
        actor.Value.Platform.ShouldBeTrue();
    }

    [Fact]
    public async Task NobodyActsAsThemself()
    {
        var check = await Rules.CheckTargetAsync(new ActorStanding("admin", Platform: true), "admin", Ct);

        check.Allowed.ShouldBeFalse();
    }

    [Theory]
    [InlineData("impersonation.use")]
    [InlineData("impersonation.manage")]
    [InlineData("access.grants.manage")]
    public async Task NobodyActsAsAMemberWhoManagesImpersonationOrGrants(string permission)
    {
        Holds("boss", Grant("boss", permission));

        var check = await Rules.CheckTargetAsync(new ActorStanding("root", Platform: true), "boss", Ct);

        check.Allowed.ShouldBeFalse();
        check.Refusal!.ShouldContain(permission);
    }

    [Fact]
    public async Task ATenantActorMustHoldEveryRightOfTheMember()
    {
        Holds("editor", Grant("editor", "content.write", "press:1"), Grant("editor", "shifts.read"));
        CallerHolds(("content.write", AccessScope.Tenant));

        var check = await Rules.CheckTargetAsync(new ActorStanding("admin", Platform: false), "editor", Ct);

        check.Allowed.ShouldBeFalse();
        check.Refusal!.ShouldContain("shifts.read");
        check.Permissions.ShouldBe(["content.write", "shifts.read"]);
    }

    [Fact]
    public async Task AScopedRightIsCoveredByTheSameScopeOrTenantWide()
    {
        Holds("editor", Grant("editor", "content.write", "press:1"), Grant("editor", "content.read", "press:2"));
        CallerHolds(("content.write", "press:1"), ("content.read", AccessScope.Tenant));

        (await Rules.CheckTargetAsync(new ActorStanding("admin", false), "editor", Ct)).Allowed.ShouldBeTrue();
    }

    [Fact]
    public async Task ARightInAnotherScopeDoesNotCover()
    {
        Holds("editor", Grant("editor", "content.write", "press:2"));
        CallerHolds(("content.write", "press:1"));

        var check = await Rules.CheckTargetAsync(new ActorStanding("admin", false), "editor", Ct);

        check.Allowed.ShouldBeFalse();
        check.Refusal!.ShouldContain("content.write (press:2)");
    }

    [Fact]
    public async Task AnEndedShiftGrantNoLongerCounts()
    {
        Holds("editor", Grant("editor", "shifts.lead", to: _clock.Now.AddMinutes(-1)), Grant("editor", "content.read"));
        CallerHolds(("content.read", AccessScope.Tenant));

        (await Rules.CheckTargetAsync(new ActorStanding("admin", false), "editor", Ct)).Allowed.ShouldBeTrue();
    }

    [Fact]
    public async Task APlatformAdminIsNotHeldToTheSubset()
    {
        Holds("editor", Grant("editor", "content.write"), Grant("editor", "shifts.lead"));
        CallerHolds();

        (await Rules.CheckTargetAsync(new ActorStanding("root", Platform: true), "editor", Ct)).Allowed.ShouldBeTrue();
    }

    [Fact]
    public async Task EveryoneIsListedButTheActorWithTheirAnswer()
    {
        _grants.ListAsync(null, null, Arg.Any<CancellationToken>()).Returns(
        [
            Grant("admin", "content.write"),
            Grant("editor", "content.write"),
            Grant("lead", "shifts.lead"),
        ]);
        CallerHolds(("content.write", AccessScope.Tenant));

        var answers = await Rules.CheckEveryoneAsync(new ActorStanding("admin", false), 10, Ct);

        answers.Select(a => a.UserId).ShouldBe(["editor", "lead"]);
        answers.Single(a => a.UserId == "editor").Check.Allowed.ShouldBeTrue();
        answers.Single(a => a.UserId == "lead").Check.Allowed.ShouldBeFalse();
    }
}
