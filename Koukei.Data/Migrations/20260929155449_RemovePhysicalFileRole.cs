using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Koukei.Data.Migrations
{
    /// <inheritdoc />
    public partial class RemovePhysicalFileRole : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_MediaFiles_Role",
                table: "MediaFiles");

            // Native SQLite DROP COLUMN preserves location/search triggers and views.
            // EF's table rebuild would drop those objects with the old table.
            migrationBuilder.Sql("ALTER TABLE MediaFiles DROP COLUMN Role;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new NotSupportedException("Restore a compatible archive to revert relation-owned file roles.");
        }
    }
}
