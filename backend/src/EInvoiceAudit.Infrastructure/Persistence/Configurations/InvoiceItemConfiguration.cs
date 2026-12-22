using EInvoiceAudit.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EInvoiceAudit.Infrastructure.Persistence.Configurations;

public sealed class InvoiceItemConfiguration : IEntityTypeConfiguration<InvoiceItem>
{
    public void Configure(EntityTypeBuilder<InvoiceItem> builder)
    {
        builder.ToTable("invoice_items");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id)
            .HasDefaultValueSql("gen_random_uuid()");

        builder.Property(x => x.InvoiceId)
            .IsRequired();

        builder.Property(x => x.LineNo)
            .IsRequired();

        builder.Property(x => x.Nature);

        builder.Property(x => x.ItemCode)
            .HasMaxLength(50);

        builder.Property(x => x.ItemName)
            .HasMaxLength(500)
            .IsRequired();

        builder.Property(x => x.Unit)
            .HasMaxLength(50);

        builder.Property(x => x.Quantity)
            .HasColumnType("decimal(18,6)")
            .HasDefaultValue(0m)
            .IsRequired();

        builder.Property(x => x.UnitPrice)
            .HasColumnType("decimal(18,2)")
            .HasDefaultValue(0m)
            .IsRequired();

        builder.Property(x => x.DiscountAmount)
            .HasColumnType("decimal(18,2)")
            .HasDefaultValue(0m)
            .IsRequired();

        builder.Property(x => x.VatRate)
            .HasMaxLength(20);

        builder.Property(x => x.VatAmount)
            .HasColumnType("decimal(18,2)")
            .HasDefaultValue(0m)
            .IsRequired();

        builder.Property(x => x.LineTotal)
            .HasColumnType("decimal(18,2)")
            .HasDefaultValue(0m)
            .IsRequired();

        builder.HasOne(x => x.Invoice)
            .WithMany(i => i.Items)
            .HasForeignKey(x => x.InvoiceId)
            .OnDelete(DeleteBehavior.ClientNoAction);

        builder.HasIndex(x => new { x.ItemName, x.InvoiceId })
            .HasDatabaseName("ix_invoice_items_price_history")
            .HasFilter("deleted = FALSE");

        builder.HasIndex(x => new { x.InvoiceId, x.LineNo })
            .HasDatabaseName("ix_invoice_items_invoice_line_active")
            .HasFilter("deleted = FALSE");
    }
}
