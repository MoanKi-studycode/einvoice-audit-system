using EInvoiceAudit.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EInvoiceAudit.Infrastructure.Persistence.Configurations;

public sealed class InvoicePaymentConfirmationConfiguration : IEntityTypeConfiguration<InvoicePaymentConfirmation>
{
    public const string ActiveUniqueIndexName = "ux_invoice_payment_confirmations_active";

    public void Configure(EntityTypeBuilder<InvoicePaymentConfirmation> builder)
    {
        builder.ToTable("invoice_payment_confirmations", tableBuilder =>
        {
            tableBuilder.HasCheckConstraint(
                "ck_invoice_payment_confirmations_status",
                "status IN ('CONFIRMED_NON_CASH', 'CONFIRMED_CASH')");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id)
            .HasDefaultValueSql("gen_random_uuid()");

        builder.Property(x => x.CompanyId)
            .IsRequired();

        builder.Property(x => x.InvoiceId)
            .IsRequired();

        builder.Property(x => x.Status)
            .HasConversion<string>()
            .HasMaxLength(30)
            .IsRequired();

        builder.Property(x => x.Reference)
            .HasMaxLength(InvoicePaymentConfirmation.ReferenceMaxLength);

        builder.Property(x => x.PaymentDate)
            .HasColumnType("date");

        builder.Property(x => x.Note)
            .HasMaxLength(InvoicePaymentConfirmation.NoteMaxLength);

        builder.HasIndex(x => x.InvoiceId)
            .IsUnique()
            .HasDatabaseName(ActiveUniqueIndexName)
            .HasFilter("deleted = FALSE");

        builder.HasIndex(x => new { x.CompanyId, x.InvoiceId })
            .HasDatabaseName("ix_invoice_payment_confirmations_company_invoice");

        builder.HasOne(x => x.Company)
            .WithMany()
            .HasForeignKey(x => x.CompanyId)
            .OnDelete(DeleteBehavior.ClientNoAction);

        builder.HasOne(x => x.Invoice)
            .WithMany()
            .HasForeignKey(x => x.InvoiceId)
            .OnDelete(DeleteBehavior.ClientNoAction);
    }
}
