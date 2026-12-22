using System.Text.Json;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Security;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Application.Features.Upload;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace EInvoiceAudit.Application.Features.EmailSync;

public sealed class EmailSyncRunner
{
    public const string ImportedOutcome = "IMPORTED";
    public const string DuplicateOutcome = "DUPLICATE";
    public const string RejectedOutcome = "REJECTED";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IServiceScopeFactory _scopes;
    private readonly ISecretProtector _protector;
    private readonly IImapMailboxClient _imapClient;
    private readonly IEmailAttachmentExtractor _extractor;
    private readonly IEmailSyncLock _lock;
    private readonly EmailSyncRunOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<EmailSyncRunner> _logger;

    public EmailSyncRunner(
        IServiceScopeFactory scopes,
        ISecretProtector protector,
        IImapMailboxClient imapClient,
        IEmailAttachmentExtractor extractor,
        IEmailSyncLock syncLock,
        EmailSyncRunOptions options,
        TimeProvider timeProvider,
        ILogger<EmailSyncRunner> logger)
    {
        _scopes = scopes;
        _protector = protector;
        _imapClient = imapClient;
        _extractor = extractor;
        _lock = syncLock;
        _options = options;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task RunAsync(Guid logId, CancellationToken cancellationToken)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var log = await db.EmailSyncLogs.FirstOrDefaultAsync(l => l.Id == logId, cancellationToken);
        if (log is null || log.Status != EmailSyncRunStatus.QUEUED)
        {
            return;
        }

        var runLock = await _lock.TryAcquireAsync(log.ConfigId, cancellationToken);
        if (runLock is null)
        {
            await FinishAsync(db, log, EmailSyncRunStatus.FAILED, EmailSyncErrorCodes.AlreadyRunningErrorCode, null);
            return;
        }

        await using (runLock)
        {
            try
            {
                log.Status = EmailSyncRunStatus.RUNNING;
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                return;
            }

            try
            {
                await RunLockedAsync(db, log, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                await FinishAsync(db, log, EmailSyncRunStatus.INTERRUPTED, EmailSyncErrorCodes.InterruptedErrorCode, null);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Email sync run {LogId} failed unexpectedly.", log.Id);
                await FinishAsync(db, log, EmailSyncRunStatus.FAILED, EmailSyncErrorCodes.ImportFailedErrorCode, null);
            }
        }
    }

    private async Task RunLockedAsync(IAppDbContext db, EmailSyncLog log, CancellationToken cancellationToken)
    {
        var config = await db.EmailSyncConfigs.FirstOrDefaultAsync(c => c.Id == log.ConfigId, cancellationToken);
        if (config is null)
        {
            await FinishAsync(db, log, EmailSyncRunStatus.FAILED, EmailSyncErrorCodes.NotConfiguredErrorCode, null);
            return;
        }

        if (!EmailSyncCredentials.TryReadPassword(_protector, config, out var password))
        {
            var code = _protector.State == SecretProtectorState.READY
                ? EmailSyncErrorCodes.PasswordReentryRequiredErrorCode
                : EmailSyncErrorCodes.CredentialKeyNotConfiguredErrorCode;
            await FinishAsync(db, log, EmailSyncRunStatus.FAILED, code, null);
            return;
        }

        var systemUser = await EmailSyncSystemAccount.EnsureAsync(db, config.CompanyId, cancellationToken);
        var settings = new ImapConnectionSettings(config.Host, config.Port, config.Username, password, config.Folder);

        IImapMailboxSession session;
        try
        {
            session = await _imapClient.OpenSessionAsync(settings, cancellationToken);
        }
        catch (ImapSessionException ex)
        {
            await FinishAsync(db, log, EmailSyncRunStatus.FAILED, EmailSyncErrorCodes.From(ex.Failure), systemUser);
            return;
        }

        string? runError = null;
        await using (session)
        {
            try
            {
                var messages = await session.ListSinceAsync(config.SyncFromDate, cancellationToken);
                var known = await db.EmailSyncMessages
                    .Where(m => m.ConfigId == config.Id && m.Folder == config.Folder && m.UidValidity == session.UidValidity)
                    .ToDictionaryAsync(m => m.Uid, cancellationToken);
                var pending = messages
                    .Where(m => !known.TryGetValue(m.Uid, out var seen)
                                || (seen.Status == EmailSyncMessageStatus.FAILED && seen.Attempts < _options.MaxAttempts))
                    .OrderBy(m => m.Uid)
                    .Take(Math.Max(1, _options.MaxMessagesPerRun))
                    .ToList();

                foreach (var info in pending)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var outcome = info.SizeBytes > _options.MaxMessageBytes
                        ? MessageOutcome.Failed(EmailSyncMessageStatus.TOO_LARGE, EmailSyncErrorCodes.MessageTooLargeErrorCode)
                        : await ImportMessageAsync(session, info, config, systemUser, cancellationToken);

                    var record = known.GetValueOrDefault(info.Uid);
                    if (record is null)
                    {
                        record = new EmailSyncMessage
                        {
                            CompanyId = config.CompanyId,
                            ConfigId = config.Id,
                            Folder = config.Folder,
                            UidValidity = session.UidValidity,
                            Uid = info.Uid
                        };
                        db.EmailSyncMessages.Add(record);
                        known[info.Uid] = record;
                    }

                    Apply(record, log, info, outcome);
                    await db.SaveChangesAsync(cancellationToken);
                    await WriteMessageAuditAsync(log, record, systemUser, cancellationToken);
                }
            }
            catch (ImapSessionException ex)
            {
                runError = EmailSyncErrorCodes.From(ex.Failure);
            }
        }

        var status = runError is not null
            ? EmailSyncRunStatus.FAILED
            : log.MessagesFailed > 0 || log.FilesRejected > 0
                ? EmailSyncRunStatus.PARTIAL
                : EmailSyncRunStatus.SUCCEEDED;
        await FinishAsync(db, log, status, runError, systemUser);
    }

