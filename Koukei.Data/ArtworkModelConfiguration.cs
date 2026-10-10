using Koukei.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data;

internal static class ArtworkModelConfiguration
{
    public static void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ArtworkAsset>(asset =>
        {
            asset.ToTable("ArtworkAssets", table =>
            {
                table.HasCheckConstraint("CK_ArtworkAssets_Hash",
                    "length(ContentHash) = 64 AND ContentHash NOT GLOB '*[^0-9a-f]*'");
                table.HasCheckConstraint("CK_ArtworkAssets_Path",
                    "length(RelativePath) > 0 AND substr(RelativePath, 1, 1) <> '/' " +
                    "AND instr(RelativePath, char(92)) = 0 AND instr(RelativePath, ':') = 0 " +
                    "AND instr('/' || RelativePath || '/', '/../') = 0 " +
                    "AND instr('/' || RelativePath || '/', '/./') = 0 AND instr(RelativePath, '//') = 0");
                table.HasCheckConstraint("CK_ArtworkAssets_Size", "FileSize > 0");
                table.HasCheckConstraint("CK_ArtworkAssets_Dimensions",
                    "(Width IS NULL OR Width > 0) AND (Height IS NULL OR Height > 0)");
                table.HasCheckConstraint("CK_ArtworkAssets_ContentType", "ContentType LIKE 'image/%'");
            });
            asset.HasKey(x => x.Id);
            asset.Property(x => x.Id).ValueGeneratedNever();
            asset.HasIndex(x => x.ContentHash).IsUnique();
            asset.HasIndex(x => x.RelativePath).IsUnique();
            asset.HasIndex(x => x.UnreferencedSince);
        });

        modelBuilder.Entity<ArtworkPlacement>(placement =>
        {
            placement.UseTpcMappingStrategy();
            placement.HasKey(x => x.Id);
            placement.Property(x => x.Id).ValueGeneratedNever();
            placement.HasOne(x => x.Asset).WithMany().HasForeignKey(x => x.AssetId)
                .OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<MediaArtwork>(placement =>
        {
            placement.ToTable("MediaArtwork", table =>
                table.HasCheckConstraint("CK_MediaArtwork_Position", "ImageIndex >= 0"));
            placement.HasIndex(x => new { x.ItemId, x.ImageType, x.ImageIndex }).IsUnique();
            placement.HasOne(x => x.Item).WithMany(x => x.Artwork).HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<PersonArtwork>(placement =>
        {
            placement.ToTable("PersonArtwork", table =>
                table.HasCheckConstraint("CK_PersonArtwork_Position", "ImageIndex >= 0"));
            placement.HasIndex(x => new { x.PersonId, x.ImageType, x.ImageIndex }).IsUnique();
            placement.HasOne(x => x.Person).WithMany(x => x.Images).HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<StudioArtwork>(placement =>
        {
            placement.ToTable("StudioArtwork", table =>
                table.HasCheckConstraint("CK_StudioArtwork_Position", "ImageIndex >= 0"));
            placement.HasIndex(x => new { x.StudioId, x.ImageType, x.ImageIndex }).IsUnique();
            placement.HasOne(x => x.Studio).WithMany(x => x.Images).HasForeignKey(x => x.StudioId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
