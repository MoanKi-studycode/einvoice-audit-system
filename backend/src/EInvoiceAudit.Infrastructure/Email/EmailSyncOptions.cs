namespace EInvoiceAudit.Infrastructure.Email;

public sealed class EmailSyncOptions
{
    public bool AllowPrivateHosts { get; set; }
    public string? ExtraCaPath { get; set; }
    public int ConnectTimeoutSeconds { get; set; } = 15;
    public int OperationTimeoutSeconds { get; set; } = 60;
    public int MaxMimeDepth { get; set; } = 10;
    public int MaxAttachmentsPerMessage { get; set; } = 50;
}
