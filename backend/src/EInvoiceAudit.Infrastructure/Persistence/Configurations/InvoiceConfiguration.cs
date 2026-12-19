using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EInvoiceAudit.Infrastructure.Persistence.Configurations;

public sealed class InvoiceConfiguration : IEntityTypeConfiguration<Invoice>
{
    public void Configure(EntityTypeBuilder<Invoice> builder)
    {
        builder.ToTable("invoices", tableBuilder =>
        {
            tableBuilder.HasCheckConstraint(
                "ck_invoices_direction",
                "direction IN ('INPUT', 'OUTPUT')");

            tableBuilder.HasCheckConstraint(
                "ck_invoices_lifecycle_status",
                "lifecycle_status IN ('ORIGINAL', 'REPLACED', 'ADJUSTED', 'CANCELLED')");

            tableBuilder.HasCheckConstraint(
                "ck_invoices_audit_status",
                "audit_status IN ('VERIFIED', 'PENDING_XML', 'WARNING', 'INVALID', 'MANUAL_REVIEW')");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id)
            .HasDefaultValueSql("gen_random_uuid()");

        builder.Property(x => x.CompanyId)
            .IsRequired();

        builder.Property(x => x.Direction)
            .HasConversion<string>()
            .HasMaxLength(10)
            .IsRequired();

        builder.Property(x => x.InvoiceType)
            .HasMaxLength(150);

        builder.Property(x => x.TemplateCode)
            .HasMaxLength(10)
            .IsRequired();

        builder.Property(x => x.SerialCode)
            .HasMaxLength(20)
            .IsRequired();

        builder.Property(x => x.InvoiceNumber)
            .HasMaxLength(20)
            .IsRequired();

        builder.Property(x => x.IssueDate)
            .HasColumnType("date")
            .IsRequired();

        builder.Property(x => x.SigningTime)
            .HasColumnType("timestamptz");

        builder.Property(x => x.PaymentMethod)
            .HasMaxLength(Invoice.PaymentMethodMaxLength);

        builder.Property(x => x.Mccqt)
            .HasMaxLength(50);

        builder.Property(x => x.LookupCode)
            .HasMaxLength(100);

        builder.Property(x => x.SellerTaxCode)
            .HasMaxLength(14)
            .IsRequired();

        builder.Property(x => x.SellerName)
            .HasMaxLength(255)
            .IsRequired();

        builder.Property(x => x.SellerAddress)
            .HasColumnType("text");

        builder.Property(x => x.SellerBankAccount)
            .HasMaxLength(50);

        builder.Property(x => x.BuyerTaxCode)
            .HasMaxLength(14);

        builder.Property(x => x.BuyerName)
            .HasMaxLength(255);

        builder.Property(x => x.BuyerAddress)
            .HasColumnType("text");

        builder.Property(x => x.CurrencyCode)
            .HasMaxLength(10)
            .HasDefaultValue("VND")
            .IsRequired();

        builder.Property(x => x.ExchangeRate)
            .HasColumnType("decimal(18,4)");

        builder.Property(x => x.TotalBeforeTax)
            .HasColumnType("decimal(18,2)")
            .HasDefaultValue(0m)
            .IsRequired();

        builder.Property(x => x.TotalDiscount)
            .HasColumnType("decimal(18,2)")
            .HasDefaultValue(0m)
            .IsRequired();

        builder.Property(x => x.TotalVat)
            .HasColumnType("decimal(18,2)")
            .HasDefaultValue(0m)
            .IsRequired();

        builder.Property(x => x.TotalAmount)
            .HasColumnType("decimal(18,2)")
            .HasDefaultValue(0m)
            .IsRequired();

        builder.Property(x => x.TotalBeforeTaxVnd)
            .HasColumnType("decimal(18,2)");

        builder.Property(x => x.TotalDiscountVnd)
            .HasColumnType("decimal(18,2)");

        builder.Property(x => x.TotalVatVnd)
            .HasColumnType("decimal(18,2)");

        builder.Property(x => x.TotalAmountVnd)
            .HasColumnType("decimal(18,2)");

        builder.Property(x => x.LifecycleStatus)
            .HasConversion<string>()
            .HasMaxLength(20)
            .HasDefaultValue(LifecycleStatus.ORIGINAL)
            .IsRequired();

        builder.Property(x => x.RelatedInvoiceRef)
            .HasColumnType("jsonb");

        builder.Property(x => x.AuditStatus)
            .HasConversion<string>()
            .HasMaxLength(20)
            .IsRequired();

        builder.Property(x => x.DeletedReason)
            .HasColumnType("text");

        builder.Property(x => x.DeletedAt)
            .HasColumnType("timestamptz");

        builder.HasOne(x => x.Company)
            .WithMany(c => c.Invoices)
            .HasForeignKey(x => x.CompanyId)
            .OnDelete(DeleteBehavior.ClientNoAction);

        builder.HasOne(x => x.DeletedByUser)
            .WithMany()
            .HasForeignKey(x => x.DeletedBy)
            .OnDelete(DeleteBehavior.ClientNoAction);

        builder.HasIndex(x => new
        {
            x.CompanyId,
            x.SellerTaxCode,
            x.TemplateCode,
            x.SerialCode,
            x.InvoiceNumber
        })
            .IsUnique()
            .HasDatabaseName("ux_invoices_unique_active")
            .HasFilter("deleted = FALSE");

        builder.HasIndex(x => new
        {
            x.CompanyId,
            x.Direction,
            x.IssueDate,
            x.AuditStatus
        })
            .IsDescending(false, false, true, false)
            .HasDatabaseName("ix_invoices_company_date_status")
            .HasFilter("deleted = FALSE");

        builder.Property(x => x.SearchText)
            .HasColumnName(InvoiceSearchTextSql.ColumnName)
            .HasColumnType("text")
            .HasComputedColumnSql(InvoiceSearchTextSql.ComputedExpression, stored: true)
            .IsRequired();

        builder.HasIndex(x => x.SearchText)
            .HasDatabaseName(InvoiceSearchTextSql.IndexName)
            .HasMethod("gin")
            .HasOperators("gin_trgm_ops");

        builder.Ignore(x => x.ActiveItems);
        builder.Ignore(x => x.ActiveFiles);
        builder.Ignore(x => x.ActiveAuditChecks);
        builder.Ignore(x => x.HasVndConversion);
    }
}
