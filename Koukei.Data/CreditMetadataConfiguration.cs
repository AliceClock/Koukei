using Koukei.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data;

internal static class CreditMetadataConfiguration
{
    internal static void Configure(ModelBuilder builder)
    {
        var profile = builder.Entity<CreditMetadataProfile>();
        profile.ToTable("CreditMetadataProfiles", table => table.HasCheckConstraint(
            "CK_CreditMetadataProfiles_Owner", "(PersonId IS NOT NULL AND StudioId IS NULL) OR (PersonId IS NULL AND StudioId IS NOT NULL)"));
        profile.HasKey(x => x.Id);
        profile.Property(x => x.Revision).IsConcurrencyToken();
        profile.HasIndex(x => x.PersonId).IsUnique();
        profile.HasIndex(x => x.StudioId).IsUnique();
        profile.HasOne<Person>().WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Cascade);
        profile.HasOne<Studio>().WithMany().HasForeignKey(x => x.StudioId).OnDelete(DeleteBehavior.Cascade);
        var identities = builder.Entity<CreditExternalIdentity>();
        identities.ToTable("CreditExternalIdentities");
        identities.HasKey(x => new { x.ProfileId, x.ProviderKey, x.ResourceType });
        identities.HasIndex(x => new { x.ProviderKey, x.ResourceType, x.ExternalId }).IsUnique();
        profile.HasMany(x => x.Identities).WithOne().HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.Cascade);
        var links = builder.Entity<CreditExternalLink>();
        links.ToTable("CreditExternalLinks");
        links.HasKey(x => new { x.ProfileId, x.SortOrder });
        profile.HasMany(x => x.Links).WithOne().HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.Cascade);
        var fields = builder.Entity<CreditFieldState>();
        fields.ToTable("CreditFieldStates");
        fields.HasKey(x => new { x.ProfileId, x.Field });
        profile.HasMany(x => x.Fields).WithOne().HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.Cascade);
    }
}
