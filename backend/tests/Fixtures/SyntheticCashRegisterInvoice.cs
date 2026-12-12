using System.Globalization;

namespace EInvoiceAudit.TestFixtures;

public sealed class SyntheticCashRegisterInvoice
{
    public const string SellerTaxCodeValue = "056169000243";
    public const string SellerNameValue = "HỘ KINH DOANH LẠI THỊ NGỌC LAN";
    public const string CertTaxCodeValue = "4201400541";
    public const string CertCommonNameValue = "LẠI THỊ NGỌC LAN";

    public static readonly SyntheticCashRegisterInvoice Invoice913 = new(
        "00000913", 300000m, "M2-26-76AH1-00003000992", "DQFVHEAR9WAJ", "2026-11-25T14:46:03", "4200433424", "Trường Đại Học Nha Trang");

    public static readonly SyntheticCashRegisterInvoice Invoice914 = new(
        "00000914", 1300000m, "M2-26-76AH1-00003000993", "FAHMWJ031M50", "2026-11-25T15:32:31", "4200237109", "Công ty TNHH Khách Hàng 914");

    public static readonly SyntheticCashRegisterInvoice Invoice915 = new(
        "00000915", 2750000m, "M2-26-76AH1-00003000994", "R7KQ2M8XWB1T", "2026-11-25T18:59:45", "4200750952", "Công ty TNHH Khách Hàng 915");

    private readonly Lazy<byte[]> _xml;
    private readonly Lazy<byte[]> _pdf;

    private SyntheticCashRegisterInvoice(
        string invoiceNumber,
        decimal totalAmount,
        string mccqt,
        string lookupCode,
        string signingTimeLocal,
        string buyerTaxCode,
        string buyerName)
    {
        InvoiceNumber = invoiceNumber;
        TotalAmount = totalAmount;
        Mccqt = mccqt;
        LookupCode = lookupCode;
        SigningTimeLocal = signingTimeLocal;
        BuyerTaxCode = buyerTaxCode;
        BuyerName = buyerName;
        IssueDate = DateOnly.ParseExact(signingTimeLocal[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture);
        _xml = new Lazy<byte[]>(BuildXml, LazyThreadSafetyMode.ExecutionAndPublication);
        _pdf = new Lazy<byte[]>(() => InvoicePdfFactory.CreateCashRegisterInvoicePdf(this), LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public string SellerTaxCode => SellerTaxCodeValue;
    public string SellerName => SellerNameValue;
    public string TemplateCode => "2";
    public string SerialCode => "C26MYY";
    public string InvoiceNumber { get; }
    public decimal TotalAmount { get; }
    public string Mccqt { get; }
    public string LookupCode { get; }
    public string SigningTimeLocal { get; }
    public string BuyerTaxCode { get; }
    public string BuyerName { get; }
    public DateOnly IssueDate { get; }

    public string XmlFileName => $"{TemplateCode}{SerialCode}_{InvoiceNumber}.xml";
    public string PdfFileName => $"{TemplateCode}{SerialCode}_{InvoiceNumber}.pdf";

    public byte[] Xml => _xml.Value;
    public byte[] Pdf => _pdf.Value;

    private byte[] BuildXml() =>
        SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            sellerTaxCode: SellerTaxCode,
            sellerName: SellerName,
            certTaxCode: CertTaxCodeValue,
            certCommonName: CertCommonNameValue,
            templateCode: TemplateCode,
            serialCode: SerialCode,
            invoiceNumber: InvoiceNumber,
            issueDate: IssueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            signingTimeLocal: SigningTimeLocal,
            totalAmount: TotalAmount,
            mccqt: Mccqt,
            issuer: TestPki.SharedRoot,
            dlhdonId: LookupCode,
            buyerTaxCode: BuyerTaxCode,
            buyerName: BuyerName).XmlBytes;
}
