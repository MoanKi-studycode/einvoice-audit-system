namespace EInvoiceAudit.Application.Common.Security;

public static class AuthPolicies
{
    public const string RequireAdmin = "RequireAdmin";
    public const string RequireAccountantOrAdmin = "RequireAccountantOrAdmin";
    public const string RequireAnyRole = "RequireAnyRole";
}
