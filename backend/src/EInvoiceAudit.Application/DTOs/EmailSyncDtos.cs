namespace EInvoiceAudit.Application.DTOs;

public sealed record EmailSyncConfigDto(
    bool Configured,
    bool CredentialStoreReady,
    string? CredentialStoreIssue,
    string? Host,
    int Port,
    string? Username,
    bool HasPassword,
    bool PasswordNeedsReentry,
    string Folder,
    DateOnly? SyncFromDate,
    int IntervalMinutes,
    bool IsEnabled,
    DateTimeOffset? UpdatedAt);

public interface IImapConnectionFields
{
    string? Host { get; }
    int? Port { get; }
    string? Username { get; }
    string? Password { get; }
    string? Folder { get; }
}

public sealed record UpdateEmailSyncConfigRequest(
    string? Host,
    int? Port,
    string? Username,
    string? Password,
    string? Folder,
    DateOnly? SyncFromDate,
    int? IntervalMinutes,
    bool IsEnabled) : IImapConnectionFields;

public sealed record TestEmailSyncConnectionRequest(
    string? Host,
    int? Port,
    string? Username,
    string? Password,
    string? Folder) : IImapConnectionFields;

public sealed record EmailSyncConnectionTestResultDto(
    bool Success,
    string? ErrorCode,
    int? MessageCount);
