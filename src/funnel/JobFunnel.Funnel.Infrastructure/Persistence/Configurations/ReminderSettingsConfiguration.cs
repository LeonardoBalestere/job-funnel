using JobFunnel.Funnel.Domain.Reminders;
using JobFunnel.Funnel.Domain.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace JobFunnel.Funnel.Infrastructure.Persistence.Configurations;

internal sealed class ReminderSettingsConfiguration : IEntityTypeConfiguration<ReminderSettings>
{
    public void Configure(EntityTypeBuilder<ReminderSettings> builder)
    {
        builder.ToTable("ReminderSettings");

        // One row per tenant, so the tenant is the key.
        builder.Property(s => s.TenantId)
            .HasColumnName(OpportunityConfiguration.TenantIdColumn)
            .HasConversion(tenant => tenant.Value, value => new TenantId(value))
            .ValueGeneratedNever();
        builder.HasKey(s => s.TenantId);
        builder.Property(s => s.FollowUpDays);
        builder.Property(s => s.NoResponseDays);
    }
}
