using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DotNetCloud.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddModuleShareLinks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ModuleShareLinks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TokenHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ModuleId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ResourceId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Scope = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    IssuedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "CURRENT_TIMESTAMP"),
                    ExpiresAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RevokedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RevokedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    Rotation = table.Column<int>(type: "integer", nullable: false, defaultValue: 0)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ModuleShareLinks", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_module_share_links_created_by_user_id",
                table: "ModuleShareLinks",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "ix_module_share_links_expires_at_utc",
                table: "ModuleShareLinks",
                column: "ExpiresAtUtc");

            migrationBuilder.CreateIndex(
                name: "ix_module_share_links_module_id",
                table: "ModuleShareLinks",
                column: "ModuleId");

            migrationBuilder.CreateIndex(
                name: "ix_module_share_links_module_resource",
                table: "ModuleShareLinks",
                columns: new[] { "ModuleId", "ResourceId" });

            migrationBuilder.CreateIndex(
                name: "uq_module_share_links_token_hash",
                table: "ModuleShareLinks",
                column: "TokenHash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ModuleShareLinks");
        }
    }
}
