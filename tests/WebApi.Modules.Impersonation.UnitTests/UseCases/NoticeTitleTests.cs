using soft.square.net.WebApi.Modules.Impersonation.Core.SessionAggregate;
using soft.square.net.WebApi.Modules.Impersonation.UseCases;

namespace soft.square.net.WebApi.Modules.Impersonation.UnitTests.UseCases;

/// <summary>The notice in My work carries its title in English and Arabic; "My work" shows the reader's.</summary>
public sealed class NoticeTitleTests
{
    private static readonly DateTimeOffset At = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void TheNoticeHasItsTitleInEnglishAndArabicAndTheEnglishOneIsItsTitle()
    {
        var notice = ImpersonationEvents.Notice(
            ImpersonationSession.Start("admin", "Acme Admin", "editor", "Erin", "Support ticket", 30, false, At));

        notice.Title.ShouldBe("Acme Admin acted as you");
        notice.Titles.ShouldNotBeNull();
        notice.Titles["en"].ShouldBe("Acme Admin acted as you");
        notice.Titles["ar"].ShouldBe("عمل Acme Admin باسمك");
    }

    [Fact]
    public void APlatformAdministratorIsNamedAsOneAndAnActorWithoutANameByTheirId()
    {
        var titles = ImpersonationEvents.NoticeTitles(
            ImpersonationSession.Start("root", null, "editor", "Erin", "Support ticket", 30, true, At));

        titles["en"].ShouldBe("root (a platform administrator) acted as you");
        titles["ar"].ShouldBe("عمل root (مسؤول المنصة) باسمك");
    }
}
