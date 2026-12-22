using EInvoiceAudit.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EInvoiceAudit.Infrastructure.Persistence.Configurations;

public sealed class EmailSyncLogConfiguration : IEntityTypeConfiguration<EmailSyncLog>
{
    public const string OpenRunUniqueIndexName = "ux_email_sync_logs_config_open";

    public void Configure(EntityTypeBuilder<EmailSyncLog> builder)
    {
        builder.ToTable("email_sync_logs", tableBuilder =>
        {
            tableBuilder.HasCheckConstraint("ck_email_sync_logs_trigger", "trigger IN ('SCHEDULED', 'MANUAL')");
            tableBuilder.HasCheckConstraint(
                "ck_email_sync_logs_status",
                "status IN ('QUEUED', 'RUNNING', 'SUCCEEDED', 'PARTIAL', 'FAILED', 'INTERRUPTED')");
            tableBuilder.HasCheckConstraint(
                "ck_email_sync_logs_counters",
                "messages_scanned >= 0 AND files_imported >= 0 AND files_duplicate >= 0 AND files_rejected >= 0 AND messages_failed >= 0 AND messages_without_attachments >= 0 AND files_ignored >= 0");
        });

        builder.HasKey(x => x.Id);
        builder.Property<uint>("xmin")
            .IsRowVersion();
        builder.Property(x => x.Id)
            .HasDefaultValueSql("gen_random_uuid()");

        builder.Property(x => x.CompanyId)
            .IsRequired();

        builder.Property(x => x.ConfigId)
            .IsRequired();

        builder.Property(x => x.Trigger)
            .HasConversion<string>()
            .HasMaxLength(20)
            .IsRequired();

        builder.Property(x => x.Status)
            .HasConversion<string>()
            .HasMaxLength(20)
            .IsRequired();

        builder.Property(x => x.StartedAt)
            .HasColumnType("timestamptz")
            .IsRequired();

        builder.Property(x => x.FinishedAt)
            .HasColumnType("timestamptz");

        builder.Property(x => x.ErrorCode)
            .HasMaxLength(EmailSyncLog.ErrorCodeMaxLength);

        builder.HasIndex(x => new { x.CompanyId, x.StartedAt })
            .HasDatabaseName("ix_email_sync_logs_company_started_at");

        builder.HasIndex(x => x.ConfigId, "ix_email_sync_logs_config_id")
            .HasDatabaseName("ix_email_sync_logs_config_id");

        builder.HasIndex(x => x.ConfigId, OpenRunUniqueIndexName)
            .IsUnique()
            .HasDatabaseName(OpenRunUniqueIndexName)
            .HasFilter("status IN ('QUEUED', 'RUNNING') AND deleted = FALSE");

        builder.HasOne(x => x.Company)
            .WithMany()
            .HasForeignKey(x => x.CompanyId)
            .OnDelete(DeleteBehavior.ClientNoAction);

        builder.HasOne(x => x.Config)
            .WithMany()
            .HasForeignKey(x => x.ConfigId)
            .OnDelete(DeleteBehavior.ClientNoAction);
    }
}
