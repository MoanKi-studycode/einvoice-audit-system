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

public interface IImapMailboxClient
{
    Task<ImapConnectionTestResult> TestConnectionAsync(ImapConnectionSettings settings, CancellationToken cancellationToken = default);
}
