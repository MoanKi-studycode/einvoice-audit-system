using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Validation;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Exceptions;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace EInvoiceAudit.Application.Features.EmailSync;

public sealed class EmailSyncConfigService : IEmailSyncConfigService
{
    private const string AuditEntityType = "EmailSyncConfig";

    private readonly IAppDbContext _dbContext;
    private readonly ICurrentUser _currentUser;
    private readonly ISecretProtector _protector;
    private readonly IImapMailboxClient _imapClient;
    private readonly IAuditLogService _auditLogService;
    private readonly IValidator<UpdateEmailSyncConfigRequest> _updateValidator;
    private readonly IValidator<TestEmailSyncConnectionRequest> _testValidator;
    private readonly TimeProvider _timeProvider;

    public EmailSyncConfigService(
        IAppDbContext dbContext,
        ICurrentUser currentUser,
        ISecretProtector protector,
        IImapMailboxClient imapClient,
        IAuditLogService auditLogService,
        IValidator<UpdateEmailSyncConfigRequest> updateValidator,
        IValidator<TestEmailSyncConnectionRequest> testValidator,
        TimeProvider timeProvider)
    {
        _dbContext = dbContext;
        _currentUser = currentUser;
        _protector = protector;
        _imapClient = imapClient;
        _auditLogService = auditLogService;
        _updateValidator = updateValidator;
        _testValidator = testValidator;
        _timeProvider = timeProvider;
    }

