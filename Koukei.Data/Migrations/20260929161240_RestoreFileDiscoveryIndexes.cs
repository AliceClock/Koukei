using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Koukei.Data.Migrations
{
    /// <inheritdoc />
    public partial class RestoreFileDiscoveryIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // EF finishes the preceding SQLite table rebuild before this migration.
            migrationBuilder.Sql(SqliteStorageLocations.CreateSql);
            migrationBuilder.Sql(SqliteStorageLocations.SearchSql);

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new NotSupportedException("Restore a compatible archive to revert separated discovery state.");

        }
    }
}
