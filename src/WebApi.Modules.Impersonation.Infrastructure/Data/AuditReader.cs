using Microsoft.EntityFrameworkCore;
using soft.square.net.WebApi.Modules.Impersonation.Core.AuditAggregate;
using soft.square.net.WebApi.Modules.Impersonation.UseCases.Audit;

namespace soft.square.net.WebApi.Modules.Impersonation.Infrastructure.Data;

/// <summary>
/// <see cref="IAuditReader"/> over the module's DbContext (the tenant filter applies): filters, counts and the join to
/// the sessions run in the database. Text filters compare lower case, the same on every engine.
/// </summary>
public sealed class AuditReader(ImpersonationDbContext db) : IAuditReader
{
    public async Task<Page<SessionRow>> SessionsAsync(SessionFilter filter, DateTimeOffset now, int page, int pageSize, CancellationToken ct)
    {
        var sessions = db.Sessions.AsNoTracking();
        if (Text(filter.ActorId) is { } actor) sessions = sessions.Where(s => s.ActorId == actor);
        if (Text(filter.TargetUserId) is { } target) sessions = sessions.Where(s => s.TargetUserId == target);
        if (Text(filter.Search)?.ToLowerInvariant() is { } term)
            sessions = sessions.Where(s => s.ActorId.ToLower().Contains(term) || s.TargetUserId.ToLower().Contains(term)
                || (s.ActorName != null && s.ActorName.ToLower().Contains(term)) || (s.TargetName != null && s.TargetName.ToLower().Contains(term)));
        if (filter.Running is true) sessions = sessions.Where(s => s.EndedAt == null && s.ExpiresAt > now);
        if (filter.Running is false) sessions = sessions.Where(s => s.EndedAt != null || s.ExpiresAt <= now);
        if (filter.From is { } from) sessions = sessions.Where(s => s.StartedAt >= from);
        if (filter.To is { } to) sessions = sessions.Where(s => s.StartedAt < to);

        var total = await sessions.CountAsync(ct);
        var rows = await sessions.OrderByDescending(s => s.StartedAt).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(s => new SessionRow(s.Id, s.ActorId, s.ActorName, s.TargetUserId, s.TargetName, s.Reason, s.ByPlatformAdmin,
                s.StartedAt, s.ExpiresAt, s.EndedAt, s.EndedBy, s.EndReason,
                db.Audit.Count(e => e.SessionId == s.Id),
                s.EndedAt == null && s.ExpiresAt > now))
            .ToListAsync(ct);
        return new Page<SessionRow>(rows, total, page, pageSize);
    }

    public async Task<Page<WriteRow>> WritesAsync(WriteFilter filter, int page, int pageSize, CancellationToken ct)
    {
        var writes = Filtered(filter);
        var total = await writes.CountAsync(ct);
        var rows = await Rows(writes.OrderByDescending(e => e.At).Skip((page - 1) * pageSize).Take(pageSize)).ToListAsync(ct);
        return new Page<WriteRow>(rows, total, page, pageSize);
    }

    public async Task<(IReadOnlyList<WriteRow> Rows, bool Truncated)> ExportAsync(WriteFilter filter, int max, CancellationToken ct)
    {
        var rows = await Rows(Filtered(filter).OrderBy(e => e.At).Take(max + 1)).ToListAsync(ct);
        return rows.Count > max ? (rows.Take(max).ToList(), true) : (rows, false);
    }

    private IQueryable<ActingAuditEntry> Filtered(WriteFilter filter)
    {
        var writes = db.Audit.AsNoTracking();
        if (filter.SessionId is { } session) writes = writes.Where(e => e.SessionId == session);
        if (Text(filter.ActorId) is { } actor) writes = writes.Where(e => e.ActorId == actor);
        if (Text(filter.TargetUserId) is { } target) writes = writes.Where(e => e.TargetUserId == target);
        if (Text(filter.Method)?.ToUpperInvariant() is { } method) writes = writes.Where(e => e.Method == method);
        if (Text(filter.Path)?.ToLowerInvariant() is { } path) writes = writes.Where(e => e.Path.ToLower().Contains(path));
        if (filter.From is { } from) writes = writes.Where(e => e.At >= from);
        if (filter.To is { } to) writes = writes.Where(e => e.At < to);
        return writes;
    }

    // The session's names and reason, by a left join (a write whose session row is gone still shows).
    private IQueryable<WriteRow> Rows(IQueryable<ActingAuditEntry> writes) =>
        from e in writes
        join s in db.Sessions.AsNoTracking() on e.SessionId equals s.Id into sessions
        from s in sessions.DefaultIfEmpty()
        select new WriteRow(e.Id, e.SessionId, e.At, e.ActorId, s == null ? null : s.ActorName, e.TargetUserId, s == null ? null : s.TargetName,
            e.Method, e.Path, e.Endpoint, e.StatusCode, e.CorrelationId, s == null ? null : s.Reason);

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
