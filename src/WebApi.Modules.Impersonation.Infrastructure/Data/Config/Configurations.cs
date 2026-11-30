using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using soft.square.net.WebApi.Modules.Impersonation.Core.AuditAggregate;
using soft.square.net.WebApi.Modules.Impersonation.Core.SessionAggregate;
using soft.square.net.WebApi.Modules.Impersonation.Core.SettingsAggregate;

namespace soft.square.net.WebApi.Modules.Impersonation.Infrastructure.Data.Config;

public sealed class SessionConfiguration : IEntityTypeConfiguration<ImpersonationSession>
{
    public void Configure(EntityTypeBuilder<ImpersonationSession> session)
    {
        session.ToTable("sessions");
        session.Property(s => s.Id).ValueGeneratedNever();
        session.Property(s => s.ActorId).HasMaxLength(DataSchemaConstants.UserIdLength);
        session.Property(s => s.ActorName).HasMaxLength(ImpersonationSession.NameMaxLength);
        session.Property(s => s.TargetUserId).HasMaxLength(DataSchemaConstants.UserIdLength);
        session.Property(s => s.TargetName).HasMaxLength(ImpersonationSession.NameMaxLength);
        session.Property(s => s.Reason).HasMaxLength(ImpersonationSession.ReasonMaxLength);
        session.Property(s => s.EndedBy).HasMaxLength(DataSchemaConstants.UserIdLength);
        session.Property(s => s.EndReason).HasMaxLength(32);
        session.Property(s => s.NoticeState).HasMaxLength(32);
        session.Property(s => s.Version).IsConcurrencyToken();
        // The actor's open sessions, the clock's expired ones, and the target's notices.
        session.HasIndex(s => new { s.ActorId, s.EndedAt });
        session.HasIndex(s => new { s.EndedAt, s.ExpiresAt });
        session.HasIndex(s => s.TargetUserId);
    }
}

public sealed class AuditConfiguration : IEntityTypeConfiguration<ActingAuditEntry>
{
    public void Configure(EntityTypeBuilder<ActingAuditEntry> entry)
    {
        entry.ToTable("audit");
        entry.Property(e => e.Id).ValueGeneratedNever();
        entry.Property(e => e.ActorId).HasMaxLength(DataSchemaConstants.UserIdLength);
        entry.Property(e => e.TargetUserId).HasMaxLength(DataSchemaConstants.UserIdLength);
        entry.Property(e => e.Method).HasMaxLength(ActingAuditEntry.MethodMaxLength);
        entry.Property(e => e.Path).HasMaxLength(ActingAuditEntry.PathMaxLength);
        entry.Property(e => e.Endpoint).HasMaxLength(ActingAuditEntry.EndpointMaxLength);
        entry.Property(e => e.CorrelationId).HasMaxLength(ActingAuditEntry.CorrelationIdMaxLength);
        entry.HasIndex(e => new { e.SessionId, e.At });
        entry.HasIndex(e => new { e.ActorId, e.At });
        entry.HasIndex(e => new { e.TargetUserId, e.At });
    }
}

public sealed class SettingsConfiguration : IEntityTypeConfiguration<ImpersonationSettings>
{
    public void Configure(EntityTypeBuilder<ImpersonationSettings> settings)
    {
        settings.ToTable("settings");
        settings.Property(s => s.Id).ValueGeneratedNever();
        settings.Property(s => s.UpdatedBy).HasMaxLength(DataSchemaConstants.UserIdLength);
        settings.Property(s => s.Version).IsConcurrencyToken();
    }
}

/// <summary>Column sizes shared by the mappings.</summary>
public static class DataSchemaConstants
{
    /// <summary>A user id (the token's <c>sub</c>).</summary>
    public const int UserIdLength = 128;
}
