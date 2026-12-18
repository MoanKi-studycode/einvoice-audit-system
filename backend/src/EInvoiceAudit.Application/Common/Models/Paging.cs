namespace EInvoiceAudit.Application.Common.Models;

public static class Paging
{
    public static int Offset(int page, int pageSize) =>
        (int)Math.Min((page - 1L) * pageSize, int.MaxValue);
}
