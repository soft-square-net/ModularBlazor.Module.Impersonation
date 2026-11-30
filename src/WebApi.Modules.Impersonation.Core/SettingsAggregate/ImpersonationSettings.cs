using soft.square.net.WebApi.Modules.Impersonation.Core.SessionAggregate;

namespace soft.square.net.WebApi.Modules.Impersonation.Core.SettingsAggregate;

/// <summary>
/// The tenant's limits (one row, id 1; none means the defaults): how long a session lasts unless the actor asks for
/// less, and the longest one may ask for, within <see cref="ImpersonationSession.HardMaxMinutes"/>.
/// </summary>
public sealed class ImpersonationSettings : AggregateRoot<int>, ITenantOwned
{
    public const int TheId = 1;
    public const int DefaultDefaultMinutes = 30;

    private ImpersonationSettings() { } // EF Core

    public string TenantId { get; set; } = "";
    public int DefaultMinutes { get; private set; } = DefaultDefaultMinutes;
    public int MaxMinutes { get; private set; } = ImpersonationSession.HardMaxMinutes;
    public DateTimeOffset? UpdatedAt { get; private set; }
    public string? UpdatedBy { get; private set; }
    public int Version { get; private set; }

    /// <summary>The limits of a tenant that has saved none (not stored until changed).</summary>
    public static ImpersonationSettings Defaults() => new() { Id = TheId };

    public void Change(int defaultMinutes, int maxMinutes, string by, DateTimeOffset now)
    {
        if (maxMinutes is < 1 or > ImpersonationSession.HardMaxMinutes)
            throw new DomainException($"The longest session is 1 to {ImpersonationSession.HardMaxMinutes} minutes.");
        if (defaultMinutes < 1 || defaultMinutes > maxMinutes)
            throw new DomainException("The usual length is at least 1 minute and at most the longest session.");
        DefaultMinutes = defaultMinutes;
        MaxMinutes = maxMinutes;
        UpdatedAt = now;
        UpdatedBy = by;
        Version++;
    }

    /// <summary>
    /// The length of a new session in minutes: what was asked for, else the usual length. Null when more than the
    /// longest was asked for (or less than a minute).
    /// </summary>
    public int? MinutesFor(int? asked) => asked switch
    {
        null => Math.Min(DefaultMinutes, MaxMinutes),
        < 1 => null,
        var minutes when minutes > MaxMinutes => null,
        var minutes => minutes,
    };
}
