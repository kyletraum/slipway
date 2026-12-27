using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Slipway.Domain;
using Slipway.Infrastructure.Configurations;

namespace Slipway.Infrastructure;

sealed class EventConfiguration : IEntityTypeConfiguration<Event>
{
    public void Configure(EntityTypeBuilder<Event> e)
    {
        e.ToTable("event", t => t.HasCheckConstraint("event_title_not_blank", "btrim(title) <> ''"));
        e.Property(x => x.Id).HasDefaultValueSql(Conventions.NewUuid);
        e.Property(x => x.Title).HasMaxLength(Event.MaxTitle);
        e.Property(x => x.Location).HasMaxLength(Event.MaxLocation);
        e.Property(x => x.Description).HasMaxLength(Event.MaxDescription);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Conventions.Now);
        e.Property(x => x.UpdatedAt).HasDefaultValueSql(Conventions.Now);
        e.HasIndex(x => x.StartsAt).IsDescending().HasDatabaseName("event_latest_first");
    }
}
