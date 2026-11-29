using JobFunnel.Funnel.Domain.Opportunities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace JobFunnel.Funnel.Infrastructure.Persistence.Configurations;

internal sealed class TransitionConfiguration : IEntityTypeConfiguration<Transition>
{
    public void Configure(EntityTypeBuilder<Transition> builder)
    {
        builder.ToTable("Transitions");
        builder.HasKey(t => t.Id);
        builder.Property(t => t.Id).ValueGeneratedNever();
        builder.Property(t => t.FromStatus).HasConversion<string>().HasMaxLength(16);
        builder.Property(t => t.ToStatus).HasConversion<string>().HasMaxLength(16);
        builder.Property(t => t.DiscardReason).HasConversion<string>().HasMaxLength(32);
        builder.Property(t => t.Actor).HasConversion<string>().HasMaxLength(16);
        builder.HasIndex(OpportunityConfiguration.TenantIdColumn, "OpportunityId", nameof(Transition.OccurredAt));
    }
}
