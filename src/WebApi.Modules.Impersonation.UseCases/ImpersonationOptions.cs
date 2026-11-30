namespace soft.square.net.WebApi.Modules.Impersonation.UseCases;

/// <summary>Module settings (section <c>Impersonation</c>; defaults in the manifest, changed on the Host Modules page).</summary>
public sealed class ImpersonationOptions
{
    /// <summary>How often the clock ends the sessions whose time ran out (and sends their notices).</summary>
    public TimeSpan ClockInterval { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>The most members the picker lists at once (the identity service names at most 200 per call).</summary>
    public int MaxCandidates { get; set; } = 200;
}
