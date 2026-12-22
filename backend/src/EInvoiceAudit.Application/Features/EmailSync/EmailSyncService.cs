using System.Text.Json;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace EInvoiceAudit.Application.Features.EmailSync;

public sealed class EmailSyncService : IEmailSyncService
{
    public const int MaxPageSize = 100;
    public const string BlockedNotConfigured = "NOT_CONFIGURED";
    public const string BlockedCredentialStore = "CREDENTIAL_KEY_NOT_READY";
    public const string BlockedPasswordReentry = "PASSWORD_REENTRY_REQUIRED";
    public const string BlockedAuthFailed = "PAUSED_AFTER_AUTH_FAILURE";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IAppDbContext _dbContext;
    private readonly ICurrentUser _currentUser;
    private readonly ISecretProtector _protector;
    private readonly IEmailSyncQueue _queue;
    private readonly EmailSyncRunStarter _starter;
    private readonly EmailSyncRunOptions _options;
    private readonly IAuditLogService _auditLogService;

    public EmailSyncService(
        IAppDbContext dbContext,
        ICurrentUser currentUser,
        ISecretProtector protector,
        IEmailSyncQueue queue,
        EmailSyncRunStarter starter,
        EmailSyncRunOptions options,
        IAuditLogService auditLogService)
    {
        _dbContext = dbContext;
        _currentUser = currentUser;
        _protector = protector;
        _queue = queue;
        _starter = starter;
        _options = options;
        _auditLogService = auditLogService;
    }

    public async Task<EmailSyncRunStartedDto> StartManualRunAsync(CancellationToken cancellationToken = default)
    {
        var (companyId, userId) = RequireAuthenticatedContext();
        var config = await _dbContext.EmailSyncConfigs
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.CompanyId == companyId, cancellationToken)
            ?? throw new NotFoundException("Email sync is not configured.", EmailSyncErrorCodes.NotConfiguredErrorCode);

        if (_protector.State != SecretProtectorState.READY)
        {
            throw new DomainException(
                EmailSyncErrorCodes.CredentialKeyNotConfiguredErrorCode,
                "EMAIL_CREDENTIAL_KEY is missing or invalid, so the mailbox cannot be opened.",
                statusCode: 503);
        }

        if (!EmailSyncCredentials.TryReadPassword(_protector, config, out _))
        {
            throw new DomainException(
                EmailSyncErrorCodes.PasswordReentryRequiredErrorCode,
                "The stored mailbox password can no longer be decrypted. An administrator must enter it again.",
                statusCode: 409);
        }

        var log = await _starter.TryQueueAsync(_dbContext, config, EmailSyncTrigger.MANUAL, cancellationToken)
            ?? throw new DomainException(
                EmailSyncErrorCodes.AlreadyRunningErrorCode,
                "Another email sync of this mailbox is queued or running.",
                statusCode: 409);

        await _auditLogService.WriteAsync(
            companyId,
            userId,
            "EMAIL_SYNC",
            "EmailSyncLog",
            log.Id.ToString(),
            new { source = "EMAIL_SYNC", trigger = "MANUAL", status = "QUEUED" },
            _currentUser.IpAddress,
            cancellationToken);

