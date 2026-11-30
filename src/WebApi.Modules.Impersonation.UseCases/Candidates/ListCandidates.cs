using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Impersonation.UseCases.Rules;

namespace soft.square.net.WebApi.Modules.Impersonation.UseCases.Candidates;

/// <summary>A member the caller might act as: whether they may, why not, and the rights the member holds now.</summary>
public sealed record CandidateDto(string UserId, string? Name, bool Allowed, string? Refusal, IReadOnlyList<string> Permissions);

/// <summary>
/// The members who hold rights in this tenant now, for the picker, each with the answer of the rules for the caller.
/// <paramref name="Search"/> matches the name or the id, ignoring case.
/// </summary>
public sealed record ListCandidatesQuery(string? Search) : IQuery<Result<IReadOnlyList<CandidateDto>>>;

public sealed class ListCandidatesHandler(ImpersonationRules rules, IUserNames names, IOptions<ImpersonationOptions> options)
    : IQueryHandler<ListCandidatesQuery, Result<IReadOnlyList<CandidateDto>>>
{
    public async ValueTask<Result<IReadOnlyList<CandidateDto>>> Handle(ListCandidatesQuery query, CancellationToken ct)
    {
        var actor = await rules.ActorAsync(ct);
        if (!actor.IsSuccess) return actor.Map(_ => (IReadOnlyList<CandidateDto>)[]);

        var max = Math.Clamp(options.Value.MaxCandidates, 1, IUserNames.MaxIds);
        var checks = await rules.CheckEveryoneAsync(actor.Value, max, ct);
        var named = await NamesAsync(checks.Select(c => c.UserId).ToArray(), ct);

        var search = query.Search?.Trim();
        return checks
            .Select(c => new CandidateDto(c.UserId, named.GetValueOrDefault(c.UserId), c.Check.Allowed, c.Check.Refusal, c.Check.Permissions))
            .Where(c => string.IsNullOrEmpty(search)
                || c.UserId.Contains(search, StringComparison.OrdinalIgnoreCase)
                || (c.Name?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false))
            .OrderByDescending(c => c.Allowed)
            .ThenBy(c => c.Name ?? c.UserId, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private async Task<Dictionary<string, string>> NamesAsync(IReadOnlyCollection<string> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return [];
        try { return (await names.ResolveAsync(ids, ct)).ToDictionary(n => n.UserId, n => n.DisplayName, StringComparer.Ordinal); }
        catch (Exception e) when (e is UserNamesUnavailableException or UnauthorizedAccessException) { return []; }
    }
}
