using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TickerQ.Sample.ApplicationDbContext.Migrations;

public partial class AddOccurrenceRerunRequest : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
        => migrationBuilder.AddColumn<byte[]>(
            name: "RequestOverride", schema: "ticker", table: "CronTickerOccurrences",
            type: "BLOB", nullable: true);

    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.DropColumn(
            name: "RequestOverride", schema: "ticker", table: "CronTickerOccurrences");
}
