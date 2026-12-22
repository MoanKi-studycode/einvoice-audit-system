using System.Linq.Expressions;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Domain.Common;
using EInvoiceAudit.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace EInvoiceAudit.Infrastructure.Persistence;

public class AppDbContext : DbContext, IAppDbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options)
        : base(options)
    {
    }

    public DbSet<Company> Companies => Set<Company>();
    public DbSet<User> Users => Set<User>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<InvoiceItem> InvoiceItems => Set<InvoiceItem>();
    public DbSet<InvoiceFile> InvoiceFiles => Set<InvoiceFile>();
    public DbSet<AuditCheck> AuditChecks => Set<AuditCheck>();
    public DbSet<InvoicePaymentConfirmation> InvoicePaymentConfirmations => Set<InvoicePaymentConfirmation>();
    public DbSet<PartnerTaxCache> PartnerTaxCaches => Set<PartnerTaxCache>();
    public DbSet<ReconciliationSession> ReconciliationSessions => Set<ReconciliationSession>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<RevokedRefreshToken> RevokedRefreshTokens => Set<RevokedRefreshToken>();
    public DbSet<LoginThrottle> LoginThrottles => Set<LoginThrottle>();
    public DbSet<EmailSyncConfig> EmailSyncConfigs => Set<EmailSyncConfig>();
    public DbSet<EmailSyncLog> EmailSyncLogs => Set<EmailSyncLog>();
    public DbSet<EmailSyncMessage> EmailSyncMessages => Set<EmailSyncMessage>();

    public void ClearTracking() => ChangeTracker.Clear();

    public async Task<TResult> ExecuteInTransactionAsync<TResult>(
        Func<CancellationToken, Task<TResult>> operation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);

        if (Database.CurrentTransaction is not null)
        {
            return await operation(cancellationToken);
        }

        var strategy = Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await Database.BeginTransactionAsync(cancellationToken);
            var result = await operation(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return result;
        });
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.HasPostgresExtension("pgcrypto");
        modelBuilder.HasPostgresExtension("pg_trgm");
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
        ConfigureAuditableEntities(modelBuilder);
    }

    private static void ConfigureAuditableEntities(ModelBuilder modelBuilder)
    {
        var auditableTypes = modelBuilder.Model.GetEntityTypes()
            .Where(entityType => typeof(IAuditableEntity).IsAssignableFrom(entityType.ClrType))
            .Select(entityType => entityType.ClrType)
            .ToList();

        foreach (var clrType in auditableTypes)
        {
            var entity = modelBuilder.Entity(clrType);

            entity.Property(nameof(IAuditableEntity.Deleted))
                .HasDefaultValue(false)
                .IsRequired();
            entity.Property(nameof(IAuditableEntity.CreatedDate))
                .HasColumnType("timestamptz")
                .HasDefaultValueSql("NOW()")
                .IsRequired();
            entity.Property(nameof(IAuditableEntity.CreatedUser));
            entity.Property(nameof(IAuditableEntity.UpdatedDate))
                .HasColumnType("timestamptz");
            entity.Property(nameof(IAuditableEntity.UpdatedUser));

            entity.HasQueryFilter(BuildNotDeletedFilter(clrType));
        }
    }

    private static LambdaExpression BuildNotDeletedFilter(Type clrType)
    {
        var parameter = Expression.Parameter(clrType, "entity");
        var deleted = Expression.Property(parameter, nameof(IAuditableEntity.Deleted));
        return Expression.Lambda(Expression.Not(deleted), parameter);
    }
}
