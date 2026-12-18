using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Pdf;
using EInvoiceAudit.Infrastructure.Persistence;
using EInvoiceAudit.TestFixtures;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EInvoiceAudit.IntegrationTests;

public class EditedPdfKeyIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    private const string SellerTaxCode = "0312345888";
    private const string SellerName = "CÔNG TY TNHH PDF BỊ SỬA";
    private const string InvoiceNumber = "00000881";
    private const string OtherInvoiceNumber = "00000882";

    private readonly ApiWebApplicationFactory _factory;

    public EditedPdfKeyIntegrationTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [IntegrationTheory]
    [InlineData("00009999", SellerTaxCode, "INVOICE_NUMBER_MISMATCH", true)]
    [InlineData("00009999", SellerTaxCode, "INVOICE_NUMBER_MISMATCH", false)]
    [InlineData(InvoiceNumber, "0399999999", "SELLER_TAX_CODE_MISMATCH", true)]
    [InlineData(InvoiceNumber, "0399999999", "SELLER_TAX_CODE_MISMATCH", false)]
    public async Task Pdf_With_An_Edited_Key_Should_Fail_The_Cross_Check_Of_The_Invoice_Its_Lookup_Code_Identifies(
        string pdfNumber,
        string pdfSellerTaxCode,
        string expectedMismatch,
        bool xmlFirst)
    {
        await using var tenant = await CreateTenantAsync();
        using var client = _factory.CreateClient();
        var token = await tenant.LoginAsync(client);
        var xml = ("invoice.xml", Xml(InvoiceNumber));
        var pdf = ("edited.pdf", Pdf(pdfNumber, pdfSellerTaxCode, LookupCode(InvoiceNumber)));

        var first = await UploadAsync(client, token, xmlFirst ? xml : pdf);
        var second = await UploadAsync(client, token, xmlFirst ? pdf : xml);

        second.InvoiceId.Should().Be(first.InvoiceId);
        second.AuditStatus.Should().Be(nameof(AuditStatus.INVALID));
        (await CountInvoicesAsync(tenant)).Should().Be(1);
        var invoice = await tenant.LoadInvoiceAsync(first.InvoiceId);
        invoice.InvoiceNumber.Should().Be(InvoiceNumber);
        invoice.SellerTaxCode.Should().Be(SellerTaxCode);
        var check = await tenant.LoadLatestCheckAsync(first.InvoiceId, AuditCheckCode.PDF_CROSSCHECK);
        check.Status.Should().Be(AuditCheckStatus.FAIL);
        var details = UploadTestTenant.ReadDetails(check);
        details["errorCode"].Should().Be(PdfXmlCrossChecker.TamperMismatchCode);
        details["mismatches"].Should().Contain(expectedMismatch);
    }

    [IntegrationFact]
    public async Task Pdf_Renumbered_To_Another_Stored_Invoice_Should_Not_Be_Attached_To_That_Invoice()
    {
        await using var tenant = await CreateTenantAsync();
        using var client = _factory.CreateClient();
        var token = await tenant.LoginAsync(client);
        var source = await UploadAsync(client, token, ("source.xml", Xml(InvoiceNumber)));
        var other = await UploadAsync(client, token, ("other.xml", Xml(OtherInvoiceNumber)));

        var edited = await UploadAsync(client, token, ("edited.pdf", Pdf(OtherInvoiceNumber, SellerTaxCode, LookupCode(InvoiceNumber))));

        edited.InvoiceId.Should().Be(source.InvoiceId);
        (await tenant.LoadInvoiceAsync(source.InvoiceId)).AuditStatus.Should().Be(AuditStatus.INVALID);
        (await tenant.LoadInvoiceAsync(other.InvoiceId)).AuditStatus.Should().NotBe(AuditStatus.INVALID);
        (await tenant.LoadFilesAsync(other.InvoiceId)).Should().OnlyContain(f => f.FileType == InvoiceFileType.XML);
    }

    [IntegrationFact]
    public async Task Pdf_Of_Another_Invoice_Sharing_The_Xml_File_Name_Should_Be_Reported()
    {
        await using var tenant = await CreateTenantAsync();
        using var client = _factory.CreateClient();
        var token = await tenant.LoginAsync(client);

        var response = await UploadTestTenant.UploadXmlAsync(client, token, "swapped.zip", ZipFactory.Create(
            ("2C26MEP_00000881.xml", Xml(InvoiceNumber)),
            ("2C26MEP_00000881.pdf", Pdf(OtherInvoiceNumber, SellerTaxCode, LookupCode(OtherInvoiceNumber))),
            ("2C26MEP_00000883.xml", Xml("00000883")),
            ("2C26MEP_00000883.pdf", Pdf("00000883", SellerTaxCode, LookupCode("00000883")))));

        response.Processed.Should().HaveCount(4);
        var swapped = response.Processed.Single(p => p.Filename == "2C26MEP_00000881.pdf");
        swapped.Warnings.Should().Contain("PDF_FILENAME_CONTENT_MISMATCH: 2C26MEP_00000881.xml");
        swapped.InvoiceId.Should().NotBe(response.Processed.Single(p => p.Filename == "2C26MEP_00000881.xml").InvoiceId);
        response.Processed.Where(p => p != swapped).SelectMany(p => p.Warnings)
            .Should().NotContain(w => w.StartsWith("PDF_FILENAME_CONTENT_MISMATCH", StringComparison.Ordinal));
    }

    [IntegrationFact]
    public async Task Short_Vendor_Wide_Lookup_Code_Should_Not_Link_Unrelated_Files()
    {
        await using var tenant = await CreateTenantAsync();
        using var client = _factory.CreateClient();
        var token = await tenant.LoginAsync(client);
        var stored = await UploadAsync(client, token, ("stored.xml", Xml(InvoiceNumber, "HDon1")));

        var unrelated = await UploadAsync(client, token, ("unrelated.pdf", Pdf(OtherInvoiceNumber, SellerTaxCode, "HDon1")));

        unrelated.InvoiceId.Should().NotBe(stored.InvoiceId);
        unrelated.AuditStatus.Should().Be(nameof(AuditStatus.PENDING_XML));
        (await tenant.LoadInvoiceAsync(stored.InvoiceId)).AuditStatus.Should().NotBe(AuditStatus.INVALID);
    }

    private Task<UploadTestTenant> CreateTenantAsync() =>
        UploadTestTenant.CreateAsync(_factory, "Edited Pdf", (SellerTaxCode, SellerName));

    private async Task<int> CountInvoicesAsync(UploadTestTenant tenant)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Invoices.CountAsync(i => i.CompanyId == tenant.CompanyId);
    }

    private static string LookupCode(string invoiceNumber) => $"EDITEDPDF{invoiceNumber}";

    private static byte[] Xml(string invoiceNumber, string? lookupCode = null) =>
        SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            sellerTaxCode: SellerTaxCode,
            sellerName: SellerName,
            certTaxCode: SellerTaxCode,
            certCommonName: SellerName,
            serialCode: "C26MEP",
            invoiceNumber: invoiceNumber,
            issuer: TestPki.SharedRoot,
            dlhdonId: lookupCode ?? LookupCode(invoiceNumber),
            buyerTaxCode: "0105555555").XmlBytes;

    private static byte[] Pdf(string invoiceNumber, string sellerTaxCode, string lookupCode) =>
        InvoicePdfFactory.CreateTextPdf(new[]
        {
            SellerName,
            $"Mã số thuế: {sellerTaxCode}",
            "Ngày 25 tháng 11 năm 2026",
            "Ký hiệu: 2C26MEP",
            $"Số: {invoiceNumber}",
            "Cộng tiền bán hàng hóa, dịch vụ: 300.000",
            $"Mã tra cứu: {lookupCode}"
        });

    private static async Task<ProcessedFileItemDto> UploadAsync(HttpClient client, string token, (string Name, byte[] Content) file)
    {
        var response = await UploadTestTenant.UploadXmlAsync(client, token, file.Name, file.Content);
        response.Rejected.Should().BeEmpty();
        return response.Processed.Should().ContainSingle().Subject;
    }
}
