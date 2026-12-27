using JobFunnel.Funnel.Infrastructure.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace JobFunnel.Funnel.Infrastructure.Persistence.Configurations;

internal sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public const string TableName = "Outbox";
    public const string UnpublishedIndexName = "IX_Outbox_Unpublished";

    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        builder.ToTable(TableName);
        builder.HasKey(m => m.Id);
        builder.Property(m => m.Id).ValueGeneratedNever();
        builder.Property(m => m.TenantId).HasColumnName(OpportunityConfiguration.TenantIdColumn);
        builder.Property(m => m.Type).HasMaxLength(OutboxMessage.MaxTypeLength);
        builder.Property(m => m.Payload).HasColumnType("json");
        builder.Property(m => m.TraceParent).HasMaxLength(OutboxMessage.MaxTraceParentLength).IsUnicode(false);
        builder.Property(m => m.TraceState).HasMaxLength(OutboxMessage.MaxTraceStateLength).IsUnicode(false);

        // What the publisher reads: the events not yet confirmed, oldest first.
        builder.HasIndex(m => m.Id)
            .HasDatabaseName(UnpublishedIndexName)
            .HasFilter("[PublishedAt] IS NULL");
    }
}
