using EInvoiceAudit.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EInvoiceAudit.Infrastructure.Persistence.Configurations;

public sealed class ReconciliationSessionConfiguration : IEntityTypeConfiguration<ReconciliationSession>
{
    public void Configure(EntityTypeBuilder<ReconciliationSession> builder)
    {
        builder.ToTable("reconciliation_sessions", tableBuilder =>
        {
            tableBuilder.HasCheckConstraint(
                "ck_reconciliation_sessions_source_format",
                "source_format IN ('GDT_EXCEL', 'GDT_ZIP_XML')");

            tableBuilder.HasCheckConstraint(
                "ck_reconciliation_sessions_direction",
                "direction IN ('INPUT', 'OUTPUT')");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id)
            .HasDefaultValueSql("gen_random_uuid()");

        builder.Property(x => x.CompanyId)
            .IsRequired();

        builder.Property(x => x.SourceFormat)
            .HasConversion<string>()
            .HasMaxLength(20)
            .IsRequired();

        builder.Property(x => x.Direction)
            .HasConversion<string>()
            .HasMaxLength(10)
            .IsRequired();

        builder.Property(x => x.PeriodFrom)
            .HasColumnType("date")
            .IsRequired();

        builder.Property(x => x.PeriodTo)
            .HasColumnType("date")
            .IsRequired();

        builder.Property(x => x.SummaryJson)
            .HasColumnType("jsonb")
            .IsRequired();

        builder.Property(x => x.DetailsJson)
            .HasColumnType("jsonb")
            .IsRequired();

        builder.Property(x => x.CreatedBy)
            .IsRequired();

        builder.Property(x => x.CreatedAt)
            .HasColumnType("timestamptz")
            .HasDefaultValueSql("NOW()")
            .IsRequired();

        builder.HasOne(x => x.Company)
            .WithMany(c => c.ReconciliationSessions)
            .HasForeignKey(x => x.CompanyId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.CreatedByUser)
            .WithMany()
            .HasForeignKey(x => x.CreatedBy)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
