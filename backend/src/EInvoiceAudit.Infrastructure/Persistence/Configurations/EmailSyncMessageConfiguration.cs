using EInvoiceAudit.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EInvoiceAudit.Infrastructure.Persistence.Configurations;

public sealed class EmailSyncMessageConfiguration : IEntityTypeConfiguration<EmailSyncMessage>
{
    public const string MessageKeyUniqueIndexName = "ux_email_sync_messages_key";

    public void Configure(EntityTypeBuilder<EmailSyncMessage> builder)
    {
        builder.ToTable("email_sync_messages", tableBuilder =>
        {
            tableBuilder.HasCheckConstraint(
                "ck_email_sync_messages_status",
                "status IN ('IMPORTED', 'DUPLICATE', 'NO_ATTACHMENTS', 'REJECTED', 'TOO_LARGE', 'FAILED')");
            tableBuilder.HasCheckConstraint(
                "ck_email_sync_messages_counters",
                "attempts >= 0 AND files_imported >= 0 AND files_duplicate >= 0 AND files_rejected >= 0 AND files_ignored >= 0 AND size_bytes >= 0");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id)
            .HasDefaultValueSql("gen_random_uuid()");

        builder.Property(x => x.CompanyId).IsRequired();
        builder.Property(x => x.ConfigId).IsRequired();
        builder.Property(x => x.LogId).IsRequired();

        builder.Property(x => x.Folder)
            .HasMaxLength(EmailSyncConfig.FolderMaxLength)
            .IsRequired();

        builder.Property(x => x.UidValidity).IsRequired();
        builder.Property(x => x.Uid).IsRequired();

        builder.Property(x => x.MessageId)
            .HasMaxLength(EmailSyncMessage.MessageIdMaxLength);

        builder.Property(x => x.Sender)
            .HasMaxLength(EmailSyncMessage.SenderMaxLength);

        builder.Property(x => x.Subject)
            .HasMaxLength(EmailSyncMessage.SubjectMaxLength);

        builder.Property(x => x.SentAt)
            .HasColumnType("timestamptz");

        builder.Property(x => x.Status)
            .HasConversion<string>()
            .HasMaxLength(20)
            .IsRequired();

        builder.Property(x => x.ErrorCode)
            .HasMaxLength(EmailSyncMessage.ErrorCodeMaxLength);

        builder.Property(x => x.ResultJson)
            .HasColumnType("jsonb");

        builder.HasIndex(x => new { x.ConfigId, x.Folder, x.UidValidity, x.Uid })
            .IsUnique()
            .HasDatabaseName(MessageKeyUniqueIndexName)
            .HasFilter("deleted = FALSE");

        builder.HasIndex(x => x.LogId)
            .HasDatabaseName("ix_email_sync_messages_log_id");

        builder.HasIndex(x => x.MessageId)
            .HasDatabaseName("ix_email_sync_messages_message_id");

        builder.HasOne(x => x.Company)
            .WithMany()
            .HasForeignKey(x => x.CompanyId)
            .OnDelete(DeleteBehavior.ClientNoAction);

        builder.HasOne(x => x.Config)
            .WithMany()
            .HasForeignKey(x => x.ConfigId)
            .OnDelete(DeleteBehavior.ClientNoAction);

        builder.HasOne(x => x.Log)
            .WithMany()
            .HasForeignKey(x => x.LogId)
            .OnDelete(DeleteBehavior.ClientNoAction);
    }
}
