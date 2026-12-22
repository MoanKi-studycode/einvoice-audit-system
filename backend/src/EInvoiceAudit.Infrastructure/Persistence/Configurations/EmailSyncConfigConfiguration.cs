using EInvoiceAudit.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EInvoiceAudit.Infrastructure.Persistence.Configurations;

public sealed class EmailSyncConfigConfiguration : IEntityTypeConfiguration<EmailSyncConfig>
{
    public const string ActiveUniqueIndexName = "ux_email_sync_configs_company_active";

    public void Configure(EntityTypeBuilder<EmailSyncConfig> builder)
    {
        builder.ToTable("email_sync_configs", tableBuilder =>
        {
            tableBuilder.HasCheckConstraint("ck_email_sync_configs_port", "port BETWEEN 1 AND 65535");
            tableBuilder.HasCheckConstraint(
                "ck_email_sync_configs_interval_minutes",
                $"interval_minutes BETWEEN {EmailSyncConfig.MinIntervalMinutes} AND {EmailSyncConfig.MaxIntervalMinutes}");
            tableBuilder.HasCheckConstraint(
                "ck_email_sync_configs_password_key",
                "(password_ciphertext IS NULL) = (password_key_id IS NULL)");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id)
            .HasDefaultValueSql("gen_random_uuid()");

        builder.Property(x => x.CompanyId)
            .IsRequired();

        builder.Property(x => x.Host)
            .HasMaxLength(EmailSyncConfig.HostMaxLength)
            .IsRequired();

        builder.Property(x => x.Port)
            .HasDefaultValue(EmailSyncConfig.DefaultPort)
            .IsRequired();

        builder.Property(x => x.Username)
            .HasMaxLength(EmailSyncConfig.UsernameMaxLength)
            .IsRequired();

        builder.Property(x => x.PasswordCiphertext);

        builder.Property(x => x.PasswordKeyId)
            .HasMaxLength(EmailSyncConfig.KeyIdMaxLength);

        builder.Property(x => x.Folder)
            .HasMaxLength(EmailSyncConfig.FolderMaxLength)
            .HasDefaultValue(EmailSyncConfig.DefaultFolder)
            .IsRequired();

        builder.Property(x => x.SyncFromDate)
            .HasColumnType("date")
            .IsRequired();

        builder.Property(x => x.IntervalMinutes)
            .HasDefaultValue(EmailSyncConfig.DefaultIntervalMinutes)
            .IsRequired();

        builder.Property(x => x.IsEnabled)
            .HasDefaultValue(false)
            .IsRequired();

        builder.HasIndex(x => x.CompanyId)
            .IsUnique()
            .HasDatabaseName(ActiveUniqueIndexName)
            .HasFilter("deleted = FALSE");

        builder.HasOne(x => x.Company)
            .WithMany()
            .HasForeignKey(x => x.CompanyId)
            .OnDelete(DeleteBehavior.ClientNoAction);
    }
}