        _queue.Enqueue(log.Id);
        return new EmailSyncRunStartedDto(log.Id, log.Status.ToString());
    }

    public async Task<EmailSyncStatusDto> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var (companyId, _) = RequireAuthenticatedContext();
        var config = await _dbContext.EmailSyncConfigs
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.CompanyId == companyId, cancellationToken);
        if (config is null)
        {
            return new EmailSyncStatusDto(false, false, _options.SchedulerEnabled, EmailSyncConfig.DefaultIntervalMinutes, null, BlockedNotConfigured, null);
        }

        var recent = await _dbContext.EmailSyncLogs
            .AsNoTracking()
            .Where(l => l.ConfigId == config.Id)
            .OrderByDescending(l => l.StartedAt)
            .Take(10)
            .ToListAsync(cancellationToken);
        string? blocked = _protector.State != SecretProtectorState.READY
            ? BlockedCredentialStore
            : !EmailSyncCredentials.TryReadPassword(_protector, config, out _)
                ? BlockedPasswordReentry
                : EmailSyncSchedule.IsPausedAfterAuthFailure(config, recent)
                    ? BlockedAuthFailed
                    : null;
        var names = await RequesterNamesAsync(recent.Take(1), cancellationToken);

        return new EmailSyncStatusDto(
            Configured: true,
            IsEnabled: config.IsEnabled,
            SchedulerEnabled: _options.SchedulerEnabled,
            IntervalMinutes: config.IntervalMinutes,
            Mailbox: $"{config.Username} ({config.Host}/{config.Folder})",
            BlockedReason: blocked,
            LastRun: recent.Count == 0 ? null : Map(recent[0], names));
    }

    public async Task<EmailSyncLogListResponse> ListLogsAsync(EmailSyncLogListQuery query, CancellationToken cancellationToken = default)
    {
        var (companyId, _) = RequireAuthenticatedContext();
        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, MaxPageSize);
        var baseQuery = _dbContext.EmailSyncLogs.AsNoTracking().Where(l => l.CompanyId == companyId);
        var total = await baseQuery.CountAsync(cancellationToken);
        var logs = await baseQuery
            .OrderByDescending(l => l.StartedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);
        var names = await RequesterNamesAsync(logs, cancellationToken);
        return new EmailSyncLogListResponse(logs.Select(l => Map(l, names)).ToList(), total, page, pageSize);
    }

    public async Task<EmailSyncLogDetailDto> GetLogAsync(Guid logId, CancellationToken cancellationToken = default)
    {
        var (companyId, _) = RequireAuthenticatedContext();
        var log = await _dbContext.EmailSyncLogs
            .AsNoTracking()
            .FirstOrDefaultAsync(l => l.Id == logId && l.CompanyId == companyId, cancellationToken)
            ?? throw new NotFoundException("Email sync run was not found.", EmailSyncErrorCodes.LogNotFoundErrorCode);
        var messages = await _dbContext.EmailSyncMessages
            .AsNoTracking()
            .Where(m => m.LogId == log.Id && m.CompanyId == companyId)
            .OrderBy(m => m.Uid)
            .ToListAsync(cancellationToken);
        var names = await RequesterNamesAsync(new[] { log }, cancellationToken);
        return new EmailSyncLogDetailDto(Map(log, names), messages.Select(MapMessage).ToList());
    }

    private async Task<Dictionary<Guid, string>> RequesterNamesAsync(IEnumerable<EmailSyncLog> logs, CancellationToken cancellationToken)
    {
        var ids = logs.Where(l => l.CreatedUser.HasValue).Select(l => l.CreatedUser!.Value).Distinct().ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }

        return await _dbContext.Users
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(u => ids.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.FullName, cancellationToken);
    }

    private static EmailSyncLogDto Map(EmailSyncLog log, IReadOnlyDictionary<Guid, string> names) => new(
        log.Id,
        log.Trigger.ToString(),
        log.Status.ToString(),
        log.StartedAt,
        log.FinishedAt,
        log.MessagesScanned,
        log.FilesImported,
        log.FilesDuplicate,
        log.FilesRejected,
        log.FilesIgnored,
        log.MessagesFailed,
        log.MessagesWithoutAttachments,
        log.ErrorCode,
        log.CreatedUser is { } id && names.TryGetValue(id, out var name) ? name : null);

    private static EmailSyncMessageDto MapMessage(EmailSyncMessage message) => new(
        message.Id,
        message.Uid,
        message.Sender,
        message.Subject,
        message.SentAt,
        message.SizeBytes,
        message.Status.ToString(),
        message.Attempts,
        message.ErrorCode,
        message.FilesImported,
        message.FilesDuplicate,
        message.FilesRejected,
        message.FilesIgnored,
        string.IsNullOrEmpty(message.ResultJson)
            ? Array.Empty<EmailSyncFileResultDto>()
            : JsonSerializer.Deserialize<List<EmailSyncFileResultDto>>(message.ResultJson, JsonOptions) ?? new List<EmailSyncFileResultDto>());

    private (Guid CompanyId, Guid UserId) RequireAuthenticatedContext()
    {
        if (!_currentUser.IsAuthenticated || !_currentUser.CompanyId.HasValue || !_currentUser.UserId.HasValue)
        {
            throw new UnauthorizedDomainException("Authenticated user context is required.");
        }

        return (_currentUser.CompanyId.Value, _currentUser.UserId.Value);
    }
}
