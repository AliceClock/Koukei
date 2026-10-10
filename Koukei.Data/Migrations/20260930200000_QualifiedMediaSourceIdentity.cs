using Microsoft.EntityFrameworkCore.Migrations;
namespace Koukei.Data.Migrations;

public partial class QualifiedMediaSourceIdentity : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(name: "ResourceType", table: "MediaMetadataExternalIds", type: "TEXT", maxLength: 128, nullable: true);
        migrationBuilder.CreateIndex(name: "IX_MediaMetadataExternalIds_ProviderKey_ResourceType_ExternalId",
            table: "MediaMetadataExternalIds", columns: ["ProviderKey", "ResourceType", "ExternalId"]);
        migrationBuilder.Sql(SqliteMediaSourceIdentity.CreateSql);
    }
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(SqliteMediaSourceIdentity.DropSql);
        migrationBuilder.DropIndex(name: "IX_MediaMetadataExternalIds_ProviderKey_ResourceType_ExternalId", table: "MediaMetadataExternalIds");
        migrationBuilder.DropColumn(name: "ResourceType", table: "MediaMetadataExternalIds");
    }
}
