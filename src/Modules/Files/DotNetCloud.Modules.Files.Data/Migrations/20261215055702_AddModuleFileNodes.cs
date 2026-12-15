using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DotNetCloud.Modules.Files.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddModuleFileNodes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ExternalId",
                schema: "core",
                table: "FileNodes",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ModuleId",
                schema: "core",
                table: "FileNodes",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_file_nodes_module_id",
                schema: "core",
                table: "FileNodes",
                column: "ModuleId");

            migrationBuilder.CreateIndex(
                name: "uq_file_nodes_owner_module_external_active",
                schema: "core",
                table: "FileNodes",
                columns: new[] { "OwnerId", "ModuleId", "ExternalId" },
                unique: true,
                filter: "\"IsDeleted\" = false AND \"ModuleId\" IS NOT NULL AND \"ExternalId\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_file_nodes_module_id",
                schema: "core",
                table: "FileNodes");

            migrationBuilder.DropIndex(
                name: "uq_file_nodes_owner_module_external_active",
                schema: "core",
                table: "FileNodes");

            migrationBuilder.DropColumn(
                name: "ExternalId",
                schema: "core",
                table: "FileNodes");

            migrationBuilder.DropColumn(
                name: "ModuleId",
                schema: "core",
                table: "FileNodes");
        }
    }
}
