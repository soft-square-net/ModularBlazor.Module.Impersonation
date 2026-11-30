using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace soft.square.net.WebApi.Modules.Impersonation.Infrastructure.Data.Migrations.MySql
{
    /// <inheritdoc />
    public partial class InitialSessions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "impersonation_audit",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    TenantId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    SessionId = table.Column<Guid>(type: "char(36)", nullable: false),
                    ActorId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false),
                    TargetUserId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false),
                    Method = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false),
                    Path = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: false),
                    Endpoint = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: true),
                    StatusCode = table.Column<int>(type: "int", nullable: false),
                    CorrelationId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false),
                    At = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_impersonation_audit", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "impersonation_integration_inbox",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    Type = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    Source = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    ProcessedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_impersonation_integration_inbox", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "impersonation_integration_outbox",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    Type = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    TenantId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    Envelope = table.Column<string>(type: "longtext", nullable: false),
                    OccurredAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    SentAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    Attempts = table.Column<int>(type: "int", nullable: false),
                    LastError = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_impersonation_integration_outbox", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "impersonation_sessions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    TenantId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    ActorId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false),
                    ActorName = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true),
                    TargetUserId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false),
                    TargetName = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true),
                    Reason = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: false),
                    ByPlatformAdmin = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    StartedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    EndedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    EndedBy = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: true),
                    EndReason = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: true),
                    NoticeState = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: true),
                    Version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_impersonation_sessions", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "impersonation_settings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    TenantId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    DefaultMinutes = table.Column<int>(type: "int", nullable: false),
                    MaxMinutes = table.Column<int>(type: "int", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    UpdatedBy = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: true),
                    Version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_impersonation_settings", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_impersonation_audit_ActorId_At",
                table: "impersonation_audit",
                columns: new[] { "ActorId", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_impersonation_audit_SessionId_At",
                table: "impersonation_audit",
                columns: new[] { "SessionId", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_impersonation_audit_TargetUserId_At",
                table: "impersonation_audit",
                columns: new[] { "TargetUserId", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_impersonation_audit_TenantId",
                table: "impersonation_audit",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_impersonation_integration_inbox_ProcessedAt",
                table: "impersonation_integration_inbox",
                column: "ProcessedAt");

            migrationBuilder.CreateIndex(
                name: "IX_impersonation_integration_outbox_SentAt_OccurredAt",
                table: "impersonation_integration_outbox",
                columns: new[] { "SentAt", "OccurredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_impersonation_sessions_ActorId_EndedAt",
                table: "impersonation_sessions",
                columns: new[] { "ActorId", "EndedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_impersonation_sessions_EndedAt_ExpiresAt",
                table: "impersonation_sessions",
                columns: new[] { "EndedAt", "ExpiresAt" });

            migrationBuilder.CreateIndex(
                name: "IX_impersonation_sessions_TargetUserId",
                table: "impersonation_sessions",
                column: "TargetUserId");

            migrationBuilder.CreateIndex(
                name: "IX_impersonation_sessions_TenantId",
                table: "impersonation_sessions",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_impersonation_settings_TenantId",
                table: "impersonation_settings",
                column: "TenantId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "impersonation_audit");

            migrationBuilder.DropTable(
                name: "impersonation_integration_inbox");

            migrationBuilder.DropTable(
                name: "impersonation_integration_outbox");

            migrationBuilder.DropTable(
                name: "impersonation_sessions");

            migrationBuilder.DropTable(
                name: "impersonation_settings");
        }
    }
}
