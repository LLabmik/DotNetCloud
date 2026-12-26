using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DotNetCloud.Modules.AI.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddAiToolCalling : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ToolCallId",
                table: "ConversationMessages",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ToolCallsJson",
                table: "ConversationMessages",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ToolName",
                table: "ConversationMessages",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ToolCallId",
                table: "ConversationMessages");

            migrationBuilder.DropColumn(
                name: "ToolCallsJson",
                table: "ConversationMessages");

            migrationBuilder.DropColumn(
                name: "ToolName",
                table: "ConversationMessages");
        }
    }
}
