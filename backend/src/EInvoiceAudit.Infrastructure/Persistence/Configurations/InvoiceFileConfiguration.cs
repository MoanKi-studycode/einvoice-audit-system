using EInvoiceAudit.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EInvoiceAudit.Infrastructure.Persistence.Configurations;

public sealed class InvoiceFileConfiguration : IEntityTypeConfiguration<InvoiceFile>
{
    public void Configure(EntityTypeBuilder<InvoiceFile> builder)
    {
        builder.ToTable("invoice_files", tableBuilder =>
        {
            tableBuilder.HasCheckConstraint(
                "ck_invoice_files_file_type",
                "file_type IN ('XML', 'PDF')");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id)
            .HasDefaultValueSql("gen_random_uuid()");

        builder.Property(x => x.InvoiceId)
            .IsRequired();

        builder.Property(x => x.FileType)
            .HasConversion<string>()
            .HasMaxLength(10)
            .IsRequired();

        builder.Property(x => x.OriginalFilename)
            .HasMaxLength(255)
            .IsRequired();

        builder.Property(x => x.ObjectKey)
            .HasMaxLength(512)
            .IsRequired();

        // Object keys in MinIO are content-addressed ({companyId}/{yyyy}/{MM}/{sha256}.{ext}).
        // Soft-deleted invoices retain their immutable invoice_files rows, so re-uploading the same
        // file for a new active invoice legitimately references the same MinIO object key.
        builder.HasIndex(x => x.ObjectKey)
            .HasDatabaseName("ix_invoice_files_object_key");

        builder.HasIndex(x => new { x.InvoiceId, x.ObjectKey })
            .IsUnique()
            .HasDatabaseName("ux_invoice_files_invoice_object_key");

        builder.Property(x => x.Sha256Hash)
            .HasColumnName("sha256_hash")
            .HasColumnType("char(64)")
            .IsRequired();

        builder.Property(x => x.FileSizeBytes)
            .HasColumnType("bigint")
            .IsRequired();

        builder.Property(x => x.UploadedBy)
            .IsRequired();

        builder.Property(x => x.UploadedAt)
            .HasColumnType("timestamptz")
            .HasDefaultValueSql("NOW()")
            .IsRequired();

        builder.HasOne(x => x.Invoice)
            .WithMany(i => i.Files)
            .HasForeignKey(x => x.InvoiceId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(x => x.UploadedByUser)
            .WithMany()
            .HasForeignKey(x => x.UploadedBy)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => x.Sha256Hash)
            .HasDatabaseName("ix_invoice_files_sha256");
    }
}
