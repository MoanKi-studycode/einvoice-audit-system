using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace EInvoiceAudit.Application.Features.EmailSync;

public sealed class EmailSyncRunStarter
{
    public static readonly TimeSpan QueuedStaleAfter = TimeSpan.FromMinutes(5);

    private readonly IEmailSyncLock _lock;
    private readonly TimeProvider _timeProvider;

    public EmailSyncRunStarter(IEmailSyncLock syncLock, TimeProvider timeProvider)
    {
        _lock = syncLock;
        _timeProvider = timeProvider;
    }

    public async Task<EmailSyncLog?> TryQueueAsync(
        IAppDbContext db,
        EmailSyncConfig config,
        EmailSyncTrigger trigger,
        CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        var open = await db.EmailSyncLogs
            .AsNoTracking()
            .Where(l => l.ConfigId == config.Id && (l.Status == EmailSyncRunStatus.QUEUED || l.Status == EmailSyncRunStatus.RUNNING))
            .ToListAsync(cancellationToken);

        foreach (var log in open)
        {
            if (log.Status == EmailSyncRunStatus.QUEUED && log.StartedAt > now - QueuedStaleAfter)
            {
                return null;
            }

            if (log.Status == EmailSyncRunStatus.RUNNING)
            {
                var probe = await _lock.TryAcquireAsync(config.Id, cancellationToken);
                if (probe is null)
                {
                    return null;
                }

                await using (probe)
                {
                    await MarkInterruptedAsync(db, log.Id, EmailSyncRunStatus.RUNNING, now, cancellationToken);
                }
            }
            else
            {
                await MarkInterruptedAsync(db, log.Id, EmailSyncRunStatus.QUEUED, now, cancellationToken);
            }
        }

        var created = new EmailSyncLog
        {
            CompanyId = config.CompanyId,
            ConfigId = config.Id,
            Trigger = trigger,
            Status = EmailSyncRunStatus.QUEUED,
            StartedAt = now
        };
        db.EmailSyncLogs.Add(created);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            db.ClearTracking();
            return null;
        }

        return created;
    }

    public async Task<int> RecoverInterruptedRunsAsync(IAppDbContext db, CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        var running = await db.EmailSyncLogs
            .AsNoTracking()
            .Where(l => l.Status == EmailSyncRunStatus.RUNNING)
            .ToListAsync(cancellationToken);
        var recovered = 0;
        foreach (var log in running)
        {
            var probe = await _lock.TryAcquireAsync(log.ConfigId, cancellationToken);
            if (probe is null)
            {
                continue;
            }

            await using (probe)
            {
                recovered += await MarkInterruptedAsync(db, log.Id, EmailSyncRunStatus.RUNNING, now, cancellationToken);
            }
        }

        return recovered;
    }

    private static async Task<int> MarkInterruptedAsync(
        IAppDbContext db,
        Guid logId,
        EmailSyncRunStatus expected,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var log = await db.EmailSyncLogs.FirstOrDefaultAsync(l => l.Id == logId, cancellationToken);
        if (log is null || log.Status != expected)
        {
            return 0;
        }

        log.Status = EmailSyncRunStatus.INTERRUPTED;
        log.FinishedAt = now;
        log.ErrorCode = EmailSyncErrorCodes.InterruptedErrorCode;
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return 1;
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ClearTracking();
            return 0;
        }
    }
}
