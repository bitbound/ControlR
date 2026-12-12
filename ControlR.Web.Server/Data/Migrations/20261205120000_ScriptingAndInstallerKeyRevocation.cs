using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControlR.Web.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class ScriptingAndInstallerKeyRevocation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ScriptFolders",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    OwnerUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ParentId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "CURRENT_TIMESTAMP"),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScriptFolders", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ScriptFolders_AspNetUsers_OwnerUserId",
                        column: x => x.OwnerUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ScriptFolders_ScriptFolders_ParentId",
                        column: x => x.ParentId,
                        principalTable: "ScriptFolders",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_ScriptFolders_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ScriptDefinitions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    Content = table.Column<string>(type: "text", nullable: false),
                    Description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    FolderId = table.Column<Guid>(type: "uuid", nullable: true),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    OwnerUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    TimeoutSeconds = table.Column<int>(type: "integer", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "CURRENT_TIMESTAMP"),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScriptDefinitions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ScriptDefinitions_AspNetUsers_OwnerUserId",
                        column: x => x.OwnerUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ScriptDefinitions_ScriptFolders_FolderId",
                        column: x => x.FolderId,
                        principalTable: "ScriptFolders",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_ScriptDefinitions_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ScriptSchedules",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: false),
                    IsEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    LastRunAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    NextRunAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RepeatInterval = table.Column<int>(type: "integer", nullable: false),
                    RunOnDemand = table.Column<bool>(type: "boolean", nullable: false),
                    ScriptId = table.Column<Guid>(type: "uuid", nullable: false),
                    StartAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    TargetFilterMatchMode = table.Column<int>(type: "integer", nullable: false),
                    TimeZoneId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    WeekDays = table.Column<int>(type: "integer", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "CURRENT_TIMESTAMP"),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScriptSchedules", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ScriptSchedules_ScriptDefinitions_ScriptId",
                        column: x => x.ScriptId,
                        principalTable: "ScriptDefinitions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ScriptSchedules_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ScriptRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    ScheduleId = table.Column<Guid>(type: "uuid", nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "CURRENT_TIMESTAMP"),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    ScriptContent = table.Column<string>(type: "text", nullable: true),
                    ScriptId = table.Column<Guid>(type: "uuid", nullable: true),
                    TimeoutSeconds = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScriptRuns", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ScriptRuns_ScriptDefinitions_ScriptId",
                        column: x => x.ScriptId,
                        principalTable: "ScriptDefinitions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_ScriptRuns_ScriptSchedules_ScheduleId",
                        column: x => x.ScheduleId,
                        principalTable: "ScriptSchedules",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ScriptRuns_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ScriptScheduleTargets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: true),
                    DeviceGroupId = table.Column<Guid>(type: "uuid", nullable: true),
                    DeviceId = table.Column<Guid>(type: "uuid", nullable: true),
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    ScheduleId = table.Column<Guid>(type: "uuid", nullable: false),
                    TagId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "CURRENT_TIMESTAMP"),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScriptScheduleTargets", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ScriptScheduleTargets_Customers_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "Customers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ScriptScheduleTargets_DeviceGroups_DeviceGroupId",
                        column: x => x.DeviceGroupId,
                        principalTable: "DeviceGroups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ScriptScheduleTargets_Devices_DeviceId",
                        column: x => x.DeviceId,
                        principalTable: "Devices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ScriptScheduleTargets_ScriptSchedules_ScheduleId",
                        column: x => x.ScheduleId,
                        principalTable: "ScriptSchedules",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ScriptScheduleTargets_Tags_TagId",
                        column: x => x.TagId,
                        principalTable: "Tags",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ScriptScheduleTargets_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ScriptRunResults",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    Alias = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    CustomerName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Deadline = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    DeviceId = table.Column<Guid>(type: "uuid", nullable: true),
                    DeviceName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ExitCode = table.Column<int>(type: "integer", nullable: true),
                    FinishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    RunId = table.Column<Guid>(type: "uuid", nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    Stderr = table.Column<string>(type: "character varying(1048576)", maxLength: 1048576, nullable: true),
                    StderrTruncated = table.Column<bool>(type: "boolean", nullable: false),
                    Stdout = table.Column<string>(type: "character varying(1048576)", maxLength: 1048576, nullable: true),
                    StdoutTruncated = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "CURRENT_TIMESTAMP"),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScriptRunResults", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ScriptRunResults_Devices_DeviceId",
                        column: x => x.DeviceId,
                        principalTable: "Devices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_ScriptRunResults_ScriptRuns_RunId",
                        column: x => x.RunId,
                        principalTable: "ScriptRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ScriptRunResults_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ScriptDefinitions_FolderId",
                table: "ScriptDefinitions",
                column: "FolderId");

            migrationBuilder.CreateIndex(
                name: "IX_ScriptDefinitions_OwnerUserId",
                table: "ScriptDefinitions",
                column: "OwnerUserId");

            migrationBuilder.CreateIndex(
                name: "IX_ScriptDefinitions_TenantId_FolderId_Name_OwnerUserId",
                table: "ScriptDefinitions",
                columns: new[] { "TenantId", "FolderId", "Name", "OwnerUserId" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_ScriptFolders_OwnerUserId",
                table: "ScriptFolders",
                column: "OwnerUserId");

            migrationBuilder.CreateIndex(
                name: "IX_ScriptFolders_ParentId",
                table: "ScriptFolders",
                column: "ParentId");

            migrationBuilder.CreateIndex(
                name: "IX_ScriptFolders_TenantId_ParentId_Name_OwnerUserId",
                table: "ScriptFolders",
                columns: new[] { "TenantId", "ParentId", "Name", "OwnerUserId" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_ScriptRunResults_DeviceId",
                table: "ScriptRunResults",
                column: "DeviceId");

            migrationBuilder.CreateIndex(
                name: "IX_ScriptRunResults_RunId_DeviceId",
                table: "ScriptRunResults",
                columns: new[] { "RunId", "DeviceId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ScriptRunResults_Status_Deadline",
                table: "ScriptRunResults",
                columns: new[] { "Status", "Deadline" },
                filter: "\"Status\" IN (6, 7)");

            migrationBuilder.CreateIndex(
                name: "IX_ScriptRunResults_TenantId",
                table: "ScriptRunResults",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_ScriptRuns_ScheduleId_StartedAt",
                table: "ScriptRuns",
                columns: new[] { "ScheduleId", "StartedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ScriptRuns_ScriptId",
                table: "ScriptRuns",
                column: "ScriptId");

            migrationBuilder.CreateIndex(
                name: "IX_ScriptRuns_TenantId",
                table: "ScriptRuns",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_ScriptSchedules_IsEnabled_NextRunAt",
                table: "ScriptSchedules",
                columns: new[] { "IsEnabled", "NextRunAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ScriptSchedules_ScriptId",
                table: "ScriptSchedules",
                column: "ScriptId");

            migrationBuilder.CreateIndex(
                name: "IX_ScriptSchedules_TenantId_Name",
                table: "ScriptSchedules",
                columns: new[] { "TenantId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ScriptScheduleTargets_CustomerId",
                table: "ScriptScheduleTargets",
                column: "CustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_ScriptScheduleTargets_DeviceGroupId",
                table: "ScriptScheduleTargets",
                column: "DeviceGroupId");

            migrationBuilder.CreateIndex(
                name: "IX_ScriptScheduleTargets_DeviceId",
                table: "ScriptScheduleTargets",
                column: "DeviceId");

            migrationBuilder.CreateIndex(
                name: "IX_ScriptScheduleTargets_ScheduleId_Kind",
                table: "ScriptScheduleTargets",
                columns: new[] { "ScheduleId", "Kind" });

            migrationBuilder.CreateIndex(
                name: "IX_ScriptScheduleTargets_TagId",
                table: "ScriptScheduleTargets",
                column: "TagId");

            migrationBuilder.CreateIndex(
                name: "IX_ScriptScheduleTargets_TenantId",
                table: "ScriptScheduleTargets",
                column: "TenantId");

            migrationBuilder.AddColumn<Guid>(
                name: "AgentInstallerKeyId",
                table: "Devices",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "AutoDelete",
                table: "AgentInstallerKeys",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "RevokeAutoUninstalls",
                table: "AgentInstallerKeys",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "RevokeBlocksAuth",
                table: "AgentInstallerKeys",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "RevokedAt",
                table: "AgentInstallerKeys",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RevokedReason",
                table: "AgentInstallerKeys",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.DropColumn(
                name: "KeyType",
                table: "AgentInstallerKeys");

            migrationBuilder.CreateIndex(
                name: "IX_Devices_AgentInstallerKeyId",
                table: "Devices",
                column: "AgentInstallerKeyId");

            migrationBuilder.AddForeignKey(
                name: "FK_Devices_AgentInstallerKeys_AgentInstallerKeyId",
                table: "Devices",
                column: "AgentInstallerKeyId",
                principalTable: "AgentInstallerKeys",
                principalColumn: "Id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Devices_AgentInstallerKeys_AgentInstallerKeyId",
                table: "Devices");

            migrationBuilder.DropIndex(
                name: "IX_Devices_AgentInstallerKeyId",
                table: "Devices");

            migrationBuilder.DropColumn(
                name: "AgentInstallerKeyId",
                table: "Devices");

            migrationBuilder.AddColumn<int>(
                name: "KeyType",
                table: "AgentInstallerKeys",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.DropColumn(
                name: "AutoDelete",
                table: "AgentInstallerKeys");

            migrationBuilder.DropColumn(
                name: "RevokeAutoUninstalls",
                table: "AgentInstallerKeys");

            migrationBuilder.DropColumn(
                name: "RevokeBlocksAuth",
                table: "AgentInstallerKeys");

            migrationBuilder.DropColumn(
                name: "RevokedAt",
                table: "AgentInstallerKeys");

            migrationBuilder.DropColumn(
                name: "RevokedReason",
                table: "AgentInstallerKeys");

            migrationBuilder.DropTable(
                name: "ScriptRunResults");

            migrationBuilder.DropTable(
                name: "ScriptScheduleTargets");

            migrationBuilder.DropTable(
                name: "ScriptRuns");

            migrationBuilder.DropTable(
                name: "ScriptSchedules");

            migrationBuilder.DropTable(
                name: "ScriptDefinitions");

            migrationBuilder.DropTable(
                name: "ScriptFolders");
        }
    }
}