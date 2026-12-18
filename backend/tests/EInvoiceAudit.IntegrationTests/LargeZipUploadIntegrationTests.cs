using System.Security.Cryptography;
using System.Text;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.TestFixtures;
using FluentAssertions;

namespace EInvoiceAudit.IntegrationTests;

public class LargeZipUploadIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    private const string SellerTaxCode = "0312345777";
    private const string SellerName = "CÔNG TY TNHH GÓI ZIP LỚN";
    private const int PaddingBytesPerPdf = 4 * 1024 * 1024;

    private readonly ApiWebApplicationFactory _factory;

    public LargeZipUploadIntegrationTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [IntegrationFact]
    public async Task Zip_Above_10_Mb_With_Small_Entries_Should_Be_Processed()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Large Zip", (SellerTaxCode, SellerName));
        using var client = _factory.CreateClient();
        var token = await tenant.LoginAsync(client);
        var numbers = new[] { "00000701", "00000702", "00000703" };
        var zip = ZipFactory.Create(numbers
            .SelectMany(number => new[] { ($"{number}.xml", Xml(number)), ($"{number}.pdf", PaddedPdf(number)) })
            .ToArray());
        zip.Length.Should().BeGreaterThan(10 * 1024 * 1024);

        var response = await UploadTestTenant.UploadXmlAsync(client, token, "large.zip", zip);

        response.Rejected.Should().BeEmpty();
        response.Processed.Should().HaveCount(6);
        response.Processed.Select(p => p.InvoiceId).Distinct().Should().HaveCount(3);
        response.Processed.Should().NotContain(p => p.AuditStatus == nameof(AuditStatus.INVALID));
    }

    private static byte[] Xml(string invoiceNumber) =>
        SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            sellerTaxCode: SellerTaxCode,
            sellerName: SellerName,
            certTaxCode: SellerTaxCode,
            certCommonName: SellerName,
            serialCode: "C26MLZ",
            invoiceNumber: invoiceNumber,
            issuer: TestPki.SharedRoot,
            dlhdonId: $"LARGEZIP{invoiceNumber}",
            buyerTaxCode: "0105555555").XmlBytes;

    private static byte[] PaddedPdf(string invoiceNumber)
    {
        var pdf = InvoicePdfFactory.CreateTextPdf(new[]
        {
            SellerName,
            $"Mã số thuế: {SellerTaxCode}",
            "Ngày 25 tháng 11 năm 2026",
            "Ký hiệu: 2C26MLZ",
            $"Số: {invoiceNumber}",
            "Cộng tiền bán hàng hóa, dịch vụ: 300.000",
            $"Mã tra cứu: LARGEZIP{invoiceNumber}"
        });
        var text = Encoding.ASCII.GetString(pdf);
        var padding = "%" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(PaddingBytesPerPdf)) + "\n";
        var trailer = text.LastIndexOf("startxref", StringComparison.Ordinal);
        return Encoding.ASCII.GetBytes(text.Insert(trailer, padding));
    }
}
