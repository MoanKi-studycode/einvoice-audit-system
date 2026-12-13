namespace EInvoiceAudit.Infrastructure.Persistence.Configurations;

public static class InvoiceSearchTextSql
{
    public const string AccentedCharacters =
        "àÀáÁảẢãÃạẠăĂằẰắẮẳẲẵẴặẶâÂầẦấẤẩẨẫẪậẬèÈéÉẻẺẽẼẹẸêÊềỀếẾểỂễỄệỆìÌíÍỉỈĩĨịỊòÒóÓỏỎõÕọỌôÔồỒốỐổỔỗỖộỘơƠờỜớỚởỞỡỠợỢùÙúÚủỦũŨụỤưƯừỪứỨửỬữỮựỰỳỲýÝỷỶỹỸỵỴđĐ";

    public const string PlainCharacters =
        "aAaAaAaAaAaAaAaAaAaAaAaAaAaAaAaAaAeEeEeEeEeEeEeEeEeEeEeEiIiIiIiIiIoOoOoOoOoOoOoOoOoOoOoOoOoOoOoOoOoOuUuUuUuUuUuUuUuUuUuUuUyYyYyYyYyYdD";

    public const string ColumnName = "search_text";

    public const string IndexName = "ix_invoices_search_text_trgm";

    public const string ComputedExpression =
        "lower(translate(normalize(" +
        "seller_tax_code || ' ' || seller_name || ' ' || " +
        "coalesce(buyer_tax_code, '') || ' ' || coalesce(buyer_name, '') || ' ' || " +
        "invoice_number || ' ' || serial_code || ' ' || " +
        "coalesce(mccqt, '') || ' ' || coalesce(lookup_code, ''), NFC), " +
        "'" + AccentedCharacters + "', '" + PlainCharacters + "'))";
}
