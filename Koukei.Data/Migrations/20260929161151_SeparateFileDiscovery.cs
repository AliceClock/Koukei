using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Koukei.Data.Migrations
{
    /// <inheritdoc />
    public partial class SeparateFileDiscovery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE TABLE __FileDiscoveryCopy AS SELECT Id AS FileId, MediaLibraryId AS LibraryId, LibraryRootId AS RootId, LastSeenScanId AS ScanId
                FROM MediaFiles WHERE MediaLibraryId IS NOT NULL OR LibraryRootId IS NOT NULL OR LastSeenScanId IS NOT NULL;
                DROP VIEW MediaFileLocations;
                DROP TRIGGER FileLocations_Insert;
                DROP TRIGGER FileLocations_Update;
                DROP TRIGGER FileLocations_RootInsert;
                DROP TRIGGER FileLocations_RootUpdate;
                DROP TRIGGER MediaFilesSearch_Insert;
                DROP TRIGGER MediaFilesSearch_Update;
                DROP TRIGGER MediaFilesSearch_Delete;
                DROP TRIGGER MediaFilesSearch_RootUpdate;
                DROP TABLE MediaFilesSearch;
                """);
            migrationBuilder.DropForeignKey(
                name: "FK_MediaFiles_MediaLibraries_MediaLibraryId",
                table: "MediaFiles");

            migrationBuilder.DropForeignKey(
                name: "FK_MediaFiles_MediaLibraryRoots_LibraryRootId",
                table: "MediaFiles");

            migrationBuilder.DropForeignKey(
                name: "FK_MediaFiles_MediaLibraryScans_LastSeenScanId",
                table: "MediaFiles");

            migrationBuilder.DropIndex(
                name: "IX_MediaFiles_LastSeenScanId",
                table: "MediaFiles");

            migrationBuilder.DropIndex(
                name: "IX_MediaFiles_LibraryRootId",
                table: "MediaFiles");

            migrationBuilder.DropIndex(
                name: "IX_MediaFiles_LibraryRootId_FileIdentity",
                table: "MediaFiles");

            migrationBuilder.DropIndex(
                name: "IX_MediaFiles_MediaLibraryId",
                table: "MediaFiles");

            migrationBuilder.DropColumn(
                name: "LastSeenScanId",
                table: "MediaFiles");

            migrationBuilder.DropColumn(
                name: "LibraryRootId",
                table: "MediaFiles");

            migrationBuilder.DropColumn(
                name: "MediaLibraryId",
                table: "MediaFiles");

            migrationBuilder.CreateTable(
                name: "FileDiscoveryStates",
                columns: table => new
                {
                    FileId = table.Column<Guid>(type: "TEXT", nullable: false),
                    LibraryId = table.Column<Guid>(type: "TEXT", nullable: true),
                    RootId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ScanId = table.Column<Guid>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FileDiscoveryStates", x => x.FileId);
                    table.ForeignKey(
                        name: "FK_FileDiscoveryStates_MediaFiles_FileId",
                        column: x => x.FileId,
                        principalTable: "MediaFiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_FileDiscoveryStates_MediaLibraries_LibraryId",
                        column: x => x.LibraryId,
                        principalTable: "MediaLibraries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_FileDiscoveryStates_MediaLibraryRoots_RootId",
                        column: x => x.RootId,
                        principalTable: "MediaLibraryRoots",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_FileDiscoveryStates_MediaLibraryScans_ScanId",
                        column: x => x.ScanId,
                        principalTable: "MediaLibraryScans",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.Sql("INSERT INTO FileDiscoveryStates SELECT * FROM __FileDiscoveryCopy; DROP TABLE __FileDiscoveryCopy;");
            migrationBuilder.CreateIndex(
                name: "IX_FileDiscoveryStates_LibraryId",
                table: "FileDiscoveryStates",
                column: "LibraryId");

            migrationBuilder.CreateIndex(
                name: "IX_FileDiscoveryStates_RootId",
                table: "FileDiscoveryStates",
                column: "RootId");

            migrationBuilder.CreateIndex(
                name: "IX_FileDiscoveryStates_ScanId",
                table: "FileDiscoveryStates",
                column: "ScanId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new NotSupportedException("Restore a compatible archive to revert separated discovery state.");
        }
    }
}