    private async Task<MessageOutcome> ImportMessageAsync(
        IImapMailboxSession session,
        ImapMessageInfo info,
        EmailSyncConfig config,
        User systemUser,
        CancellationToken cancellationToken)
    {
        byte[] raw;
        try
        {
            raw = await session.FetchRawAsync(info.Uid, _options.MaxMessageBytes, cancellationToken);
        }
        catch (InvalidDataException)
        {
            return MessageOutcome.Failed(EmailSyncMessageStatus.TOO_LARGE, EmailSyncErrorCodes.MessageTooLargeErrorCode);
        }

        EmailAttachments attachments;
        try
        {
            attachments = _extractor.Extract(raw);
        }
        catch (FormatException)
        {
            return MessageOutcome.Failed(EmailSyncMessageStatus.REJECTED, EmailSyncErrorCodes.MessageUnreadableErrorCode);
        }

        if (attachments.RejectionCode is not null)
        {
            return MessageOutcome.Failed(EmailSyncMessageStatus.REJECTED, attachments.RejectionCode) with { Ignored = attachments.IgnoredCount };
        }

        if (attachments.Files.Count == 0)
        {
            return new MessageOutcome(EmailSyncMessageStatus.NO_ATTACHMENTS, null, Array.Empty<EmailSyncFileResultDto>(), attachments.IgnoredCount);
        }

        using var importScope = _scopes.CreateScope();
        importScope.ServiceProvider.GetRequiredService<CurrentUserOverride>()
            .Use(new SystemCurrentUser(systemUser.Id, config.CompanyId, systemUser.Email));
        var upload = importScope.ServiceProvider.GetRequiredService<IInvoiceUploadService>();

        try
        {
            var response = await upload.UploadBatchAsync(attachments.Files, InvoiceDirection.INPUT, cancellationToken);
            var files = response.Processed.Select(p => new EmailSyncFileResultDto(p.Filename, ImportedOutcome, null, p.InvoiceId))
                .Concat(response.SkippedDuplicates.Select(d => new EmailSyncFileResultDto(d.Filename, DuplicateOutcome, d.Outcome, d.InvoiceId)))
                .Concat(response.Rejected.Select(r => new EmailSyncFileResultDto(r.Filename, RejectedOutcome, r.ErrorCode, null)))
                .ToList();

            if (response.Rejected.Any(r => r.ErrorCode == InvoiceUploadService.FileProcessingFailedErrorCode))
            {
                return new MessageOutcome(EmailSyncMessageStatus.FAILED, EmailSyncErrorCodes.ImportFailedErrorCode, files, attachments.IgnoredCount);
            }

            var status = response.Processed.Count > 0
                ? EmailSyncMessageStatus.IMPORTED
                : response.Rejected.Count > 0
                    ? EmailSyncMessageStatus.REJECTED
                    : EmailSyncMessageStatus.DUPLICATE;
            return new MessageOutcome(status, response.Rejected.FirstOrDefault()?.ErrorCode, files, attachments.IgnoredCount);
        }
        catch (DuplicateInvoiceException ex)
        {
            return ForAllFiles(EmailSyncMessageStatus.DUPLICATE, DuplicateOutcome, ex.ErrorCode, attachments);
        }
        catch (DomainException ex) when (ex.StatusCode < 500)
        {
            return ForAllFiles(EmailSyncMessageStatus.REJECTED, RejectedOutcome, ex.ErrorCode, attachments);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Importing email UID {Uid} failed; it will be retried.", info.Uid);
            return ForAllFiles(EmailSyncMessageStatus.FAILED, RejectedOutcome, EmailSyncErrorCodes.ImportFailedErrorCode, attachments);
        }
    }

    private static MessageOutcome ForAllFiles(EmailSyncMessageStatus status, string outcome, string errorCode, EmailAttachments attachments) =>
        new(status, errorCode, attachments.Files.Select(f => new EmailSyncFileResultDto(f.FileName, outcome, errorCode, null)).ToList(), attachments.IgnoredCount);

