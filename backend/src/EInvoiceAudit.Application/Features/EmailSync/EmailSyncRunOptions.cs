namespace EInvoiceAudit.Application.Features.EmailSync;

public sealed class EmailSyncRunOptions
{
    public bool SchedulerEnabled { get; set; }
    public int MaxMessagesPerRun { get; set; } = 200;
    public long MaxMessageBytes { get; set; } = 25L * 1024 * 1024;
    public int MaxAttempts { get; set; } = 3;
}
