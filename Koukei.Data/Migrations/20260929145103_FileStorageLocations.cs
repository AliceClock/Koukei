using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Koukei.Data.Migrations
{
    /// <inheritdoc />
    public partial class FileStorageLocations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER MediaFilesSearch_Insert;
                DROP TRIGGER MediaFilesSearch_Update;
                DROP TRIGGER MediaFilesSearch_Delete;
                DROP TABLE MediaFilesSearch;
                """);
            migrationBuilder.DropIndex(
                name: "IX_MediaFiles_NormalizedPath",
                table: "MediaFiles");

            migrationBuilder.RenameColumn(
                name: "Path",
                table: "MediaFiles",
                newName: "RelativePath");

            migrationBuilder.RenameColumn(
                name: "NormalizedPath",
                table: "MediaFiles",
                newName: "NormalizedRelativePath");

            migrationBuilder.AddColumn<Guid>(
                name: "StorageRootId",
                table: "MediaFiles",
                type: "TEXT",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.CreateTable(
                name: "StorageRoots",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    Path = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: false),
                    NormalizedPath = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: false),
                    DateCreated = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StorageRoots", x => x.Id);
                    table.CheckConstraint("CK_StorageRoots_Revision", "Revision > 0");
                });

            migrationBuilder.Sql("""
                INSERT INTO StorageRoots (Id, Revision, Path, NormalizedPath, DateCreated)
                SELECT upper(hex(randomblob(4)) || '-' || hex(randomblob(2)) || '-' || hex(randomblob(2)) || '-' || hex(randomblob(2)) || '-' || hex(randomblob(6))),
                       1, RootPath, koukei_relative_key(RootPath), 0
                FROM (SELECT min(koukei_storage_root(RelativePath)) AS RootPath FROM MediaFiles
                      GROUP BY koukei_relative_key(koukei_storage_root(RelativePath)));
                UPDATE MediaFiles SET StorageRootId=(SELECT Id FROM StorageRoots WHERE NormalizedPath=koukei_relative_key(koukei_storage_root(MediaFiles.RelativePath))),
                    NormalizedRelativePath=koukei_relative_key(koukei_relative_path(RelativePath)),
                    RelativePath=koukei_relative_path(RelativePath);
                """);

            migrationBuilder.CreateIndex(
                name: "IX_MediaFiles_StorageRootId_NormalizedRelativePath",
                table: "MediaFiles",
                columns: new[] { "StorageRootId", "NormalizedRelativePath" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StorageRoots_NormalizedPath",
                table: "StorageRoots",
                column: "NormalizedPath",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_MediaFiles_StorageRoots_StorageRootId",
                table: "MediaFiles",
                column: "StorageRootId",
                principalTable: "StorageRoots",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new NotSupportedException("Restore a compatible database archive to revert file locations.");
        }
    }
}
