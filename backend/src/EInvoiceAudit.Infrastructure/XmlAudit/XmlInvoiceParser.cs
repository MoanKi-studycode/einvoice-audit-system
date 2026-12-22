using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.Common.Text;
using EInvoiceAudit.Domain.Common;
using EInvoiceAudit.Domain.Exceptions;
using static EInvoiceAudit.Infrastructure.XmlAudit.XmlNodeHelpers;

namespace EInvoiceAudit.Infrastructure.XmlAudit;

public sealed partial class XmlInvoiceParser : IXmlInvoiceParser
{
    private const NumberStyles DecimalStyles =
        NumberStyles.AllowLeadingWhite |
        NumberStyles.AllowTrailingWhite |
        NumberStyles.AllowLeadingSign |
        NumberStyles.AllowDecimalPoint |
        NumberStyles.AllowExponent;

    private static readonly string[] DateFormats = { "yyyy-MM-dd", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm:ssK", "dd/MM/yyyy" };

    [GeneratedRegex(@"^[+-]?\d+(?:\.\d*)?(?:[eE][+-]?\d+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex NumberRegex();

    public ParsedInvoice Parse(byte[] xmlContent)
    {
        var document = SecureXmlLoader.Load(xmlContent);
        var hdon = FindInvoiceRoot(document)
            ?? throw InvalidInvoice("Invoice root element <HDon> was not found (expected <HDon> or <TDiep><DLieu><HDon>).");

        var isWrapped = document.DocumentElement?.LocalName == "TDiep";
        var dlhdon = Child(hdon, "DLHDon") ?? throw InvalidInvoice("Missing required element <DLHDon>.");
        var ttchung = Child(dlhdon, "TTChung") ?? throw InvalidInvoice("Missing required element <TTChung>.");
        var ndhdon = Child(dlhdon, "NDHDon") ?? throw InvalidInvoice("Missing required element <NDHDon>.");
        var nban = Child(ndhdon, "NBan") ?? throw InvalidInvoice("Missing required element <NBan>.");
        var nmua = Child(ndhdon, "NMua");
        var warnings = new List<string>();

        var templateCode = Required(ttchung, "KHMSHDon");
        var serialCode = Required(ttchung, "KHHDon").ToUpperInvariant();
        var invoiceNumber = Required(ttchung, "SHDon");
        var issueDate = ParseDate(Required(ttchung, "NLap"))
            ?? throw InvalidInvoice("Element <NLap> is not a valid date.");

        var seller = new ParsedParty(
            TaxCode: Required(nban, "MST"),
            Name: Required(nban, "Ten"),
            Address: Text(nban, "DChi"),
            BankAccount: Text(nban, "STKNHang"));

        var buyer = new ParsedParty(
            TaxCode: Text(nmua, "MST"),
            Name: Text(nmua, "Ten") ?? Text(nmua, "HVTNMHang"),
            Address: Text(nmua, "DChi"),
            BankAccount: Text(nmua, "STKNHang"),
            ContactName: Text(nmua, "HVTNMHang"));

        var items = ParseItems(Child(ndhdon, "DSHHDVu"), warnings);

        var ttoan = Child(ndhdon, "TToan");
        var totals = new ParsedTotals(
            TotalBeforeTax: Decimal(ttoan, "TgTCThue", warnings),
            TotalVat: Decimal(ttoan, "TgTThue", warnings),
            TotalDiscount: Decimal(ttoan, "TTCKTMai", warnings),
            TotalAmount: Decimal(ttoan, "TgTTTBSo", warnings),
            TotalAmountInWords: Text(ttoan, "TgTTTBChu"),
            VatRateSummaries: ParseVatRateSummaries(Child(ttoan, "THTTLTSuat"), warnings));

        if (totals.TotalAmount is null)
        {
            warnings.Add("MISSING_TOTAL_AMOUNT: <TgTTTBSo> not found");
        }

        var dscks = Child(hdon, "DSCKS");

        return new ParsedInvoice(
            Version: Text(ttchung, "PBan"),
            InvoiceType: Text(ttchung, "THDon"),
            TemplateCode: templateCode,
            SerialCode: serialCode,
            InvoiceNumber: invoiceNumber,
            IssueDate: issueDate,
            CurrencyCode: VndCurrencyConverter.NormalizeCurrencyCode(Text(ttchung, "DVTTe")),
            ExchangeRate: Decimal(ttchung, "TGia", warnings, NumericLimits.MaxExchangeRate),
            LookupCode: dlhdon.GetAttribute("Id") is { Length: > 0 } id ? id : null,
            Mccqt: Text(hdon, "MCCQT"),
            QrCodeData: Text(hdon, "DLQRCode"),
            Seller: seller,
            Buyer: buyer,
            Items: items,
            Totals: totals,
            RelatedInvoice: ParseRelated(Child(ttchung, "TTHDLQuan")),
            HasSellerSignature: FindSignature(Child(dscks, "NBan")) is not null,
            HasTaxAuthoritySignature: FindSignature(Child(dscks, "CQT")) is not null,
            IsWrappedInTDiep: isWrapped,
            ParseWarnings: warnings,
            PaymentMethod: Text(ttchung, "HTTToan"));
    }

    public static decimal? ParseDecimal(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        return decimal.TryParse(raw.Trim(), DecimalStyles, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    private static IReadOnlyList<ParsedInvoiceItem> ParseItems(XmlElement? dshhdvu, List<string> warnings)
    {
        var items = new List<ParsedInvoiceItem>();
        var index = 0;
        foreach (var hhdvu in Children(dshhdvu, "HHDVu"))
        {
            index++;
            var lineNo = int.TryParse(Text(hhdvu, "STT"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var stt) ? stt : index;
            var nature = int.TryParse(Text(hhdvu, "TChat"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var tchat) ? tchat : 1;
            var name = Text(hhdvu, "THHDVu");
            if (name is null && nature != 4)
            {
                warnings.Add($"LINE_{lineNo}_MISSING_ITEM_NAME");
            }

            items.Add(new ParsedInvoiceItem(
                LineNo: lineNo,
                Nature: nature,
                ItemCode: Text(hhdvu, "MHHDVu"),
                ItemName: name ?? string.Empty,
                Unit: Text(hhdvu, "DVTinh"),
                Quantity: Decimal(hhdvu, "SLuong", warnings, NumericLimits.MaxQuantity),
                UnitPrice: Decimal(hhdvu, "DGia", warnings),
                DiscountRate: Decimal(hhdvu, "TLCKhau", warnings),
                DiscountAmount: Decimal(hhdvu, "STCKhau", warnings),
                VatRate: VatRate(hhdvu),
                VatAmount: Decimal(hhdvu, "TThue", warnings),
                LineTotal: Decimal(hhdvu, "ThTien", warnings)));
        }

        return items;
    }

    private static IReadOnlyList<ParsedVatRateSummary> ParseVatRateSummaries(XmlElement? thttltsuat, List<string> warnings)
    {
        var summaries = new List<ParsedVatRateSummary>();
        foreach (var ltsuat in Children(thttltsuat, "LTSuat"))
        {
            summaries.Add(new ParsedVatRateSummary(
                VatRate: VatRate(ltsuat),
                TaxableAmount: Decimal(ltsuat, "ThTien", warnings),
                VatAmount: Decimal(ltsuat, "TThue", warnings)));
        }

        return summaries;
    }

    private static ParsedRelatedInvoice? ParseRelated(XmlElement? tthdlquan)
    {
        if (tthdlquan is null)
        {
            return null;
        }

        return new ParsedRelatedInvoice(
            Nature: int.TryParse(Text(tthdlquan, "TCHDon"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var nature) ? nature : null,
            RelatedInvoiceType: Text(tthdlquan, "LHDCLQuan"),
            TemplateCode: Text(tthdlquan, "KHMSHDCLQuan"),
            SerialCode: Text(tthdlquan, "KHHDCLQuan")?.ToUpperInvariant(),
            InvoiceNumber: Text(tthdlquan, "SHDCLQuan"),
            IssueDate: ParseDate(Text(tthdlquan, "NLHDCLQuan")),
            Note: Text(tthdlquan, "GChu"));
    }

    private static string? VatRate(XmlNode parent)
    {
        var raw = Text(parent, "TSuat");
        return VatRates.TryParse(raw, out var rate) && rate * 100m > NumericLimits.MaxVatPercent
            ? throw NumericLimits.OutOfRange("<TSuat>")
            : raw;
    }

    private static decimal? Decimal(
        XmlNode? parent,
        string localName,
        List<string> warnings,
        decimal limit = NumericLimits.MaxAmount)
    {
        var raw = Text(parent, localName);
        if (raw is null)
        {
            return null;
        }

        var value = ParseDecimal(raw);
        if (value is { } number)
        {
            NumericLimits.EnsureStorable(number, limit, $"<{localName}>");
        }
        else if (NumberRegex().IsMatch(raw.Trim()))
        {
            throw NumericLimits.OutOfRange($"<{localName}>");
        }
        else
        {
            warnings.Add($"INVALID_DECIMAL: <{localName}>='{raw}'");
        }

        return value;
    }

    private static DateOnly? ParseDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (DateTime.TryParseExact(raw.Trim(), DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var exact))
        {
            return DateOnly.FromDateTime(exact);
        }

        return DateTime.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var loose)
            ? DateOnly.FromDateTime(loose)
            : null;
    }

    private static string Required(XmlNode parent, string localName) =>
        Text(parent, localName) ?? throw InvalidInvoice($"Missing required element <{localName}>.");

    private static DomainException InvalidInvoice(string message) =>
        new("INVALID_INVOICE_XML", message, 400);
}
