using System.Text;
using Ardalis.Specification;
using soft.square.net.WebApi.Contracts.Messaging;
using soft.square.net.WebApi.Modules.Impersonation.Core.SessionAggregate;
using soft.square.net.WebApi.Modules.Impersonation.UseCases;
using soft.square.net.WebApi.Modules.Impersonation.UseCases.Audit;

namespace soft.square.net.WebApi.Modules.Impersonation.UnitTests.UseCases;

/// <summary>Who may read the audit and end every session, the CSV's shape, and ending them all.</summary>
public class AuditHandlers
{
    private static readonly WriteFilter AllWrites = new(null, null, null, null, null, null, null);
    private readonly IAuditReader _reader = Substitute.For<IAuditReader>();
    private readonly IRepository<ImpersonationSession> _sessions = Substitute.For<IRepository<ImpersonationSession>>();
    private readonly IIntegrationEvents _events = Substitute.For<IIntegrationEvents>();
    private readonly IAccessScopes _access = Substitute.For<IAccessScopes>();
    private readonly TestClock _clock = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private void SignedInAs(string user, bool auditRead = false, bool manage = false, bool acting = false)
    {
        _access.UserId.Returns(user);
        _access.IsActing.Returns(acting);
        _access.HasPermissionAsync(ImpersonationPermissions.AuditRead, Arg.Any<CancellationToken>()).Returns(auditRead);
        _access.HasPermissionAsync(ImpersonationPermissions.Manage, Arg.Any<CancellationToken>()).Returns(manage);
    }

    [Theory]
    [InlineData(false, false, false, ResultStatus.Forbidden)]
    [InlineData(true, false, true, ResultStatus.Forbidden)]
    [InlineData(true, false, false, ResultStatus.Ok)]
    [InlineData(false, true, false, ResultStatus.Ok)]
    public async Task TheAuditIsReadWithAuditReadOrManageAndNeverWhileActing(bool auditRead, bool manage, bool acting, ResultStatus expected)
    {
        SignedInAs("admin", auditRead, manage, acting);
        _reader.WritesAsync(AllWrites, 1, 50, Arg.Any<CancellationToken>()).Returns(new Page<WriteRow>([], 0, 1, 50));

        var result = await new ListWritesHandler(_reader, _access).Handle(new ListWritesQuery(AllWrites), Ct);

        result.Status.ShouldBe(expected);
    }

    [Fact]
    public async Task APageIsAtMost200Rows()
    {
        SignedInAs("admin", auditRead: true);
        var filter = new SessionFilter(null, null, null, null, null, null);
        _reader.SessionsAsync(filter, _clock.Now, 1, 200, Arg.Any<CancellationToken>()).Returns(new Page<SessionRow>([], 0, 1, 200));

        var result = await new ListSessionsHandler(_reader, _access, _clock).Handle(new ListSessionsQuery(filter, 0, 10_000), Ct);

        result.Value.PageSize.ShouldBe(200);
    }

    [Fact]
    public async Task TheCsvHasAByteOrderMarkQuotedCellsAndNoFormulas()
    {
        SignedInAs("admin", auditRead: true);
        WriteRow row = new(Guid.NewGuid(), Guid.NewGuid(), new DateTimeOffset(2026, 11, 30, 9, 5, 0, TimeSpan.Zero), "admin", "أحمد", "editor",
            "Mona \"M\"", "POST", "/api/x", null, 201, "corr", "=HYPERLINK(\"evil\")");
        _reader.ExportAsync(AllWrites, ExportWritesQuery.MaxRows, Arg.Any<CancellationToken>()).Returns(([row], false));

        var result = await new ExportWritesHandler(_reader, _access, _clock).Handle(new ExportWritesQuery(AllWrites), Ct);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Content.Take(3).ShouldBe(Encoding.UTF8.GetPreamble());
        var lines = Encoding.UTF8.GetString(result.Value.Content.AsSpan(3)).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        lines.Length.ShouldBe(2);
        lines[1].ShouldStartWith("2026-11-30T09:05:00Z,");
        lines[1].ShouldContain("\"أحمد\"");
        lines[1].ShouldContain("\"Mona \"\"M\"\"\"");
        lines[1].ShouldEndWith(",\"'=HYPERLINK(\"\"evil\"\")\"");
        result.Value.FileName.ShouldEndWith(".csv");
    }

    [Theory]
    [InlineData("-1+2", "\"'-1+2\"")]
    [InlineData("@SUM(A1)", "\"'@SUM(A1)\"")]
    [InlineData("plain", "\"plain\"")]
    [InlineData(null, "")]
    public void CellsAreQuotedAndFormulaStartsDefused(string? value, string expected) =>
        ExportWritesHandler.Cell(value).ShouldBe(expected);

    [Fact]
    public async Task EndingAllNeedsManage()
    {
        SignedInAs("admin", auditRead: true);

        var result = await new EndAllSessionsHandler(_sessions, _events, _access, _clock).Handle(new EndAllSessionsCommand(null, null), Ct);

        result.Status.ShouldBe(ResultStatus.Forbidden);
        await _sessions.DidNotReceiveWithAnyArgs().UpdateRangeAsync(default!, Ct);
    }

    [Fact]
    public async Task EndingAllEndsTheOpenSessionsAndSendsTheirNotices()
    {
        SignedInAs("boss", manage: true);
        var running = ImpersonationSession.Start("admin", "Ahmed", "editor", "Mona", "Support", 30, false, _clock.Now.AddMinutes(-5));
        var expired = ImpersonationSession.Start("lead", "Lead", "writer", "Sara", "Support", 5, false, _clock.Now.AddMinutes(-10));
        _sessions.ListAsync(Arg.Any<ISpecification<ImpersonationSession>>(), Arg.Any<CancellationToken>()).Returns([running, expired]);

        var result = await new EndAllSessionsHandler(_sessions, _events, _access, _clock).Handle(new EndAllSessionsCommand(null, null), Ct);

        result.Value.ShouldBe(2);
        running.EndReason.ShouldBe(SessionEndReasons.Ended);
        running.EndedBy.ShouldBe("boss");
        expired.EndReason.ShouldBe(SessionEndReasons.Expired);
        _events.ReceivedCalls().Count().ShouldBe(2);
        await _sessions.Received(1).UpdateRangeAsync(Arg.Is<IEnumerable<ImpersonationSession>>(s => s.Count() == 2), Arg.Any<CancellationToken>());
    }
}
