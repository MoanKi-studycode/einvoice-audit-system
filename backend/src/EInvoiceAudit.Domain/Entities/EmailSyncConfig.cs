using EInvoiceAudit.Domain.Common;

namespace EInvoiceAudit.Domain.Entities;

public class EmailSyncConfig : AuditableEntity
{
    public const int HostMaxLength = 253;
    public const int UsernameMaxLength = 320;
    public const int PasswordMaxLength = 256;
    public const int FolderMaxLength = 200;
    public const int KeyIdMaxLength = 64;
    public const int DefaultPort = 993;
    public const string DefaultFolder = "INBOX";
    public const int DefaultIntervalMinutes = 30;
    public const int MinIntervalMinutes = 5;
    public const int MaxIntervalMinutes = 1440;

    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CompanyId { get; set; }
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = DefaultPort;
    public string Username { get; set; } = string.Empty;
    public string? PasswordCiphertext { get; set; }
    public string? PasswordKeyId { get; set; }
    public string Folder { get; set; } = DefaultFolder;
    public DateOnly SyncFromDate { get; set; }
    public int IntervalMinutes { get; set; } = DefaultIntervalMinutes;
    public bool IsEnabled { get; set; }

    public Company Company { get; set; } = null!;
}
