using System.Globalization;
using System.Text;
using soft.square.net.WebApi.Contracts.Messaging;
using soft.square.net.WebApi.Modules.Impersonation.Core.SessionAggregate;
using soft.square.net.WebApi.Modules.Impersonation.Core.SessionAggregate.Specifications;

namespace soft.square.net.WebApi.Modules.Impersonation.UseCases.Audit;

/// <summary>Which sessions: by person (id or name, actor or target), by state and by when they started.</summary>
public sealed record SessionFilter(string? Search, string? ActorId, string? TargetUserId, bool? Running, DateTimeOffset? From, DateTimeOffset? To);

/// <summary>Which writes: of one session, by person, by route text, by method and by when.</summary>
public sealed record WriteFilter(Guid? SessionId, string? ActorId, string? TargetUserId, string? Path, string? Method, DateTimeOffset? From, DateTimeOffset? To);

/// <summary>A session as the audit pages show it, with its number of writes.</summary>
public sealed record SessionRow(
    Guid Id,
    string ActorId,
    string? ActorName,
    string TargetUserId,
    string? TargetName,
    string Reason,
    bool ByPlatformAdmin,
    DateTimeOffset StartedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? EndedAt,
    string? EndedBy,
    string? EndReason,
    int Writes,
    bool Running);

/// <summary>One write made while acting, with its session's names and reason.</summary>
public sealed record WriteRow(
    Guid Id,
    Guid SessionId,
    DateTimeOffset At,
    string ActorId,
    string? ActorName,
    string TargetUserId,
    string? TargetName,
    string Method,
    string Path,
    string? Endpoint,
    int StatusCode,
    string CorrelationId,
    string? Reason);

/// <summary>One page of a list, with the total.</summary>
public sealed record Page<T>(IReadOnlyList<T> Items, int Total, int PageNumber, int PageSize);

/// <summary>
/// The audit's read side, as queries the database answers (counts and joins), so lists do not load every row.
/// Implemented in Infrastructure over the module's DbContext.
/// </summary>
public interface IAuditReader
{
    Task<Page<SessionRow>> SessionsAsync(SessionFilter filter, DateTimeOffset now, int page, int pageSize, CancellationToken ct);

    Task<Page<WriteRow>> WritesAsync(WriteFilter filter, int page, int pageSize, CancellationToken ct);

    /// <summary>The writes for an export, oldest first, at most <paramref name="max"/>; the flag is true when more matched.</summary>
    Task<(IReadOnlyList<WriteRow> Rows, bool Truncated)> ExportAsync(WriteFilter filter, int max, CancellationToken ct);
}

/// <summary>Reading the audit: <see cref="ImpersonationPermissions.AuditRead"/> or <see cref="ImpersonationPermissions.Manage"/>.</summary>
internal static class AuditAccess
{
    public static async Task<Result<T>?> RefuseAsync<T>(IAccessScopes access, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 }) return Result<T>.Unauthorized("Sign in first.");
        if (access.IsActing) return Result<T>.Forbidden("The audit is read with your own sign-in.");
        return await access.HasPermissionAsync(ImpersonationPermissions.AuditRead, ct) || await access.HasPermissionAsync(ImpersonationPermissions.Manage, ct)
            ? null
            : Result<T>.Forbidden($"Reading the audit needs {ImpersonationPermissions.AuditRead}.");
    }

    public static int Size(int pageSize) => Math.Clamp(pageSize, 1, 200);
}

/// <summary>The sessions of the tenant, newest first.</summary>
public sealed record ListSessionsQuery(SessionFilter Filter, int Page = 1, int PageSize = 50) : IQuery<Result<Page<SessionRow>>>;

public sealed class ListSessionsHandler(IAuditReader reader, IAccessScopes access, TimeProvider clock)
    : IQueryHandler<ListSessionsQuery, Result<Page<SessionRow>>>
{
    public async ValueTask<Result<Page<SessionRow>>> Handle(ListSessionsQuery query, CancellationToken ct)
    {
        if (await AuditAccess.RefuseAsync<Page<SessionRow>>(access, ct) is { } refused) return refused;
        return await reader.SessionsAsync(query.Filter, clock.GetUtcNow(), Math.Max(1, query.Page), AuditAccess.Size(query.PageSize), ct);
    }
}

/// <summary>The writes made while acting, newest first.</summary>
public sealed record ListWritesQuery(WriteFilter Filter, int Page = 1, int PageSize = 50) : IQuery<Result<Page<WriteRow>>>;

