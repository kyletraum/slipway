using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Slipway.Domain;

namespace Slipway.Infrastructure.Configurations;

/// <summary>The rules that must hold whatever two requests do at the same moment are the database's.</summary>
sealed class PersonAddressConfiguration : IEntityTypeConfiguration<PersonAddress>
{
    /// <summary>Broken when a second person confirms an address.</summary>
    public const string OneOwner = "person_address_confirmed_once";

    public void Configure(EntityTypeBuilder<PersonAddress> e)
    {
        e.ToTable("person_address", t =>
        {
            t.HasCheckConstraint("person_address_main_is_confirmed", "NOT is_main OR confirmed_at IS NOT NULL");
            t.HasCheckConstraint("person_address_link_is_whole", "(link_sha256 IS NULL) = (link_expires_at IS NULL)");
            t.HasCheckConstraint("person_address_link_sha256_hex", "link_sha256 ~ '^[0-9a-f]{64}$'");
        });
        e.Property(x => x.Id).HasDefaultValueSql(Conventions.NewUuid);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Conventions.Now);
        e.Property(x => x.Address).HasMaxLength(PersonAddress.MaxLength);
        e.Property(x => x.Normalized).HasMaxLength(PersonAddress.MaxLength);
        e.Property(x => x.LinkSha256).HasColumnType("character(64)");
        // Whoever is removed takes their addresses with them.
        e.HasOne<SlipwayUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        e.HasIndex(x => new { x.UserId, x.Normalized }).IsUnique().HasDatabaseName("person_address_listed_once");
        e.HasIndex(x => x.Normalized).IsUnique().HasFilter("confirmed_at IS NOT NULL").HasDatabaseName(OneOwner);
        e.HasIndex(x => x.UserId).IsUnique().HasFilter("is_main").HasDatabaseName("person_address_one_main");
        e.HasIndex(x => x.LinkSha256).IsUnique().HasDatabaseName("person_address_link");
    }
}
