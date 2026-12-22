namespace EInvoiceAudit.Application.Common.Interfaces;

public enum ImapFailure
{
    NONE,
    AUTHENTICATION_FAILED,
    CONNECTION_FAILED,
    CERTIFICATE_INVALID,
    FOLDER_NOT_FOUND,
    HOST_NOT_ALLOWED
}

public sealed record ImapConnectionSettings(string Host, int Port, string Username, string Password, string Folder)
{
    public override string ToString() => $"{Username}@{Host}:{Port}/{Folder}";
}

public sealed record ImapConnectionTestResult(ImapFailure Failure, int? MessageCount)
{
    public bool Succeeded => Failure == ImapFailure.NONE;
}

public sealed record ImapMessageInfo(long Uid, long SizeBytes, string? MessageId, string? Sender, string? Subject, DateTimeOffset? SentAt);

public sealed class ImapSessionException : Exception
{
    public ImapSessionException(ImapFailure failure)
        : base(failure.ToString())
    {
        Failure = failure;
    }

    public ImapFailure Failure { get; }
}

public interface IImapMailboxSession : IAsyncDisposable
{
    long UidValidity { get; }

    Task<IReadOnlyList<ImapMessageInfo>> ListSinceAsync(DateOnly since, CancellationToken cancellationToken = default);

    Task<byte[]> FetchRawAsync(long uid, long maxBytes, CancellationToken cancellationToken = default);
}

public interface IImapMailboxClient
{
    Task<ImapConnectionTestResult> TestConnectionAsync(ImapConnectionSettings settings, CancellationToken cancellationToken = default);

    Task<IImapMailboxSession> OpenSessionAsync(ImapConnectionSettings settings, CancellationToken cancellationToken = default);
}
