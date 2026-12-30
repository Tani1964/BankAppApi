using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BankApp.Api.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261230080415_LedgerRules : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(Infrastructure.LedgerRules.Create);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(Infrastructure.LedgerRules.Drop);
    }
}
