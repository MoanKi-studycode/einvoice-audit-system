using EInvoiceAudit.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EInvoiceAudit.Infrastructure.Persistence.Configurations;

public sealed class PartnerTaxCacheConfiguration : IEntityTypeConfiguration<PartnerTaxCache>
{
    public void Configure(EntityTypeBuilder<PartnerTaxCache> builder)
    {
        builder.ToTable("partner_tax_cache");

        builder.HasKey(x => x.TaxCode);

        builder.Property(x => x.TaxCode)
            .HasMaxLength(14)
            .IsRequired();

        builder.Property(x => x.LegalName)
            .HasMaxLength(255);

        builder.Property(x => x.Address)
            .HasColumnType("text");

        builder.Property(x => x.RawResponseJson)
            .HasColumnType("jsonb");

        builder.Property(x => x.FetchedAt)
            .HasColumnType("timestamptz")
            .HasDefaultValueSql("NOW()")
            .IsRequired();
    }
}
