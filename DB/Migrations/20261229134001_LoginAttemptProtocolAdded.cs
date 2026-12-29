using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DB.Migrations;

/// <inheritdoc />
public partial class _20261229134001_LoginAttemptProtocolAdded : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Protocol",
            table: "LoginAttempts",
            type: "text",
            nullable: false,
            defaultValue: "Ssh");

        migrationBuilder.CreateIndex(
            name: "IX_LoginAttempts_Protocol_Timestamp",
            table: "LoginAttempts",
            columns: new[] { "Protocol", "Timestamp" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_LoginAttempts_Protocol_Timestamp",
            table: "LoginAttempts");

        migrationBuilder.DropColumn(
            name: "Protocol",
            table: "LoginAttempts");
    }
}
