using JobFunnel.Funnel.Infrastructure.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace JobFunnel.Funnel.Infrastructure.Persistence.Configurations;

internal sealed class ProcessedEventConfiguration : IEntityTypeConfiguration<ProcessedEvent>
{
    public const string TableName = "ProcessedEvents";

    public void Configure(EntityTypeBuilder<ProcessedEvent> builder)
    {
        builder.ToTable(TableName);
        // The key is the event's id alone: unique across tenants, as event ids are.
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.TenantId).HasColumnName(OpportunityConfiguration.TenantIdColumn);
        builder.Property(e => e.Type).HasMaxLength(ProcessedEvent.MaxTypeLength);
    }
}
