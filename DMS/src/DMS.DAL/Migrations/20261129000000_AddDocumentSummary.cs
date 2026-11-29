using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DMS.DAL.Migrations;

[DbContext(typeof(DmsDbContext))]
[Migration("20261129000000_AddDocumentSummary")]
public class AddDocumentSummary : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<string>(name: "summary", table: "documents", type: "text", nullable: true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name: "summary", table: "documents");
}
