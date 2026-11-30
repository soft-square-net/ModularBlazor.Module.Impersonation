using soft.square.net.WebApi.Modules.Impersonation.Core.SessionAggregate;
using soft.square.net.WebApi.Modules.Impersonation.Core.SettingsAggregate;

namespace soft.square.net.WebApi.Modules.Impersonation.UseCases.Settings;

/// <summary>The tenant's limits, with the platform's own cap.</summary>
public sealed record SettingsDto(int DefaultMinutes, int MaxMinutes, int HardMaxMinutes, DateTimeOffset? UpdatedAt, string? UpdatedBy, int Version)
{
    public static SettingsDto From(ImpersonationSettings s) =>
        new(s.DefaultMinutes, s.MaxMinutes, ImpersonationSession.HardMaxMinutes, s.UpdatedAt, s.UpdatedBy, s.Version);
}

/// <summary>The tenant's limits (the defaults when none were saved).</summary>
public sealed record GetSettingsQuery : IQuery<Result<SettingsDto>>;

public sealed class GetSettingsHandler(IReadRepository<ImpersonationSettings> settings) : IQueryHandler<GetSettingsQuery, Result<SettingsDto>>
{
    public async ValueTask<Result<SettingsDto>> Handle(GetSettingsQuery query, CancellationToken ct) =>
        SettingsDto.From(await settings.GetByIdAsync(ImpersonationSettings.TheId, ct) ?? ImpersonationSettings.Defaults());
}

/// <summary>Changes the tenant's limits; 409 when they changed since <paramref name="Version"/>.</summary>
public sealed record UpdateSettingsCommand(int DefaultMinutes, int MaxMinutes, int Version) : ICommand<Result<SettingsDto>>;

public sealed class UpdateSettingsHandler(IRepository<ImpersonationSettings> settings, IAccessScopes access, TimeProvider clock)
    : ICommandHandler<UpdateSettingsCommand, Result<SettingsDto>>
{
    public async ValueTask<Result<SettingsDto>> Handle(UpdateSettingsCommand command, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } me) return Result<SettingsDto>.Unauthorized("Sign in first.");
        var saved = await settings.GetByIdAsync(ImpersonationSettings.TheId, ct);
        var current = saved ?? ImpersonationSettings.Defaults();
        if (current.Version != command.Version) return Result<SettingsDto>.Conflict("The limits changed meanwhile. Reload and try again.");

        current.Change(command.DefaultMinutes, command.MaxMinutes, me, clock.GetUtcNow());
        if (saved is null) await settings.AddAsync(current, ct);
        else await settings.UpdateAsync(current, ct);
        return SettingsDto.From(current);
    }
}
