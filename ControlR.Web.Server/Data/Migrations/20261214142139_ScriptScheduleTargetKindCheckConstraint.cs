using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControlR.Web.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class ScriptScheduleTargetKindCheckConstraint : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddCheckConstraint(
                name: "CK_ScriptScheduleTargets_Kind_Target",
                table: "ScriptScheduleTargets",
                sql: "(\"Kind\" = 0 AND \"DeviceId\" IS NOT NULL AND \"DeviceGroupId\" IS NULL AND \"TagId\" IS NULL AND \"CustomerId\" IS NULL) OR (\"Kind\" = 1 AND \"DeviceId\" IS NULL AND \"DeviceGroupId\" IS NOT NULL AND \"TagId\" IS NULL AND \"CustomerId\" IS NULL) OR (\"Kind\" = 2 AND \"DeviceId\" IS NULL AND \"DeviceGroupId\" IS NULL AND \"TagId\" IS NOT NULL AND \"CustomerId\" IS NULL) OR (\"Kind\" = 3 AND \"DeviceId\" IS NULL AND \"DeviceGroupId\" IS NULL AND \"TagId\" IS NULL AND \"CustomerId\" IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_ScriptScheduleTargets_Kind_Target",
                table: "ScriptScheduleTargets");
        }
    }
}
