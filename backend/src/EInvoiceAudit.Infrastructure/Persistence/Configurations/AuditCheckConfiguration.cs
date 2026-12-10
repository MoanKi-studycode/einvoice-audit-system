using EInvoiceAudit.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EInvoiceAudit.Infrastructure.Persistence.Configurations;

public sealed class AuditCheckConfiguration : IEntityTypeConfiguration<AuditCheck>
{
    public void Configure(EntityTypeBuilder<AuditCheck> builder)
    {
        builder.ToTable("audit_checks", tableBuilder =>
        {
            tableBuilder.HasCheckConstraint(
                "ck_audit_checks_check_code",
                "check_code IN ('SIGNATURE', 'SIGNING_TIME', 'CA_CHAIN', 'MATH', 'TAX_CODE', 'PDF_CROSSCHECK')");

            tableBuilder.HasCheckConstraint(
                "ck_audit_checks_status",
                "status IN ('PASS', 'WARNING', 'FAIL', 'UNVERIFIED_EXTERNAL')");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id)
            .HasDefaultValueSql("gen_random_uuid()");

        builder.Property(x => x.InvoiceId)
            .IsRequired();

        builder.Property(x => x.CheckCode)
            .HasConversion<string>()
            .HasMaxLength(30)
            .IsRequired();

        builder.Property(x => x.Status)
            .HasConversion<string>()
            .HasMaxLength(25)
            .IsRequired();

        builder.Property(x => x.Message)
            .HasColumnType("text")
            .IsRequired();

        builder.Property(x => x.DetailsJson)
            .HasColumnType("jsonb");

        builder.Property(x => x.CheckedAt)
            .HasColumnType("timestamptz")
            .HasDefaultValueSql("NOW()")
            .IsRequired();

        builder.Property(x => x.RunNo)
            .HasDefaultValue(1)
            .IsRequired();

        builder.HasIndex(x => new { x.InvoiceId, x.CheckCode })
            .IsUnique()
            .HasDatabaseName("ux_audit_checks_invoice_check_code_active")
            .HasFilter("deleted = FALSE");

        builder.HasIndex(x => new { x.InvoiceId, x.RunNo })
            .HasDatabaseName("ix_audit_checks_invoice_run_no");

        builder.HasOne(x => x.Invoice)
            .WithMany(i => i.AuditChecks)
            .HasForeignKey(x => x.InvoiceId)
            .OnDelete(DeleteBehavior.ClientNoAction);
    }
}
