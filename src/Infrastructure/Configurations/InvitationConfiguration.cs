using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Slipway.Domain;

namespace Slipway.Infrastructure.Configurations;

sealed class InvitationConfiguration : IEntityTypeConfiguration<Invitation>
{
    public void Configure(EntityTypeBuilder<Invitation> e)
    {
        e.ToTable("invitation", t => t.HasCheckConstraint("invitation_link_sha256_hex", "link_sha256 ~ '^[0-9a-f]{64}$'"));
        e.Property(x => x.Id).HasDefaultValueSql(Conventions.NewUuid);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Conventions.Now);
        e.Property(x => x.Address).HasMaxLength(PersonAddress.MaxLength);
        e.Property(x => x.Normalized).HasMaxLength(PersonAddress.MaxLength);
        e.Property(x => x.LinkSha256).HasColumnType("character(64)");
        // An admin who is removed leaves no way in behind them.
        e.HasOne<SlipwayUser>().WithMany().HasForeignKey(x => x.InvitedById).OnDelete(DeleteBehavior.Cascade);
        e.HasIndex(x => x.Normalized).IsUnique().HasDatabaseName("invitation_one_for_an_address");
        e.HasIndex(x => x.LinkSha256).IsUnique().HasDatabaseName("invitation_link");
    }
}
