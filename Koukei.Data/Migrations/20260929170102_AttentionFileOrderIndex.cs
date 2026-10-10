using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Koukei.Data.Migrations
{
    /// <inheritdoc />
    public partial class AttentionFileOrderIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE INDEX "IX_MediaFiles_AttentionOrder" ON "MediaFiles"
                (COALESCE("LastProbeAt", "DateDiscovered") DESC, koukei_search_key("FileName"), "Id")
                WHERE "Availability" <> 3 AND "ProbeStatus" <> 1;
                """);

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX \"IX_MediaFiles_AttentionOrder\";");

        }
    }
}
