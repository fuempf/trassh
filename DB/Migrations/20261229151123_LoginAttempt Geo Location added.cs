using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DB.Migrations;

/// <inheritdoc />
public partial class _20261229151123_LoginAttemptGeoLocationadded : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "City",
            table: "LoginAttempts",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Country",
            table: "LoginAttempts",
            type: "text",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "City",
            table: "LoginAttempts");

        migrationBuilder.DropColumn(
            name: "Country",
            table: "LoginAttempts");
    }
}