    public async Task<EmailSyncConfigDto> GetAsync(CancellationToken cancellationToken = default)
    {
        var (companyId, _) = RequireAuthenticatedContext();
        var config = await _dbContext.EmailSyncConfigs
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.CompanyId == companyId, cancellationToken);
        return Map(config);
    }

    public async Task<EmailSyncConfigDto> UpdateAsync(
        UpdateEmailSyncConfigRequest request,
        CancellationToken cancellationToken = default)
    {
        await ValidationHelper.ValidateAndThrowDomainAsync(_updateValidator, request, cancellationToken);
        var (companyId, actorId) = RequireAuthenticatedContext();

        var config = await _dbContext.EmailSyncConfigs
            .FirstOrDefaultAsync(c => c.CompanyId == companyId, cancellationToken);
        var endpoint = Endpoint.From(request);
        var newPassword = string.IsNullOrEmpty(request.Password) ? null : request.Password;

        if (newPassword is null)
        {
            EnsureStoredPasswordCanBeKept(config, endpoint);
            if (request.IsEnabled)
            {
                EnsureStoredPasswordReadable(config!);
            }
        }
        else
        {
            EnsureCredentialStoreReady();
        }

        if (config is null)
        {
            config = new EmailSyncConfig { CompanyId = companyId };
            _dbContext.EmailSyncConfigs.Add(config);
        }

        if (newPassword is not null)
        {
            var secret = _protector.Protect(newPassword, EmailSyncCredentials.AssociatedData(companyId, config.Id));
            config.PasswordCiphertext = secret.Ciphertext;
            config.PasswordKeyId = secret.KeyId;
        }

        config.Host = endpoint.Host;
        config.Port = endpoint.Port;
        config.Username = endpoint.Username;
        config.Folder = endpoint.Folder;
        config.SyncFromDate = request.SyncFromDate!.Value;
        config.IntervalMinutes = request.IntervalMinutes!.Value;
        config.IsEnabled = request.IsEnabled;
        await _dbContext.SaveChangesAsync(cancellationToken);

        await _auditLogService.WriteAsync(
            companyId,
            actorId,
            "CONFIG_UPDATE",
            AuditEntityType,
            config.Id.ToString(),
            new
            {
                setting = "emailSync",
                operation = "UPDATE",
                host = config.Host,
                port = config.Port,
                username = config.Username,
                folder = config.Folder,
                syncFromDate = config.SyncFromDate,
                intervalMinutes = config.IntervalMinutes,
                isEnabled = config.IsEnabled,
                passwordChanged = newPassword is not null
            },
            _currentUser.IpAddress,
            cancellationToken);

        return Map(config);
    }

    public async Task DeleteAsync(CancellationToken cancellationToken = default)
    {
        var (companyId, actorId) = RequireAuthenticatedContext();
        var config = await _dbContext.EmailSyncConfigs
            .FirstOrDefaultAsync(c => c.CompanyId == companyId, cancellationToken)
            ?? throw new NotFoundException("Email sync is not configured.", EmailSyncErrorCodes.NotConfiguredErrorCode);

        config.IsEnabled = false;
        config.PasswordCiphertext = null;
        config.PasswordKeyId = null;
        config.MarkDeleted();
        await _dbContext.SaveChangesAsync(cancellationToken);

        await _auditLogService.WriteAsync(
            companyId,
            actorId,
            "CONFIG_UPDATE",
            AuditEntityType,
            config.Id.ToString(),
            new { setting = "emailSync", operation = "DELETE", host = config.Host, username = config.Username },
            _currentUser.IpAddress,
            cancellationToken);
    }

    public async Task<EmailSyncConnectionTestResultDto> TestConnectionAsync(
        TestEmailSyncConnectionRequest request,
        CancellationToken cancellationToken = default)
    {
        await ValidationHelper.ValidateAndThrowDomainAsync(_testValidator, request, cancellationToken);
        var (companyId, actorId) = RequireAuthenticatedContext();

        var endpoint = Endpoint.From(request);
        var password = string.IsNullOrEmpty(request.Password) ? null : request.Password;
        Guid? configId = null;
        if (password is null)
        {
            var config = await _dbContext.EmailSyncConfigs
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.CompanyId == companyId, cancellationToken);
            EnsureStoredPasswordCanBeKept(config, endpoint);
            password = EnsureStoredPasswordReadable(config!);
            configId = config!.Id;
        }

        var result = await _imapClient.TestConnectionAsync(
            new ImapConnectionSettings(endpoint.Host, endpoint.Port, endpoint.Username, password, endpoint.Folder),
            cancellationToken);
        var errorCode = EmailSyncErrorCodes.From(result.Failure);

        await _auditLogService.WriteAsync(
            companyId,
            actorId,
            "CONFIG_UPDATE",
            AuditEntityType,
            configId?.ToString(),
            new
            {
                setting = "emailSync",
                operation = "TEST_CONNECTION",
                host = endpoint.Host,
                port = endpoint.Port,
                username = endpoint.Username,
                folder = endpoint.Folder,
                usedStoredPassword = configId.HasValue,
                success = result.Succeeded,
                errorCode
            },
            _currentUser.IpAddress,
            cancellationToken);

        return new EmailSyncConnectionTestResultDto(result.Succeeded, errorCode, result.MessageCount);
    }

    private static void EnsureStoredPasswordCanBeKept(EmailSyncConfig? config, Endpoint endpoint)
    {
        if (config is null || string.IsNullOrEmpty(config.PasswordCiphertext))
        {
            throw new DomainException(
                EmailSyncErrorCodes.PasswordRequiredErrorCode,
                "A mailbox password is required.");
        }

        if (!Endpoint.From(config).SameAccount(endpoint))
        {
            throw new DomainException(
                EmailSyncErrorCodes.PasswordRequiredErrorCode,
                "Changing the host, port or username requires entering the mailbox password again.");
        }
    }

    private string EnsureStoredPasswordReadable(EmailSyncConfig config)
    {
        EnsureCredentialStoreReady();
        if (!EmailSyncCredentials.TryReadPassword(_protector, config, out var password))
        {
            throw new DomainException(
                EmailSyncErrorCodes.PasswordReentryRequiredErrorCode,
                "The stored mailbox password can no longer be decrypted. Enter the password again.",
                statusCode: 409);
        }

        return password;
    }

    private void EnsureCredentialStoreReady()
    {
        if (_protector.State != SecretProtectorState.READY)
        {
            throw new DomainException(
                EmailSyncErrorCodes.CredentialKeyNotConfiguredErrorCode,
                "EMAIL_CREDENTIAL_KEY is missing or invalid, so mailbox passwords cannot be stored.",
                statusCode: 503);
        }
    }

    private EmailSyncConfigDto Map(EmailSyncConfig? config)
    {
        var ready = _protector.State == SecretProtectorState.READY;
        var issue = ready ? null : _protector.State.ToString();
        if (config is null)
        {
            return new EmailSyncConfigDto(
                Configured: false,
                CredentialStoreReady: ready,
                CredentialStoreIssue: issue,
                Host: null,
                Port: EmailSyncConfig.DefaultPort,
                Username: null,
                HasPassword: false,
                PasswordNeedsReentry: false,
                Folder: EmailSyncConfig.DefaultFolder,
                SyncFromDate: DateOnly.FromDateTime(_timeProvider.GetUtcNow().UtcDateTime),
                IntervalMinutes: EmailSyncConfig.DefaultIntervalMinutes,
                IsEnabled: false,
                UpdatedAt: null);
        }

        var hasPassword = !string.IsNullOrEmpty(config.PasswordCiphertext);
        return new EmailSyncConfigDto(
            Configured: true,
            CredentialStoreReady: ready,
            CredentialStoreIssue: issue,
            Host: config.Host,
            Port: config.Port,
            Username: config.Username,
            HasPassword: hasPassword,
            PasswordNeedsReentry: hasPassword && !EmailSyncCredentials.TryReadPassword(_protector, config, out _),
            Folder: config.Folder,
            SyncFromDate: config.SyncFromDate,
            IntervalMinutes: config.IntervalMinutes,
            IsEnabled: config.IsEnabled,
            UpdatedAt: config.UpdatedDate ?? config.CreatedDate);
    }

    private (Guid CompanyId, Guid UserId) RequireAuthenticatedContext()
    {
        if (!_currentUser.IsAuthenticated || !_currentUser.CompanyId.HasValue || !_currentUser.UserId.HasValue)
        {
            throw new UnauthorizedDomainException("Authenticated user context is required.");
        }

        return (_currentUser.CompanyId.Value, _currentUser.UserId.Value);
    }

    private sealed record Endpoint(string Host, int Port, string Username, string Folder)
    {
        public static Endpoint From(IImapConnectionFields fields) => new(
            fields.Host!.Trim().TrimEnd('.').ToLowerInvariant(),
            fields.Port!.Value,
            fields.Username!.Trim(),
            string.IsNullOrWhiteSpace(fields.Folder) ? EmailSyncConfig.DefaultFolder : fields.Folder.Trim());

        public static Endpoint From(EmailSyncConfig config) => new(config.Host, config.Port, config.Username, config.Folder);

        public bool SameAccount(Endpoint other) =>
            string.Equals(Host, other.Host, StringComparison.OrdinalIgnoreCase)
            && Port == other.Port
            && string.Equals(Username, other.Username, StringComparison.Ordinal);
    }
}
