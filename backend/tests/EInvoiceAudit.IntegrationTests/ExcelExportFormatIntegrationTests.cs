using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EInvoiceAudit.IntegrationTests;

public class ExcelExportFormatIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    private const string Period = "fromDate=2026-11-01&toDate=2026-11-30&onlyVerified=false";

    private readonly ApiWebApplicationFactory _factory;

    public ExcelExportFormatIntegrationTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [IntegrationFact]
    public async Task Three_Formats_Should_Match_Totals_And_Split_Rates_From_Lines_And_Original_Xml()
    {
        using var client = _factory.CreateClient();
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Excel Formats");
        var token = await tenant.LoginAsync(client);

        await AddInvoiceAsync(tenant.CompanyId, InvoiceDirection.OUTPUT, "00000101", 1_450_000m, 130_000m, new[]
        {
            Line(1, 1, "Hàng 10%", 1_000_000m, "10%", 100_000m),
            Line(2, 1, "Hàng 8%", 500_000m, "8%", 40_000m),
            Line(3, 3, "Chiết khấu hàng 10%", 100_000m, "10%", 10_000m),
            Line(4, 4, "Ghi chú giao hàng", 0m, null, 0m),
            Line(5, 1, "=SUM(A1:A9)", 50_000m, "KCT", 0m)
        });
        var legacy = await AddInvoiceAsync(tenant.CompanyId, InvoiceDirection.INPUT, "00000102", 800_000m, 70_000m, new[]
        {
            Line(1, null, "Hàng 10% cũ", 700_000m, "10%", 70_000m),
            Line(2, null, "Chiết khấu cũ", 100_000m, "10%", 10_000m),
            Line(3, null, "Hàng 5% cũ", 200_000m, "5%", 10_000m)
        }, sellerTaxCode: "0012345678", legacyXml: LegacyXml());
        var missingXml = await AddInvoiceAsync(tenant.CompanyId, InvoiceDirection.INPUT, "00000103", 300_000m, 24_000m, new[]
        {
            Line(1, null, "Hàng 8% không còn tệp", 300_000m, "8%", 24_000m),
            Line(2, null, "Hàng 10% không còn tệp", 0m, "10%", 0m)
        }, missingXmlFile: true);
        await AddInvoiceAsync(tenant.CompanyId, InvoiceDirection.INPUT, "00000104", 400_000m, 40_000m, Array.Empty<InvoiceItem>(), status: AuditStatus.PENDING_XML);
        await AddInvoiceAsync(tenant.CompanyId, InvoiceDirection.INPUT, "00000105", 900_000m, 90_000m, new[]
        {
            Line(1, 1, "Hóa đơn không hợp lệ", 900_000m, "10%", 90_000m)
        }, status: AuditStatus.INVALID);
        var itemsBefore = await LoadItemsAsync(legacy);

        var standard = await DownloadAsync(client, token, $"/api/v1/reports/export-excel?{Period}");
        var standardDefault = await DownloadAsync(client, token, $"/api/v1/reports/export-excel?{Period}&format=STANDARD");
        var summary = await DownloadAsync(client, token, $"/api/v1/reports/export-excel?{Period}&format=VAT_RATE_SUMMARY");
        var lines = await DownloadAsync(client, token, $"/api/v1/reports/export-excel?{Period}&format=LINE_ITEMS");

        var standardSheet = standard.Worksheet("BangKeHoaDon");
        var standardTotal = standardSheet.RowsUsed().Single(r => r.Cell(1).GetString() == "TỔNG CỘNG (VND)");
        var standardTaxable = standardTotal.Cell(15).GetValue<decimal>();
        var standardVat = standardTotal.Cell(17).GetValue<decimal>();
        standardTaxable.Should().Be(1_450_000m + 800_000m + 300_000m + 400_000m);
        standardVat.Should().Be(130_000m + 70_000m + 24_000m + 40_000m);
        standardDefault.Worksheet("BangKeHoaDon").RowsUsed().Count().Should().Be(standardSheet.RowsUsed().Count());

        var sales = summary.Worksheet("BanRa");
        var purchases = summary.Worksheet("MuaVao");
        Subtotal(sales, "Cộng 10%").Should().Be((900_000m, 90_000m));
        Subtotal(sales, "Cộng 8%").Should().Be((500_000m, 40_000m));
        Subtotal(sales, "Cộng KCT").Should().Be((50_000m, 0m));
        Subtotal(purchases, "Cộng 10%").Should().Be((600_000m, 60_000m));
        Subtotal(purchases, "Cộng 5%").Should().Be((200_000m, 10_000m));
        Subtotal(purchases, "Cộng chưa phân loại").Should().Be((700_000m, 64_000m));
        var grandTaxable = Subtotal(sales, "TỔNG CỘNG").Taxable + Subtotal(purchases, "TỔNG CỘNG").Taxable;
        var grandVat = Subtotal(sales, "TỔNG CỘNG").Vat + Subtotal(purchases, "TỔNG CỘNG").Vat;
        grandTaxable.Should().Be(standardTaxable);
        grandVat.Should().Be(standardVat);
        var salesRows = sales.RowsUsed().Where(r => r.Cell(3).GetString() == "00000101").ToList();
        salesRows.Should().HaveCount(3);
        purchases.RowsUsed().Should().NotContain(r => r.Cell(3).GetString() == "00000105");
        var legacyRow = purchases.RowsUsed().First(r => r.Cell(3).GetString() == "00000102");
        legacyRow.Cell(6).GetString().Should().Be("0012345678");
        legacyRow.Cell(10).GetString().Should().Contain("Chưa xác nhận");
        purchases.RowsUsed().Single(r => r.Cell(3).GetString() == "00000103").Cell(10).GetString().Should().Contain("Không đọc được XML gốc");
        purchases.RowsUsed().Single(r => r.Cell(3).GetString() == "00000104").Cell(10).GetString().Should().Contain("Chưa có dòng hàng");

        var flat = lines.Worksheet("ChiTietDongHang");
        flat.MergedRanges.Should().BeEmpty();
        flat.Row(1).Cell(1).GetString().Should().Be("Chiều");
        var data = flat.RowsUsed().Skip(1).ToList();
        data.Sum(r => r.Cell(23).IsEmpty() ? 0m : r.Cell(23).GetValue<decimal>()).Should().Be(standardTaxable);
        data.Sum(r => r.Cell(24).IsEmpty() ? 0m : r.Cell(24).GetValue<decimal>()).Should().Be(standardVat);
        data.Should().NotContain(r => r.Cell(3).GetString() == "00000105");
        var injected = data.Single(r => r.Cell(13).GetString() == "=SUM(A1:A9)").Cell(13);
        injected.HasFormula.Should().BeFalse();
        injected.DataType.Should().Be(XLDataType.Text);
        injected.Style.IncludeQuotePrefix.Should().BeTrue();
        var legacyLine = data.First(r => r.Cell(3).GetString() == "00000102");
        legacyLine.Cell(6).GetString().Should().Be("0012345678");
        legacyLine.Cell(6).DataType.Should().Be(XLDataType.Text);
        legacyLine.Cell(4).DataType.Should().Be(XLDataType.DateTime);
        data.Single(r => r.Cell(3).GetString() == "00000102" && r.Cell(13).GetString() == "Chiết khấu cũ").Cell(23).GetValue<decimal>().Should().Be(-100_000m);
        data.Single(r => r.Cell(3).GetString() == "00000104").Cell(13).GetString().Should().Be("Chưa có dòng hàng");

        (await LoadItemsAsync(legacy)).Should().BeEquivalentTo(itemsBefore);
        (await LoadItemsAsync(legacy)).Should().OnlyContain(i => i.Nature == null);
        (await LoadItemsAsync(missingXml)).Should().HaveCount(2);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var formats = await db.AuditLogs.AsNoTracking()
            .Where(l => l.CompanyId == tenant.CompanyId && l.Action == "DOWNLOAD" && l.EntityType == "ReportExcel")
            .Select(l => l.PayloadJson!)
            .ToListAsync();
        formats.Should().HaveCount(4);
        formats.Count(v => FormatPattern("VAT_RATE_SUMMARY").IsMatch(v)).Should().Be(1);
        formats.Count(v => FormatPattern("LINE_ITEMS").IsMatch(v)).Should().Be(1);
        formats.Count(v => FormatPattern("STANDARD").IsMatch(v)).Should().Be(2);
    }

    [IntegrationFact]
    public async Task New_Formats_Should_Be_Forbidden_For_A_Masked_Owner_And_Reject_Unknown_Values()
    {
        using var client = _factory.CreateClient();
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Excel Formats Roles");
        var owner = await tenant.AddUserAsync(UserRole.OWNER);
        var admin = await tenant.AddUserAsync(UserRole.ADMIN);
        await AddInvoiceAsync(tenant.CompanyId, InvoiceDirection.INPUT, "00000201", 100_000m, 10_000m, new[]
        {
            Line(1, 1, "Hàng", 100_000m, "10%", 10_000m)
        });
        var ownerToken = await UploadTestTenant.LoginAsync(client, owner.Email);
        var adminToken = await UploadTestTenant.LoginAsync(client, admin.Email);
        var accountantToken = await tenant.LoginAsync(client);

        foreach (var format in new[] { "VAT_RATE_SUMMARY", "LINE_ITEMS" })
        {
            using var forbidden = await SendAsync(client, ownerToken, $"/api/v1/reports/export-excel?{Period}&format={format}");
            forbidden.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await forbidden.Content.ReadAsStringAsync()).Should().Contain("REPORT_FORMAT_REQUIRES_UNMASKED_DATA");
            (await DownloadAsync(client, adminToken, $"/api/v1/reports/export-excel?{Period}&format={format}")).Worksheets.Should().NotBeEmpty();
            (await DownloadAsync(client, accountantToken, $"/api/v1/reports/export-excel?{Period}&format={format}")).Worksheets.Should().NotBeEmpty();
        }

        (await DownloadAsync(client, ownerToken, $"/api/v1/reports/export-excel?{Period}")).Worksheet("BangKeHoaDon").Should().NotBeNull();

        await tenant.SetMaskSensitiveFieldsForOwnerAsync(false);
        (await DownloadAsync(client, ownerToken, $"/api/v1/reports/export-excel?{Period}&format=LINE_ITEMS")).Worksheet("ChiTietDongHang").Should().NotBeNull();

        foreach (var value in new[] { "MISA_IMPORT", "1", "vat_rate_summary", "STANDARD " })
        {
            using var invalid = await SendAsync(client, adminToken, $"/api/v1/reports/export-excel?{Period}&format={Uri.EscapeDataString(value)}");
            invalid.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await invalid.Content.ReadAsStringAsync()).Should().Contain("VALIDATION_ERROR");
        }
    }

    [IntegrationFact]
    public async Task Uploading_An_Xml_Should_Store_The_Nature_Of_Each_Line()
    {
        using var client = _factory.CreateClient();
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Excel Formats Nature");
        var token = await tenant.LoginAsync(client);

        var upload = await UploadTestTenant.UploadXmlAsync(client, token, "nature.xml", Encoding.UTF8.GetBytes(LegacyXml()));

        var invoiceId = upload.Processed.Should().ContainSingle().Subject.InvoiceId;
        (await LoadItemsAsync(invoiceId)).Select(i => i.Nature).Should().Equal(1, 3, 1);
    }

    private static Regex FormatPattern(string format) => new($"\"format\":\\s*\"{format}\"");

    private static (decimal Taxable, decimal Vat) Subtotal(IXLWorksheet sheet, string label)
    {
        var row = sheet.RowsUsed().Single(r => r.Cell(1).GetString() == label);
        return (row.Cell(7).GetValue<decimal>(), row.Cell(9).GetValue<decimal>());
    }

    private static InvoiceItem Line(int lineNo, int? nature, string name, decimal lineTotal, string? vatRate, decimal vatAmount) => new()
    {
        LineNo = lineNo,
        Nature = nature,
        ItemName = name,
        Unit = "Cái",
        Quantity = 1m,
        UnitPrice = lineTotal,
        LineTotal = lineTotal,
        VatRate = vatRate,
        VatAmount = vatAmount
    };

    private static string LegacyXml() => """
        <?xml version="1.0" encoding="utf-8"?>
        <HDon>
          <DLHDon Id="LEGACY-001">
            <TTChung>
              <KHMSHDon>1</KHMSHDon><KHHDon>C26TEX</KHHDon><SHDon>00000102</SHDon><NLap>2026-11-15</NLap><DVTTe>VND</DVTTe><TGia>1</TGia>
            </TTChung>
            <NDHDon>
              <NBan><Ten>Nhà cung cấp hư cấu</Ten><MST>0012345678</MST></NBan>
              <NMua><Ten>Excel Formats Test Company</Ten><MST>0105555555</MST></NMua>
              <DSHHDVu>
                <HHDVu><TChat>1</TChat><STT>1</STT><THHDVu>Hàng 10% cũ</THHDVu><DVTinh>Cái</DVTinh><SLuong>1</SLuong><DGia>700000</DGia><ThTien>700000</ThTien><TSuat>10%</TSuat><TThue>70000</TThue></HHDVu>
                <HHDVu><TChat>3</TChat><STT>2</STT><THHDVu>Chiết khấu cũ</THHDVu><ThTien>100000</ThTien><TSuat>10%</TSuat><TThue>10000</TThue></HHDVu>
                <HHDVu><TChat>1</TChat><STT>3</STT><THHDVu>Hàng 5% cũ</THHDVu><DVTinh>Cái</DVTinh><SLuong>1</SLuong><DGia>200000</DGia><ThTien>200000</ThTien><TSuat>5%</TSuat><TThue>10000</TThue></HHDVu>
              </DSHHDVu>
              <TToan>
                <TgTCThue>800000</TgTCThue><TgTThue>70000</TgTThue><TTCKTMai>100000</TTCKTMai><TgTTTBSo>870000</TgTTTBSo>
              </TToan>
            </NDHDon>
          </DLHDon>
        </HDon>
        """;

    private async Task<Guid> AddInvoiceAsync(
        Guid companyId,
        InvoiceDirection direction,
        string number,
        decimal beforeTax,
        decimal vat,
        IReadOnlyList<InvoiceItem> items,
        AuditStatus status = AuditStatus.VERIFIED,
        string sellerTaxCode = "0109999991",
        string? legacyXml = null,
        bool missingXmlFile = false)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var invoice = new Invoice
        {
            CompanyId = companyId,
            Direction = direction,
            TemplateCode = "1",
            SerialCode = "C26TEX",
            InvoiceNumber = number,
            IssueDate = new DateOnly(2026, 11, 15),
            SellerTaxCode = direction == InvoiceDirection.INPUT ? sellerTaxCode : "0105555555",
            SellerName = direction == InvoiceDirection.INPUT ? "Nhà cung cấp hư cấu" : "Excel Formats Test Company",
            BuyerTaxCode = direction == InvoiceDirection.INPUT ? "0105555555" : "0108888881",
            BuyerName = direction == InvoiceDirection.INPUT ? "Excel Formats Test Company" : "Khách hàng hư cấu",
            CurrencyCode = "VND",
            TotalBeforeTax = beforeTax,
            TotalVat = vat,
            TotalAmount = beforeTax + vat,
            TotalBeforeTaxVnd = beforeTax,
            TotalDiscountVnd = 0m,
            TotalVatVnd = vat,
            TotalAmountVnd = beforeTax + vat,
            PaymentMethod = "CK",
            AuditStatus = status
        };
        foreach (var item in items)
        {
            item.InvoiceId = invoice.Id;
            invoice.Items.Add(item);
        }

        if (legacyXml is not null || missingXmlFile)
        {
            var objectKey = $"{companyId}/2026/11/{Guid.NewGuid():N}.xml";
            if (legacyXml is not null)
            {
                var storage = scope.ServiceProvider.GetRequiredService<IFileStorage>();
                await using var content = new MemoryStream(Encoding.UTF8.GetBytes(legacyXml));
                objectKey = (await storage.UploadAsync(companyId, ".xml", "application/xml", content)).ObjectKey;
            }

            invoice.Files.Add(new InvoiceFile
            {
                InvoiceId = invoice.Id,
                FileType = InvoiceFileType.XML,
                OriginalFilename = $"{number}.xml",
                ObjectKey = objectKey,
                Sha256Hash = new string('a', 64),
                FileSizeBytes = 1,
                UploadedBy = await db.Users.Where(u => u.CompanyId == companyId).Select(u => u.Id).FirstAsync()
            });
        }

        db.Invoices.Add(invoice);
        await db.SaveChangesAsync();
        return invoice.Id;
    }

    private async Task<List<InvoiceItem>> LoadItemsAsync(Guid invoiceId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.InvoiceItems.AsNoTracking().Where(i => i.InvoiceId == invoiceId).OrderBy(i => i.LineNo).ToListAsync();
    }

    private static async Task<XLWorkbook> DownloadAsync(HttpClient client, string token, string url)
    {
        using var response = await SendAsync(client, token, url);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, Encoding.UTF8.GetString(bytes));
        return new XLWorkbook(new MemoryStream(bytes));
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string token, string url)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }
}
