using EInvoiceAudit.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace EInvoiceAudit.Application.Common.Interfaces;

public interface IAppDbContext
{
    DbSet<Company> Companies { get; }
    DbSet<User> Users { get; }
    DbSet<Invoice> Invoices { get; }
    DbSet<InvoiceItem> InvoiceItems { get; }
    DbSet<InvoiceFile> InvoiceFiles { get; }
    DbSet<AuditCheck> AuditChecks { get; }
    DbSet<InvoicePaymentConfirmation> InvoicePaymentConfirmations { get; }
    DbSet<PartnerTaxCache> PartnerTaxCaches { get; }
    DbSet<ReconciliationSession> ReconciliationSessions { get; }
    DbSet<AuditLog> AuditLogs { get; }
    DbSet<RevokedRefreshToken> RevokedRefreshTokens { get; }
    DbSet<EmailSyncConfig> EmailSyncConfigs { get; }
    DbSet<EmailSyncLog> EmailSyncLogs { get; }
    DbSet<EmailSyncMessage> EmailSyncMessages { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

    void ClearTracking();

    Task<TResult> ExecuteInTransactionAsync<TResult>(
        Func<CancellationToken, Task<TResult>> operation,
        CancellationToken cancellationToken = default);
}
