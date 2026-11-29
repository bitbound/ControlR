using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControlR.Web.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class ScriptScheduleTargetFilterMatchMode : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "RequireAllTargetKinds",
                table: "ScriptSchedules");

            migrationBuilder.AddColumn<int>(
                name: "TargetFilterMatchMode",
                table: "ScriptSchedules",
                type: "integer",
                nullable: false,
                defaultValue: 1);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TargetFilterMatchMode",
                table: "ScriptSchedules");

            migrationBuilder.AddColumn<bool>(
                name: "RequireAllTargetKinds",
                table: "ScriptSchedules",
                type: "boolean",
                nullable: false,
                defaultValue: true);
        }
    }
}
