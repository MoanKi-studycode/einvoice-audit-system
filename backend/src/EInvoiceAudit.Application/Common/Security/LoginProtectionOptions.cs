namespace EInvoiceAudit.Application.Common.Security;

public sealed class LoginProtectionOptions
{
    public int MaxFailuresPerAccountAndIp { get; set; } = 5;
    public int MaxFailuresPerAccount { get; set; } = 20;
    public int FailureWindowMinutes { get; set; } = 15;
    public int LockoutMinutes { get; set; } = 15;
    public int LoginRequestsPerMinutePerIp { get; set; } = 20;
    public int RefreshRequestsPerMinutePerIp { get; set; } = 60;
    public int SessionCacheSeconds { get; set; } = 30;
    public int RefreshReuseGraceSeconds { get; set; } = 5;
}