public sealed class ListWritesHandler(IAuditReader reader, IAccessScopes access) : IQueryHandler<ListWritesQuery, Result<Page<WriteRow>>>
{
    public async ValueTask<Result<Page<WriteRow>>> Handle(ListWritesQuery query, CancellationToken ct)
    {
        if (await AuditAccess.RefuseAsync<Page<WriteRow>>(access, ct) is { } refused) return refused;
        return await reader.WritesAsync(query.Filter, Math.Max(1, query.Page), AuditAccess.Size(query.PageSize), ct);
    }
}

/// <summary>A CSV file of the writes (UTF-8 with a byte-order mark, so spreadsheets read Arabic names).</summary>
public sealed record AuditCsv(string FileName, byte[] Content, int Rows, bool Truncated);

/// <summary>The writes as CSV, oldest first, at most <see cref="MaxRows"/>.</summary>
public sealed record ExportWritesQuery(WriteFilter Filter) : IQuery<Result<AuditCsv>>
{
    public const int MaxRows = 50_000;
}

public sealed class ExportWritesHandler(IAuditReader reader, IAccessScopes access, TimeProvider clock) : IQueryHandler<ExportWritesQuery, Result<AuditCsv>>
{
    public async ValueTask<Result<AuditCsv>> Handle(ExportWritesQuery query, CancellationToken ct)
    {
        if (await AuditAccess.RefuseAsync<AuditCsv>(access, ct) is { } refused) return refused;
        var (rows, truncated) = await reader.ExportAsync(query.Filter, ExportWritesQuery.MaxRows, ct);

        var csv = new StringBuilder();
        csv.AppendLine("at,session,actor_id,actor_name,target_id,target_name,method,path,endpoint,status,correlation_id,reason");
        foreach (var r in rows)
            csv.AppendLine(string.Join(',', [
                r.At.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture), r.SessionId.ToString(), Cell(r.ActorId), Cell(r.ActorName),
                Cell(r.TargetUserId), Cell(r.TargetName), Cell(r.Method), Cell(r.Path), Cell(r.Endpoint),
                r.StatusCode.ToString(CultureInfo.InvariantCulture), Cell(r.CorrelationId), Cell(r.Reason)]));

        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv.ToString())).ToArray();
        var name = $"impersonation-audit-{clock.GetUtcNow().UtcDateTime:yyyyMMdd-HHmm}.csv";
        return new AuditCsv(name, bytes, rows.Count, truncated);
    }

    /// <summary>
    /// A quoted CSV cell. A text that a spreadsheet would run as a formula (= + - @ and tab/CR at the start) gets a
    /// leading apostrophe: paths and reasons come from users.
    /// </summary>
    public static string Cell(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        if (value[0] is '=' or '+' or '-' or '@' or '\t' or '\r') value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }
}

/// <summary>
/// Ends every running session of the tenant, or only an actor's or a member's (an incident, an admin leaving):
/// <see cref="ImpersonationPermissions.Manage"/>. Their notices go out; returns how many ended.
/// </summary>
public sealed record EndAllSessionsCommand(string? ActorId, string? TargetUserId) : ICommand<Result<int>>;

public sealed class EndAllSessionsHandler(IRepository<ImpersonationSession> sessions, IIntegrationEvents events, IAccessScopes access, TimeProvider clock)
    : ICommandHandler<EndAllSessionsCommand, Result<int>>
{
    public async ValueTask<Result<int>> Handle(EndAllSessionsCommand command, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } me) return Result<int>.Unauthorized("Sign in first.");
        if (access.IsActing) return Result<int>.Forbidden("End sessions with your own sign-in, not while acting.");
        if (!await access.HasPermissionAsync(ImpersonationPermissions.Manage, ct))
            return Result<int>.Forbidden($"Ending others' sessions needs {ImpersonationPermissions.Manage}.");

        var now = clock.GetUtcNow();
        var open = await sessions.ListAsync(new RunningSessionsSpec(command.ActorId, command.TargetUserId), ct);
        foreach (var session in open)
        {
            session.End(me, session.IsActiveAt(now) ? SessionEndReasons.Ended : SessionEndReasons.Expired, now);
            events.PublishNotice(session);
        }
        if (open.Count > 0) await sessions.UpdateRangeAsync(open, ct);
        return open.Count;
    }
}
