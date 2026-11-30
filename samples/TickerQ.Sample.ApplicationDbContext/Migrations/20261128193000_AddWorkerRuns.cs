using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TickerQ.Sample.ApplicationDbContext.Migrations;

public partial class AddWorkerRuns : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
        => migrationBuilder.CreateTable(
            name: "TickerQWorkerRuns", schema: "ticker",
            columns: table => new
            {
                ApplicationNamespaceKey = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                Key = table.Column<string>(type: "TEXT", maxLength: 96, nullable: false),
                StateJson = table.Column<string>(type: "TEXT", nullable: false),
                Version = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_TickerQWorkerRuns", x => new { x.ApplicationNamespaceKey, x.Key }));

    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.DropTable(name: "TickerQWorkerRuns", schema: "ticker");
}
