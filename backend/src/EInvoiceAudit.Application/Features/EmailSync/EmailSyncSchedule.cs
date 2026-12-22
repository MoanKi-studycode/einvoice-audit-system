using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Application.Features.EmailSync;

public static class EmailSyncSchedule
{
    public const int MaxBackoffExponent = 4;

    public static bool IsPausedAfterAuthFailure(EmailSyncConfig config, IReadOnlyList<EmailSyncLog> recentLogsNewestFirst)
    {
        var lastFinished = recentLogsNewestFirst.FirstOrDefault(l => l.Status is not (EmailSyncRunStatus.QUEUED or EmailSyncRunStatus.RUNNING));
        return lastFinished is { ErrorCode: EmailSyncErrorCodes.ImapAuthFailedErrorCode }
            && lastFinished.StartedAt >= (config.UpdatedDate ?? config.CreatedDate);
    }

    public static DateTimeOffset? NextRunAt(EmailSyncConfig config, IReadOnlyList<EmailSyncLog> recentLogsNewestFirst)
    {
        if (!config.IsEnabled || string.IsNullOrEmpty(config.PasswordCiphertext) || IsPausedAfterAuthFailure(config, recentLogsNewestFirst))
        {
            return null;
        }

        if (recentLogsNewestFirst.Any(l => l.Status is EmailSyncRunStatus.QUEUED or EmailSyncRunStatus.RUNNING))
        {
            return null;
        }

        var last = recentLogsNewestFirst.FirstOrDefault();
        if (last is null)
        {
            return config.UpdatedDate ?? config.CreatedDate;
        }

        var failures = recentLogsNewestFirst.TakeWhile(l => l.Status is EmailSyncRunStatus.FAILED or EmailSyncRunStatus.INTERRUPTED).Count();
        var delay = TimeSpan.FromMinutes(config.IntervalMinutes * Math.Pow(2, Math.Min(failures, MaxBackoffExponent)));
        return last.StartedAt + delay;
    }

    public static bool IsDue(EmailSyncConfig config, IReadOnlyList<EmailSyncLog> recentLogsNewestFirst, DateTimeOffset now) =>
        NextRunAt(config, recentLogsNewestFirst) is { } next && next <= now;
}
