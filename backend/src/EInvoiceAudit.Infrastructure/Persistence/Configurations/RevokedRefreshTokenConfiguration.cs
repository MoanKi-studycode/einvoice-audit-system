using EInvoiceAudit.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EInvoiceAudit.Infrastructure.Persistence.Configurations;

public sealed class RevokedRefreshTokenConfiguration : IEntityTypeConfiguration<RevokedRefreshToken>
{
    public void Configure(EntityTypeBuilder<RevokedRefreshToken> builder)
    {
        builder.ToTable("revoked_refresh_tokens");

        builder.HasKey(x => x.Jti);

        builder.Property(x => x.Jti)
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(x => x.UserId)
            .IsRequired();

        builder.Property(x => x.ExpiresAt)
            .HasColumnType("timestamptz")
            .IsRequired();

        builder.Property(x => x.RevokedAt)
            .HasColumnType("timestamptz")
            .HasDefaultValueSql("NOW()")
            .IsRequired();

        builder.Property(x => x.ReplacedByJti)
            .HasMaxLength(64);

        builder.Property(x => x.ReplacementIssuedAt)
            .HasColumnType("timestamptz");

        builder.Property(x => x.ReplacementExpiresAt)
            .HasColumnType("timestamptz");

        builder.Property(x => x.ConsumerFingerprint)
            .HasMaxLength(64)
            .IsFixedLength();

        builder.HasIndex(x => x.ExpiresAt)
            .HasDatabaseName("ix_revoked_refresh_tokens_expires_at");
    }
}
