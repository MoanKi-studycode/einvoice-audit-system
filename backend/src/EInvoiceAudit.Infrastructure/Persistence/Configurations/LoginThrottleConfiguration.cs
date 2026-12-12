using EInvoiceAudit.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EInvoiceAudit.Infrastructure.Persistence.Configurations;

public sealed class LoginThrottleConfiguration : IEntityTypeConfiguration<LoginThrottle>
{
    public void Configure(EntityTypeBuilder<LoginThrottle> builder)
    {
        builder.ToTable("login_throttles", tableBuilder =>
        {
            tableBuilder.HasCheckConstraint("ck_login_throttles_failure_count", "failure_count >= 0");
        });

        builder.HasKey(x => x.ThrottleKey);

        builder.Property(x => x.ThrottleKey)
            .HasMaxLength(80)
            .IsRequired();

        builder.Property(x => x.FailureCount)
            .IsRequired();

        builder.Property(x => x.WindowStartedAt)
            .HasColumnType("timestamptz")
            .IsRequired();

        builder.Property(x => x.LockedUntil)
            .HasColumnType("timestamptz");

        builder.Property(x => x.UpdatedAt)
            .HasColumnType("timestamptz")
            .IsRequired();

        builder.HasIndex(x => x.UpdatedAt)
            .HasDatabaseName("ix_login_throttles_updated_at");
    }
}
