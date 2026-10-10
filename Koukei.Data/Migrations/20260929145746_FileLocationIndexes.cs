using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Koukei.Data.Migrations
{
    /// <inheritdoc />
    public partial class FileLocationIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Separate from the table migration: SQLite defers EF table rebuilds
            // until the end of a migration, after any custom SQL operations.
            migrationBuilder.Sql(SqliteStorageLocations.CreateSql);
            migrationBuilder.Sql(SqliteStorageLocations.SearchSql);

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new NotSupportedException("Restore a compatible database archive to revert file locations.");

        }
    }
}
