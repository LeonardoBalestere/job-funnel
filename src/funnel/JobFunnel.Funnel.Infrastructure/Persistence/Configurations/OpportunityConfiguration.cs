using JobFunnel.Funnel.Domain.Opportunities;
using JobFunnel.Funnel.Domain.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace JobFunnel.Funnel.Infrastructure.Persistence.Configurations;

internal sealed class OpportunityConfiguration : IEntityTypeConfiguration<Opportunity>
{
    public const string TenantIdColumn = "TenantId";

    public void Configure(EntityTypeBuilder<Opportunity> builder)
    {
        builder.ToTable("Opportunities");
        builder.HasKey(o => o.Id);
        builder.Property(o => o.Id).ValueGeneratedNever();

        builder.Property(o => o.TenantId)
            .HasColumnName(TenantIdColumn)
            .HasConversion(tenant => tenant.Value, value => new TenantId(value));

        // Transitions refer to their opportunity through this key, so a transition can only
        // belong to an opportunity of its own tenant.
        builder.HasAlternateKey(o => new { o.TenantId, o.Id });

        builder.Property(o => o.PostingId).HasMaxLength(64);
        builder.HasIndex(o => new { o.TenantId, o.PostingId }).IsUnique();

        builder.Property(o => o.Status).HasConversion<string>().HasMaxLength(16);
        builder.Property(o => o.DiscardReason).HasConversion<string>().HasMaxLength(32);
        builder.Property(o => o.Notes);
        builder.Property(o => o.Version).IsConcurrencyToken();

        builder.ComplexProperty(o => o.Snapshot, snapshot =>
        {
            snapshot.Property(s => s.Title).HasColumnName("Title").HasMaxLength(300);
            snapshot.Property(s => s.Company).HasColumnName("Company").HasMaxLength(200);
            snapshot.Property(s => s.Url).HasColumnName("Url").HasMaxLength(2048);
            snapshot.Property(s => s.Location).HasColumnName("Location").HasMaxLength(200);
            snapshot.Property(s => s.WorkMode).HasColumnName("WorkMode").HasConversion<string>().HasMaxLength(16);
            snapshot.Property(s => s.Level).HasColumnName("Level").HasMaxLength(100);
            snapshot.Property(s => s.International).HasColumnName("International");
            snapshot.Property(s => s.SalaryText).HasColumnName("SalaryText").HasMaxLength(200);
            snapshot.Property(s => s.Channel).HasColumnName("Channel").HasMaxLength(100);
            snapshot.Property(s => s.Origin).HasColumnName("Origin").HasConversion<string>().HasMaxLength(16);
            snapshot.Property(s => s.FitScore).HasColumnName("FitScore");
            snapshot.Property(s => s.FitReason).HasColumnName("FitReason").HasMaxLength(2000);
            snapshot.Property(s => s.PublishedAt).HasColumnName("PublishedAt");
            snapshot.Property(s => s.PostingVersion).HasColumnName("PostingVersion");
            // A JSON array of canonical term names, searched with OPENJSON.
            snapshot.PrimitiveCollection(s => s.Terms).HasColumnName("Terms");
        });

        builder.HasMany(o => o.Transitions)
            .WithOne()
            .HasForeignKey(TenantIdColumn, "OpportunityId")
            .HasPrincipalKey(o => new { o.TenantId, o.Id })
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(o => o.Transitions).HasField("_transitions");
    }
}
