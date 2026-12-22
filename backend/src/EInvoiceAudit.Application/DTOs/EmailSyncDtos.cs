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

public sealed record EmailSyncRunStartedDto(Guid LogId, string Status);

public sealed record EmailSyncStatusDto(
    bool Configured,
    bool IsEnabled,
    bool SchedulerEnabled,
    int IntervalMinutes,
    string? Mailbox,
    string? BlockedReason,
    EmailSyncLogDto? LastRun);

public sealed record EmailSyncLogDto(
    Guid Id,
    string Trigger,
    string Status,
    DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt,
    int MessagesScanned,
    int FilesImported,
    int FilesDuplicate,
    int FilesRejected,
    int FilesIgnored,
    int MessagesFailed,
    int MessagesWithoutAttachments,
    string? ErrorCode,
    string? RequestedByName);

public sealed record EmailSyncLogListQuery(int Page = 1, int PageSize = 20);

public sealed record EmailSyncLogListResponse(
    IReadOnlyList<EmailSyncLogDto> Items,
    int TotalCount,
    int Page,
    int PageSize);

public sealed record EmailSyncFileResultDto(string FileName, string Outcome, string? ErrorCode, Guid? InvoiceId);

public sealed record EmailSyncMessageDto(
    Guid Id,
    long Uid,
    string? Sender,
    string? Subject,
    DateTimeOffset? SentAt,
    long SizeBytes,
    string Status,
    int Attempts,
    string? ErrorCode,
    int FilesImported,
    int FilesDuplicate,
    int FilesRejected,
    int FilesIgnored,
    IReadOnlyList<EmailSyncFileResultDto> Files);

public sealed record EmailSyncLogDetailDto(EmailSyncLogDto Log, IReadOnlyList<EmailSyncMessageDto> Messages);
