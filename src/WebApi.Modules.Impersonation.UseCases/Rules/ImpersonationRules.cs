namespace soft.square.net.WebApi.Modules.Impersonation.UseCases.Rules;

/// <summary>Who is asking to act: their id, and whether they act with the platform permission (any tenant).</summary>
public sealed record ActorStanding(string UserId, bool Platform);

/// <summary>Whether the actor may act as a member, and the permissions that member holds now.</summary>
public sealed record TargetCheck(bool Allowed, string? Refusal, IReadOnlyList<string> Permissions)
{
    public static TargetCheck Refuse(string why, IReadOnlyList<string>? permissions = null) => new(false, why, permissions ?? []);
}

/// <summary>
/// The module's half of the rules (the identity service checks the accounts: locked, member, platform role):
/// <list type="bullet">
/// <item>The caller holds <see cref="ImpersonationPermissions.Use"/> in this tenant, or
/// <see cref="PlatformPermissions.Impersonate"/>, and is not acting already (no chaining).</item>
/// <item>Never higher: a tenant actor must hold every permission the member holds now, in a scope that covers the
/// member's (a tenant-wide grant covers every scope). Shift grants count while they run, so this is checked again at
/// every renewal. A platform admin is not held to it: their only limit is that the member has no platform role.</item>
/// <item>Nobody acts as a member who may manage impersonation (<c>impersonation.*</c>) or grants
/// (<see cref="PlatformPermissions.GrantsManage"/>).</item>
/// </list>
/// </summary>
public sealed class ImpersonationRules(IAccessScopes access, IGrantStore grants, TimeProvider clock)
{
    /// <summary>The caller as an actor, or why they may not act.</summary>
    public async Task<Result<ActorStanding>> ActorAsync(CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } me) return Result<ActorStanding>.Unauthorized("Sign in first.");
        if (access.IsActing) return Result<ActorStanding>.Forbidden("Return to yourself first: nobody acts as another member while acting.");
        var platform = await access.HasPermissionAsync(PlatformPermissions.Impersonate, ct);
        if (!platform && !await access.HasPermissionAsync(ImpersonationPermissions.Use, ct))
            return Result<ActorStanding>.Forbidden($"You may not act as other members ({ImpersonationPermissions.Use}).");
        return new ActorStanding(me, platform);
    }

    /// <summary>Checks one member against the actor.</summary>
    public async Task<TargetCheck> CheckTargetAsync(ActorStanding actor, string targetUserId, CancellationToken ct)
    {
        var held = await ActiveGrantsAsync(targetUserId, ct);
        return await CheckAsync(actor, targetUserId, held, new Dictionary<(string, string), bool>(), ct);
    }

    /// <summary>
    /// Every member who holds a grant in the tenant now (but the actor), each with the answer for this actor. Members
    /// without any grant are not listed: they can still be asked for by id.
    /// </summary>
    public async Task<IReadOnlyList<(string UserId, TargetCheck Check)>> CheckEveryoneAsync(ActorStanding actor, int max, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var byUser = (await grants.ListAsync(null, null, ct))
            .Where(g => g.IsActiveAt(now) && !string.Equals(g.UserId, actor.UserId, StringComparison.Ordinal))
            .GroupBy(g => g.UserId, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Take(max);
        var covered = new Dictionary<(string, string), bool>();
        var answers = new List<(string, TargetCheck)>();
        foreach (var user in byUser)
            answers.Add((user.Key, await CheckAsync(actor, user.Key, user.ToList(), covered, ct)));
        return answers;
    }

    private async Task<TargetCheck> CheckAsync(ActorStanding actor, string targetUserId, IReadOnlyList<AccessGrant> held,
        Dictionary<(string Permission, string Scope), bool> covered, CancellationToken ct)
    {
        var permissions = held.Select(g => g.Permission).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (string.IsNullOrWhiteSpace(targetUserId)) return TargetCheck.Refuse("Choose the member to act as.");
        if (string.Equals(targetUserId, actor.UserId, StringComparison.Ordinal)) return TargetCheck.Refuse("You can not act as yourself.", permissions);

        if (permissions.FirstOrDefault(IsProtected) is { } guarded)
            return TargetCheck.Refuse($"Nobody may act as this member: they hold {guarded}.", permissions);

        if (!actor.Platform)
        {
            var missing = new List<string>();
            foreach (var grant in held.DistinctBy(g => (g.Permission, g.Scope)))
            {
                var key = (grant.Permission, grant.Scope);
                if (!covered.TryGetValue(key, out var ok))
                    covered[key] = ok = await access.HasPermissionAsync(grant.Permission, [grant.Scope], ct);
                if (!ok) missing.Add(grant.Scope == AccessScope.Tenant ? grant.Permission : $"{grant.Permission} ({grant.Scope})");
            }
            if (missing.Count > 0)
                return TargetCheck.Refuse("This member holds rights you do not hold: " + string.Join(", ", missing.Take(5))
                    + (missing.Count > 5 ? $" and {missing.Count - 5} more." : "."), permissions);
        }
        return new TargetCheck(true, null, permissions);
    }

    private static bool IsProtected(string permission) =>
        permission.StartsWith(ActingClaims.ModulePermissionPrefix, StringComparison.Ordinal)
        || permission == PlatformPermissions.GrantsManage;

    private async Task<IReadOnlyList<AccessGrant>> ActiveGrantsAsync(string userId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(userId)) return [];
        var now = clock.GetUtcNow();
        return (await grants.ListAsync(userId, null, ct)).Where(g => g.IsActiveAt(now)).ToList();
    }
}
