namespace soft.square.net.WebApi.Modules.Impersonation.UseCases;

/// <summary>
/// The module's permissions, granted per tenant. A platform admin needs none of them: the platform permission
/// <see cref="PlatformPermissions.Impersonate"/> lets them act as a member of any tenant. While acting, all of them are
/// blocked by the host (their prefix is <see cref="ActingClaims.ModulePermissionPrefix"/>), so acting never starts,
/// renews or manages another session.
/// </summary>
public static class ImpersonationPermissions
{
    /// <summary>Act as a member who holds no more rights than you (the "never higher" rule).</summary>
    public const string Use = "impersonation.use";

    /// <summary>Read the sessions and the writes made while acting (the audit pages, P4).</summary>
    public const string AuditRead = "impersonation.audit.read";

    /// <summary>End anyone's session and set the tenant's limits.</summary>
    public const string Manage = "impersonation.manage";

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        new(Use, "Act as another member who holds no more rights than you, for a limited time.") { BlockedWhileActing = true },
        new(AuditRead, "Read the impersonation sessions and the writes made in them.") { BlockedWhileActing = true },
        new(Manage, "End anyone's impersonation session and set the tenant's limits.") { BlockedWhileActing = true },
    ];
}