    private static void Apply(EmailSyncMessage record, EmailSyncLog log, ImapMessageInfo info, MessageOutcome outcome)
    {
        record.LogId = log.Id;
        record.MessageId = EmailText.Clean(info.MessageId, EmailSyncMessage.MessageIdMaxLength);
        record.Sender = EmailText.Clean(info.Sender, EmailSyncMessage.SenderMaxLength);
        record.Subject = EmailText.Clean(info.Subject, EmailSyncMessage.SubjectMaxLength);
        record.SentAt = info.SentAt?.ToUniversalTime();
        record.SizeBytes = info.SizeBytes;
        record.Status = outcome.Status;
        record.ErrorCode = outcome.ErrorCode;
        record.Attempts++;
        record.FilesImported = outcome.Files.Count(f => f.Outcome == ImportedOutcome);
        record.FilesDuplicate = outcome.Files.Count(f => f.Outcome == DuplicateOutcome);
        record.FilesRejected = outcome.Status == EmailSyncMessageStatus.FAILED ? 0 : outcome.Files.Count(f => f.Outcome == RejectedOutcome);
        record.FilesIgnored = outcome.Ignored;
        record.ResultJson = outcome.Files.Count == 0 ? null : JsonSerializer.Serialize(outcome.Files, JsonOptions);

        log.MessagesScanned++;
        log.FilesImported += record.FilesImported;
        log.FilesDuplicate += record.FilesDuplicate;
        log.FilesRejected += record.FilesRejected;
        log.FilesIgnored += record.FilesIgnored;
        if (outcome.Status == EmailSyncMessageStatus.NO_ATTACHMENTS)
        {
            log.MessagesWithoutAttachments++;
        }

        if (outcome.Status is EmailSyncMessageStatus.FAILED or EmailSyncMessageStatus.TOO_LARGE
            || (outcome.Status == EmailSyncMessageStatus.REJECTED && outcome.Files.Count == 0))
        {
            log.MessagesFailed++;
        }
    }

    private async Task WriteMessageAuditAsync(EmailSyncLog log, EmailSyncMessage record, User systemUser, CancellationToken cancellationToken)
    {
        using var scope = _scopes.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IAuditLogService>().WriteAsync(
            log.CompanyId,
            systemUser.Id,
            "EMAIL_IMPORT",
            "EmailSyncMessage",
            record.Id.ToString(),
            new
            {
                source = "EMAIL_SYNC",
                syncLogId = log.Id,
                uidValidity = record.UidValidity,
                uid = record.Uid,
                messageId = record.MessageId,
                status = record.Status.ToString(),
                errorCode = record.ErrorCode,
                filesImported = record.FilesImported,
                filesDuplicate = record.FilesDuplicate,
                filesRejected = record.FilesRejected,
                filesIgnored = record.FilesIgnored
            },
            null,
            cancellationToken);
    }

    private async Task FinishAsync(IAppDbContext db, EmailSyncLog log, EmailSyncRunStatus status, string? errorCode, User? systemUser)
    {
        log.Status = status;
        log.ErrorCode = errorCode;
        log.FinishedAt = _timeProvider.GetUtcNow();
        try
        {
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Saving the result of email sync run {LogId} failed; retrying with a fresh context.", log.Id);
            db.ClearTracking();
            using var retryScope = _scopes.CreateScope();
            var retryDb = retryScope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var stored = await retryDb.EmailSyncLogs.FirstAsync(l => l.Id == log.Id, CancellationToken.None);
            stored.Status = status;
            stored.ErrorCode = errorCode;
            stored.FinishedAt = log.FinishedAt;
            await retryDb.SaveChangesAsync(CancellationToken.None);
        }

        using var scope = _scopes.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IAuditLogService>().WriteAsync(
            log.CompanyId,
            log.CreatedUser ?? systemUser?.Id,
            "EMAIL_SYNC",
            "EmailSyncLog",
            log.Id.ToString(),
            new
            {
                source = "EMAIL_SYNC",
                trigger = log.Trigger.ToString(),
                status = status.ToString(),
                errorCode,
                messagesScanned = log.MessagesScanned,
                filesImported = log.FilesImported,
                filesDuplicate = log.FilesDuplicate,
                filesRejected = log.FilesRejected,
                filesIgnored = log.FilesIgnored,
                messagesFailed = log.MessagesFailed,
                messagesWithoutAttachments = log.MessagesWithoutAttachments
            },
            null,
            CancellationToken.None);
    }

    private sealed record MessageOutcome(
        EmailSyncMessageStatus Status,
        string? ErrorCode,
        IReadOnlyList<EmailSyncFileResultDto> Files,
        int Ignored)
    {
        public static MessageOutcome Failed(EmailSyncMessageStatus status, string errorCode) =>
            new(status, errorCode, Array.Empty<EmailSyncFileResultDto>(), 0);
    }
}
