using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Koukei.Data.Migrations;

[DbContext(typeof(KoukeiDbContext))]
[Migration("20261004010000_ImportCommitReceipts")]
public sealed partial class ImportCommitReceipts : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.CreateTable(
        "ImportCommitReceipts", columns: table => new {
            OperationId = table.Column<string>(type: "TEXT", nullable: false),
            ItemId = table.Column<Guid>(type: "TEXT", nullable: false),
            ItemRevision = table.Column<long>(type: "INTEGER", nullable: false),
            Created = table.Column<bool>(type: "INTEGER", nullable: false),
            Undone = table.Column<bool>(type: "INTEGER", nullable: false),
            RequestsJson = table.Column<string>(type: "TEXT", nullable: false)
        }, constraints: table => table.PrimaryKey("PK_ImportCommitReceipts", x => x.OperationId));
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("ImportCommitReceipts");
}
