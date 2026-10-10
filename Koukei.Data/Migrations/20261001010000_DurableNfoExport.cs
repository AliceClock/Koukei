using Microsoft.EntityFrameworkCore.Migrations;

namespace Koukei.Data.Migrations;

public partial class DurableNfoExport : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("MediaNfoExports", columns: table => new
        {
            Id = table.Column<Guid>(type: "TEXT", nullable: false),
            ItemId = table.Column<Guid>(type: "TEXT", nullable: false),
            RequestedAt = table.Column<long>(type: "INTEGER", nullable: false),
            LastAttemptAt = table.Column<long>(type: "INTEGER", nullable: true),
            Attempts = table.Column<int>(type: "INTEGER", nullable: false)
        }, constraints: table =>
        {
            table.PrimaryKey("PK_MediaNfoExports", x => x.Id);
            table.ForeignKey("FK_MediaNfoExports_MediaItems_ItemId", x => x.ItemId, "MediaItems", "Id", onDelete: ReferentialAction.Cascade);
            table.CheckConstraint("CK_MediaNfoExports_Times", "RequestedAt >= 0 AND (LastAttemptAt IS NULL OR LastAttemptAt >= 0)");
            table.CheckConstraint("CK_MediaNfoExports_Attempts", "Attempts >= 0");
        });
        migrationBuilder.CreateIndex("IX_MediaNfoExports_ItemId", "MediaNfoExports", "ItemId");
        migrationBuilder.CreateIndex("IX_MediaNfoExports_LastAttemptAt_RequestedAt_Id", "MediaNfoExports", new[] { "LastAttemptAt", "RequestedAt", "Id" });
    }
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("MediaNfoExports");
}
