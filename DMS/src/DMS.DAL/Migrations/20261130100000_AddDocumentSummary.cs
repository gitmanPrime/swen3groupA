using Microsoft.EntityFrameworkCore.Migrations;

namespace DMS.DAL.Migrations;

public partial class AddDocumentSummary : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(name: "summary", table: "documents", type: "text", nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "summary", table: "documents");
    }
}
