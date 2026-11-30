using soft.square.net.WebApi.Modules.Impersonation.Core.SessionAggregate;
using soft.square.net.WebApi.Modules.Impersonation.Core.SettingsAggregate;

namespace soft.square.net.WebApi.Modules.Impersonation.UnitTests.Core;

/// <summary>The session's and the settings' own rules.</summary>
public class SessionRules
{
    private static readonly DateTimeOffset Now = TestClock.Start;

    private static ImpersonationSession Session(int minutes = 30) =>
        ImpersonationSession.Start("admin", "Ahmed", "editor", "Mona", "  Ticket 42: the editor can not see her shifts  ", minutes, false, Now);

    [Fact]
    public void StartsWithTheReasonTrimmedAndTheEndSet()
    {
        var session = Session();

        session.Reason.ShouldBe("Ticket 42: the editor can not see her shifts");
        session.ExpiresAt.ShouldBe(Now.AddMinutes(30));
        session.IsActiveAt(Now.AddMinutes(29)).ShouldBeTrue();
        session.IsActiveAt(Now.AddMinutes(30)).ShouldBeFalse();
        session.NoticeState.ShouldBeNull();
        session.Id.ShouldNotBe(Guid.Empty);
    }

    [Theory]
    [InlineData("admin", "admin", "why", 30)]   // yourself
    [InlineData("admin", "", "why", 30)]        // nobody
    [InlineData("admin", "editor", " ", 30)]    // no reason
    [InlineData("admin", "editor", "why", 0)]   // too short
    [InlineData("admin", "editor", "why", 61)]  // longer than the hard cap
    public void RefusesABadStart(string actor, string target, string reason, int minutes) =>
        Should.Throw<DomainException>(() => ImpersonationSession.Start(actor, null, target, null, reason, minutes, false, Now));

    [Fact]
    public void RefusesAReasonThatIsTooLong() =>
        Should.Throw<DomainException>(() => ImpersonationSession.Start("a", null, "b", null, new string('x', 501), 5, false, Now));

    [Fact]
    public void EndingOpensTheNoticeOnce()
    {
        var session = Session();

        session.End("admin", SessionEndReasons.Returned, Now.AddMinutes(5));

        session.EndedAt.ShouldBe(Now.AddMinutes(5));
        session.EndReason.ShouldBe(SessionEndReasons.Returned);
        session.NoticeState.ShouldBe(NoticeStates.Unread);
        session.IsActiveAt(Now.AddMinutes(6)).ShouldBeFalse();
        Should.Throw<DomainException>(() => session.End(null, SessionEndReasons.Expired, Now.AddMinutes(40)));
    }

    [Fact]
    public void AnExpiredSessionEndsWhenItsTimeRanOut()
    {
        var session = Session(10);

        session.End(null, SessionEndReasons.Expired, Now.AddMinutes(12));

        session.EndedAt.ShouldBe(Now.AddMinutes(10));
    }

    [Fact]
    public void TheNoticeIsReadOnce()
    {
        var session = Session();
        session.MarkNoticeRead().ShouldBeFalse(); // still running: no notice yet

        session.End("admin", SessionEndReasons.Returned, Now);
        var version = session.Version;

        session.MarkNoticeRead().ShouldBeTrue();
        session.NoticeState.ShouldBe(NoticeStates.Read);
        session.Version.ShouldBe(version + 1);
        session.MarkNoticeRead().ShouldBeFalse();
    }

    [Fact]
    public void SettingsGiveTheUsualLengthAndRefuseMoreThanTheLongest()
    {
        var settings = ImpersonationSettings.Defaults();
        settings.MinutesFor(null).ShouldBe(30);
        settings.MinutesFor(60).ShouldBe(60);

        settings.Change(10, 20, "manager", Now);

        settings.MinutesFor(null).ShouldBe(10);
        settings.MinutesFor(20).ShouldBe(20);
        settings.MinutesFor(21).ShouldBeNull();
        settings.MinutesFor(0).ShouldBeNull();
        settings.Version.ShouldBe(1);
    }

    [Theory]
    [InlineData(30, 61)] // over the hard cap
    [InlineData(30, 20)] // usual longer than the longest
    [InlineData(0, 20)]
    public void SettingsRefuseBadLimits(int usual, int longest) =>
        Should.Throw<DomainException>(() => ImpersonationSettings.Defaults().Change(usual, longest, "manager", Now));
}
