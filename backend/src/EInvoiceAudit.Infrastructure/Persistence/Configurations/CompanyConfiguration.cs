using EInvoiceAudit.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EInvoiceAudit.Infrastructure.Persistence.Configurations;

public sealed class CompanyConfiguration : IEntityTypeConfiguration<Company>
{
    public void Configure(EntityTypeBuilder<Company> builder)
    {
        builder.ToTable("companies");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id)
            .HasDefaultValueSql("gen_random_uuid()");

        builder.Property(x => x.Name)
            .HasMaxLength(255)
            .IsRequired();

        builder.Property(x => x.TaxCode)
            .HasMaxLength(14)
            .IsRequired();

        builder.Property(x => x.LegacyTaxCode)
            .HasMaxLength(14);

        builder.Property(x => x.Address)
            .HasColumnType("text");

        builder.Property(x => x.SettingsJson)
            .HasColumnType("jsonb")
            .HasDefaultValueSql("""'{"roundingTolerance": 1, "priceSpikeThresholdPct": 15, "certExpiryAlertDays": [30, 14, 7]}'::jsonb""")
            .IsRequired();

        builder.Property(x => x.CreatedAt)
            .HasColumnType("timestamptz")
            .HasDefaultValueSql("NOW()")
            .IsRequired();

        builder.Property(x => x.UpdatedAt)
            .HasColumnType("timestamptz")
            .HasDefaultValueSql("NOW()")
            .IsRequired();
    }
}
