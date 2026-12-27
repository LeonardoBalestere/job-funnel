using JobFunnel.Funnel.Domain.Opportunities;
using JobFunnel.Funnel.Domain.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace JobFunnel.Funnel.Infrastructure.Persistence.Configurations;

internal sealed class OpportunityConfiguration : IEntityTypeConfiguration<Opportunity>
{
    public const string TenantIdColumn = "TenantId";

    public const string StatusEnteredAtColumn = "StatusEnteredAt";

    /// <summary>
    /// The unique index that gives a tenant one Opportunity per Job Posting.
    /// </summary>
    public const string PostingIndexName = "IX_Opportunities_TenantId_PostingId";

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

        builder.Property(o => o.PostingId).HasMaxLength(Opportunity.MaxPostingIdLength);
        builder.HasIndex(o => new { o.TenantId, o.PostingId }).IsUnique().HasDatabaseName(PostingIndexName);

        builder.Property(o => o.Status).HasConversion<string>().HasMaxLength(16);
        builder.Property(o => o.DiscardReason).HasConversion<string>().HasMaxLength(32);
        builder.Property(o => o.Notes);
        builder.Property(o => o.Version).IsConcurrencyToken();

        // Null for an Opportunity stored before the time was kept: the aggregate reads it from the
        // Transitions then, and the list query by the same rule.
        builder.Ignore(o => o.StatusEnteredAt);
        builder.Property<DateTimeOffset?>("_statusEnteredAt").HasColumnName(StatusEnteredAtColumn);

        builder.ComplexProperty(o => o.Snapshot, snapshot =>
        {
            snapshot.Property(s => s.Title).HasColumnName("Title").HasMaxLength(PostingSnapshot.MaxTitleLength);
            snapshot.Property(s => s.Company).HasColumnName("Company").HasMaxLength(PostingSnapshot.MaxCompanyLength);
            // As Uri.AbsoluteUri writes it, percent-encoded, which keeps a normalized link exactly as it
            // was normalized; EF Core's default, Uri.ToString(), would decode it.
            snapshot.Property(s => s.Url).HasColumnName("Url").HasMaxLength(PostingSnapshot.MaxUrlLength)
                .HasConversion(url => url.AbsoluteUri, value => new Uri(value));
            snapshot.Property(s => s.Location).HasColumnName("Location").HasMaxLength(PostingSnapshot.MaxLocationLength);
            snapshot.Property(s => s.WorkMode).HasColumnName("WorkMode").HasConversion<string>().HasMaxLength(16);
            snapshot.Property(s => s.Level).HasColumnName("Level").HasMaxLength(PostingSnapshot.MaxLevelLength);
            snapshot.Property(s => s.International).HasColumnName("International");
            snapshot.Property(s => s.SalaryText).HasColumnName("SalaryText").HasMaxLength(PostingSnapshot.MaxSalaryTextLength);
            snapshot.Property(s => s.Channel).HasColumnName("Channel").HasMaxLength(PostingSnapshot.MaxChannelLength);
            snapshot.Property(s => s.Origin).HasColumnName("Origin").HasConversion<string>().HasMaxLength(16);
            snapshot.Property(s => s.FitScore).HasColumnName("FitScore");
            snapshot.Property(s => s.FitReason).HasColumnName("FitReason").HasMaxLength(PostingSnapshot.MaxFitReasonLength);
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

        // Taken when the Opportunity is saved and written to the outbox (FunnelDbContext).
        builder.Ignore(o => o.StatusChanges);
    }
}
