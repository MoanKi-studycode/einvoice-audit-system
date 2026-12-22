using System.Collections;
using System.Globalization;
using System.IO.Compression;
using System.Linq.Expressions;
using System.Text.Json;
using ClosedXML.Excel;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Application.Features.Reports;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Domain.Exceptions;
using EInvoiceAudit.Infrastructure.Excel;
using EInvoiceAudit.Infrastructure.Security;
using EInvoiceAudit.Infrastructure.XmlAudit;
using EInvoiceAudit.TestFixtures;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EInvoiceAudit.UnitTests;

public class Phase4ServicesTests
{
    [Fact]
    public void DataMaskingService_Should_Mask_Personal_Tax_Codes_Inside_Text_But_Keep_Other_Numbers()
    {
        var service = new DataMaskingService();

        service.MaskText("MST_12_TO_10_MAPPED: 056199000771 -> 4201999771", true).Should().Be("MST_12_TO_10_MAPPED: 056******771 -> 4201999771");
        service.MaskText("seller 056199000771-001 differs", true).Should().Be("seller 056******771-001 differs");
        service.MaskText("total 123456789012.50", true).Should().Be("total 123456789012.50");
        service.MaskText("serial 5403A1123456789012BC", true).Should().Be("serial 5403A1123456789012BC");
        service.MaskText("056199000771", false).Should().Be("056199000771");
        service.MaskText("056199000771.", true).Should().Be("056******771.");
    }

    [Fact]
    public void DataMaskingService_Should_Mask_Details_Json_Values_But_Keep_Amounts()
    {
        var service = new DataMaskingService();
        const string details = """{"taxCode":"056199000771","declaredTotal":"123456789012","rounding":1,"missing":null}""";

        service.MaskDetailsJson(details, true).Should().Be("""{"taxCode":"056******771","declaredTotal":"123456789012","rounding":1,"missing":null}""");
        service.MaskDetailsJson(details, false).Should().Be(details);
        service.MaskDetailsJson("not json 056199000771", true).Should().Be("not json 056******771");
        service.MaskDetailsJson(null, true).Should().BeNull();
    }

    [Fact]
    public void DataMaskingService_Should_Mask_12Digit_TaxCode_And_BankAccount_For_Owner_Only()
    {
        var service = new DataMaskingService();
        var settings = new CompanySettings(MaskSensitiveFieldsForOwner: true);

        service.ShouldMask(UserRole.OWNER, settings).Should().BeTrue();
        service.ShouldMask(UserRole.ADMIN, settings).Should().BeFalse();
        service.ShouldMask(UserRole.ACCOUNTANT, settings).Should().BeFalse();

        service.MaskTaxCode("099000000243", shouldMask: true).Should().Be("099******243");
        service.MaskTaxCode("099000000243", shouldMask: false).Should().Be("099000000243");

        service.MaskTaxCode("9900000202", shouldMask: true).Should().Be("9900000202");
        service.MaskTaxCode("9900000909-001", shouldMask: true).Should().Be("9900000909-001");

        service.MaskBankAccount("19034567890123", shouldMask: true).Should().Be("**********0123");
        service.MaskBankAccount("1234", shouldMask: true).Should().Be("****");
        service.MaskBankAccount("19034567890123", shouldMask: false).Should().Be("19034567890123");
    }

    [Fact]
    public void GdtExcelParser_Should_Parse_Vietnamese_Headers_Combined_Serial_And_Skip_Summary_Row()
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("BangKe");
        ws.Cell(1, 1).Value = "TỔNG CỤC THUẾ — DANH SÁCH HÓA ĐƠN ĐIỆN TỬ";
        ws.Cell(2, 1).Value = "Kỳ tra cứu: 01/11/2026 - 30/11/2026";

        ws.Cell(4, 1).Value = "STT";
        ws.Cell(4, 2).Value = "Ký hiệu hóa đơn";
        ws.Cell(4, 3).Value = "Số hóa đơn";
        ws.Cell(4, 4).Value = "Ngày lập";
        ws.Cell(4, 5).Value = "MST người bán";
        ws.Cell(4, 6).Value = "Tên người bán";
        ws.Cell(4, 7).Value = "Tổng tiền chưa thuế";
        ws.Cell(4, 8).Value = "Tổng tiền thuế";
        ws.Cell(4, 9).Value = "Tổng tiền thanh toán";
        ws.Cell(4, 10).Value = "Trạng thái hóa đơn";

        ws.Cell(5, 1).Value = 1;
        ws.Cell(5, 2).Value = "2C26MGL";
        ws.Cell(5, 3).Value = "00090913";
        ws.Cell(5, 4).Value = "25/11/2026";
        ws.Cell(5, 5).Value = "099000000243";
        ws.Cell(5, 6).Value = "HỘ KINH DOANH MẪU THỊ GIẢ LẬP";
        ws.Cell(5, 7).Value = 300000m;
        ws.Cell(5, 8).Value = 0m;
        ws.Cell(5, 9).Value = "300.000";
        ws.Cell(5, 10).Value = "Hóa đơn mới";

        ws.Cell(6, 1).Value = "Tổng cộng";
        ws.Cell(6, 9).Value = 300000m;

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        ms.Position = 0;

        var parser = new GdtExcelParser();
        var records = parser.Parse(ms);

        records.Should().HaveCount(1);
        var rec = records[0];
        rec.SellerTaxCode.Should().Be("099000000243");
        rec.TemplateCode.Should().Be("2");
        rec.SerialCode.Should().Be("C26MGL");
        rec.InvoiceNumber.Should().Be("00090913");
        rec.IssueDate.Should().Be(new DateOnly(2026, 11, 25));
        rec.TotalBeforeTax.Should().Be(300000m);
        rec.TotalVat.Should().Be(0m);
        rec.TotalAmount.Should().Be(300000m);
    }

    [Fact]
    public void GdtExcelParser_Should_Throw_DomainException_When_Required_Headers_Missing()
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Invalid");
        ws.Cell(1, 1).Value = "ColumnA";
        ws.Cell(1, 2).Value = "ColumnB";

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        ms.Position = 0;

        var parser = new GdtExcelParser();
        var act = () => parser.Parse(ms);
        act.Should().Throw<DomainException>()
            .Which.ErrorCode.Should().Be("INVALID_GDT_EXCEL_HEADERS");
    }

    [Fact]
    public async Task GdtZipXmlParser_Should_Parse_Signed_Xml_And_Reject_ZipSlip()
    {
        var guard = new FileSecurityGuard(
            Options.Create(new UploadLimitsOptions()),
            NullLogger<FileSecurityGuard>.Instance);
        var xmlParser = new XmlInvoiceParser();
        var zipParser = new GdtZipXmlParser(guard, xmlParser);

        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            invoiceNumber: "00000999",
            totalAmount: 450000m);

        using (var zipStream = new MemoryStream())
        {
            using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: true))
            {
                var entry = archive.CreateEntry("2C26MGL_00000999.xml");
                await using var entryStream = entry.Open();
                await entryStream.WriteAsync(generated.XmlBytes);
            }

            zipStream.Position = 0;
            var records = await zipParser.ParseAsync(zipStream);
            records.Should().HaveCount(1);
            records[0].InvoiceNumber.Should().Be("00000999");
            records[0].TotalAmount.Should().Be(450000m);
        }

        using (var evilZip = new MemoryStream())
        {
            using (var archive = new ZipArchive(evilZip, ZipArchiveMode.Create, leaveOpen: true))
            {
                var entry = archive.CreateEntry("../../evil.xml");
                await using var entryStream = entry.Open();
                await entryStream.WriteAsync(generated.XmlBytes);
            }

            evilZip.Position = 0;
            var act = () => zipParser.ParseAsync(evilZip);
            (await act.Should().ThrowAsync<SecurityValidationException>())
                .Which.ErrorCode.Should().Be("ZIP_SLIP_DETECTED");
        }
    }

    [Fact]
    public void ClosedXmlReportService_Should_Generate_Readable_Statement_With_Exact_Decimal_Totals()
    {
        var generator = new ClosedXmlReportService();
        var reportData = new ExcelReportData(
            CompanyName: "Hộ kinh doanh Test",
            CompanyTaxCode: "099000000243",
            Direction: "OUTPUT",
            FromDate: new DateOnly(2026, 11, 1),
            ToDate: new DateOnly(2026, 11, 30),
            OnlyVerified: true,
            GeneratedAtUtc: new DateTimeOffset(2026, 11, 27, 9, 0, 0, TimeSpan.Zero),
            Rows: new[]
            {
                new ExcelReportRow(1, "OUTPUT", "2", "C26MGL", "00090913", new DateOnly(2026, 11, 25),
                    "099000000243", "HKD Giả Lập", "9900000202", "ĐH Thử Nghiệm", "M2-26-99ZZ9-00009000992",
                    "VND", 1m, 300000m, 300000m, 0m, 0m, 300000m, "ORIGINAL", "VERIFIED"),
                new ExcelReportRow(2, "OUTPUT", "2", "C26MGL", "00090914", new DateOnly(2026, 11, 26),
                    "099000000243", "HKD Giả Lập", "9900000202", "ĐH Thử Nghiệm", "M2-26-99ZZ9-00009000993",
                    "VND", 1m, 1300000m, 1300000m, 0m, 0m, 1300000m, "ORIGINAL", "VERIFIED"),
                new ExcelReportRow(3, "OUTPUT", "1", "C26TUS", "00000001", new DateOnly(2026, 11, 27),
                    "099000000243", "HKD Giả Lập", "0312345678", "Foreign Buyer", null,
                    "USD", 25400m, 1100m, 25400000m, 0m, 2540000m, 27940000m, "ORIGINAL", "VERIFIED"),
                new ExcelReportRow(4, "OUTPUT", "1", "C26TUS", "00000002", new DateOnly(2026, 11, 28),
                    "099000000243", "HKD Giả Lập", "0312345678", "Foreign Buyer", null,
                    "EUR", null, 500m, null, null, null, null, "ORIGINAL", "WARNING")
            });

        var bytes = generator.GenerateInvoiceStatement(reportData);
        bytes.Length.Should().BeGreaterThan(1000);

        using var ms = new MemoryStream(bytes);
        using var wb = new XLWorkbook(ms);
        var ws = wb.Worksheet("BangKeHoaDon");
        ws.Cell(1, 1).GetString().Should().Contain("BẢNG KÊ HÓA ĐƠN ĐẦU RA");
        ws.Cell(5, ClosedXmlReportService.CurrencyColumn).GetString().Should().Be("Loại tiền");
        ws.Cell(5, ClosedXmlReportService.ExchangeRateColumn).GetString().Should().Be("Tỷ giá");
        ws.Cell(5, ClosedXmlReportService.OriginalAmountColumn).GetString().Should().Be("Tổng tiền nguyên tệ");
        ws.Cell(5, ClosedXmlReportService.LastVndColumn).GetString().Should().Be("Tổng tiền thanh toán (VND)");
        ws.Cell(6, 5).GetString().Should().Be("00090913");
        ws.Cell(7, 5).GetString().Should().Be("00090914");

        ws.Cell(8, ClosedXmlReportService.CurrencyColumn).GetString().Should().Be("USD");
        ws.Cell(8, ClosedXmlReportService.ExchangeRateColumn).GetValue<decimal>().Should().Be(25400m);
        ws.Cell(8, ClosedXmlReportService.OriginalAmountColumn).GetValue<decimal>().Should().Be(1100m);
        ws.Cell(8, ClosedXmlReportService.LastVndColumn).GetValue<decimal>().Should().Be(27940000m);

        ws.Cell(9, ClosedXmlReportService.CurrencyColumn).GetString().Should().Be("EUR");
        ws.Cell(9, ClosedXmlReportService.OriginalAmountColumn).GetValue<decimal>().Should().Be(500m);
        ws.Cell(9, ClosedXmlReportService.FirstVndColumn).GetString().Should().Be(ClosedXmlReportService.MissingRateLabel);

        ws.Cell(10, 1).GetString().Should().Be("TỔNG CỘNG (VND)");
        ws.Cell(10, ClosedXmlReportService.FirstVndColumn).GetValue<decimal>().Should().Be(27000000m);
        ws.Cell(10, ClosedXmlReportService.FirstVndColumn + 2).GetValue<decimal>().Should().Be(2540000m);
        ws.Cell(10, ClosedXmlReportService.LastVndColumn).GetValue<decimal>().Should().Be(29540000m);
        ws.Cell(13, 1).GetString().Should().Contain("1 hóa đơn ngoại tệ thiếu tỷ giá");
    }

    [Fact]
    public void Excel_Statement_Should_List_Invalid_Invoices_But_Leave_Them_Out_Of_The_Total()
    {
        var day = new DateOnly(2026, 11, 25);
        ExcelReportRow Row(int index, string number, decimal? amountVnd, string status) => new(
            index, "INPUT", "1", "C26TAA", number, day, "9900000909", "Seller", null, null, null,
            amountVnd is null ? "USD" : "VND", amountVnd is null ? null : 1m, amountVnd ?? 700m, amountVnd, 0m, 0m, amountVnd, "ORIGINAL", status);

        var bytes = new ClosedXmlReportService().GenerateInvoiceStatement(new ExcelReportData(
            CompanyName: "Company",
            CompanyTaxCode: "9900000909",
            Direction: "INPUT",
            FromDate: day,
            ToDate: day,
            OnlyVerified: false,
            GeneratedAtUtc: DateTimeOffset.UtcNow,
            Rows: new[]
            {
                Row(1, "00000011", 500000m, "VERIFIED"),
                Row(2, "00000012", 3000000m, "INVALID"),
                Row(3, "00000013", null, "INVALID")
            }));

        using var stream = new MemoryStream(bytes);
        using var workbook = new XLWorkbook(stream);
        var sheet = workbook.Worksheet("BangKeHoaDon");
        sheet.Cell(7, 5).GetString().Should().Be("00000012");
        sheet.Cell(7, ClosedXmlReportService.LastVndColumn).GetValue<decimal>().Should().Be(3000000m);
        sheet.Cell(9, 1).GetString().Should().Be("TỔNG CỘNG (VND)");
        sheet.Cell(9, ClosedXmlReportService.FirstVndColumn).GetValue<decimal>().Should().Be(500000m);
        sheet.Cell(9, ClosedXmlReportService.LastVndColumn).GetValue<decimal>().Should().Be(500000m);
        sheet.Cell(12, 1).GetString().Should().Contain("2 hóa đơn không hợp lệ (INVALID)");
        sheet.Cell(13, 1).GetString().Should().BeEmpty();
    }

    [Fact]
    public async Task ReportService_Should_Suppress_Expired_Cert_Alert_When_Same_Subject_Renewed_On_Newer_Invoice()
    {
        var companyId = Guid.NewGuid();
        var nowUtc = DateTimeOffset.UtcNow;
        var db = CreateReportTestDb(companyId);

        AddOutgoingInvoiceWithCert(
            db,
            companyId,
            invoiceNumber: "00000101",
            signingTime: nowUtc.AddDays(-90),
            thumbprint: "OLD_EXPIRED_THUMB",
            serial: "SER_OLD",
            subject: "CN=HỘ KINH DOANH MẪU THỊ GIẢ LẬP, UID=MST:099000000243",
            commonName: "HỘ KINH DOANH MẪU THỊ GIẢ LẬP",
            notAfterUtc: nowUtc.AddDays(-15));

        AddOutgoingInvoiceWithCert(
            db,
            companyId,
            invoiceNumber: "00000202",
            signingTime: nowUtc.AddDays(-2),
            thumbprint: "NEW_RENEWED_THUMB",
            serial: "SER_NEW",
            subject: "CN=HỘ KINH DOANH MẪU THỊ GIẢ LẬP, UID=MST:099000000243",
            commonName: "HỘ KINH DOANH MẪU THỊ GIẢ LẬP",
            notAfterUtc: nowUtc.AddDays(365));

        var reportService = CreateReportService(db, companyId);
        var summary = await reportService.GetSummaryAsync(new ReportSummaryQuery(
            Direction: InvoiceDirection.OUTPUT,
            FromDate: DateOnly.FromDateTime(nowUtc.AddDays(-120).UtcDateTime),
            ToDate: DateOnly.FromDateTime(nowUtc.UtcDateTime)));

        summary.ExpiringCertAlerts.Should().BeEmpty();
    }

    [Fact]
    public async Task ReportService_Should_Suppress_Expired_Cert_Alert_When_Renewed_With_Different_Ca_Subject_On_Newer_Invoice()
    {
        var companyId = Guid.NewGuid();
        var nowUtc = DateTimeOffset.UtcNow;
        var db = CreateReportTestDb(companyId);

        AddOutgoingInvoiceWithCert(
            db,
            companyId,
            invoiceNumber: "00000101",
            signingTime: nowUtc.AddDays(-120),
            thumbprint: "OLD_VNPT_EXPIRED_THUMB",
            serial: "SER_VNPT",
            subject: "CN=HKD GIA LAP - VNPT, O=VNPT-CA",
            commonName: "HKD GIA LAP - VNPT",
            notAfterUtc: nowUtc.AddDays(-20));

        AddOutgoingInvoiceWithCert(
            db,
            companyId,
            invoiceNumber: "00000202",
            signingTime: nowUtc.AddDays(-1),
            thumbprint: "NEW_MISA_VALID_THUMB",
            serial: "SER_MISA",
            subject: "CN=HO KINH DOANH GIA LAP - MISA, O=MISA-CA",
            commonName: "HO KINH DOANH GIA LAP - MISA",
            notAfterUtc: nowUtc.AddDays(365));

        var reportService = CreateReportService(db, companyId);
        var summary = await reportService.GetSummaryAsync(new ReportSummaryQuery(
            Direction: InvoiceDirection.OUTPUT,
            FromDate: DateOnly.FromDateTime(nowUtc.AddDays(-150).UtcDateTime),
            ToDate: DateOnly.FromDateTime(nowUtc.UtcDateTime)));

        summary.ExpiringCertAlerts.Should().BeEmpty();
    }

    [Fact]
    public async Task ReportService_Should_Alert_Expired_Cert_When_Not_Yet_Renewed()
    {
        var companyId = Guid.NewGuid();
        var nowUtc = DateTimeOffset.UtcNow;
        var db = CreateReportTestDb(companyId);

        AddOutgoingInvoiceWithCert(
            db,
            companyId,
            invoiceNumber: "00000301",
            signingTime: nowUtc.AddDays(-10),
            thumbprint: "STILL_EXPIRED_THUMB",
            serial: "SER_EXP",
            subject: "CN=HỘ KINH DOANH CHƯA GIA HẠN",
            commonName: "HỘ KINH DOANH CHƯA GIA HẠN",
            notAfterUtc: nowUtc.AddDays(-3));

        var reportService = CreateReportService(db, companyId);
        var summary = await reportService.GetSummaryAsync(new ReportSummaryQuery(
            Direction: InvoiceDirection.OUTPUT,
            FromDate: DateOnly.FromDateTime(nowUtc.AddDays(-30).UtcDateTime),
            ToDate: DateOnly.FromDateTime(nowUtc.UtcDateTime)));

        summary.ExpiringCertAlerts.Should().ContainSingle(a =>
            a.CertificateThumbprint == "STILL_EXPIRED_THUMB" &&
            a.Severity == "EXPIRED" &&
            a.DaysRemaining <= 0);
    }

    [Fact]
    public async Task ReportService_Should_Alert_Only_Renewed_Cert_When_Renewed_Cert_Is_Expiring_Soon()
    {
        var companyId = Guid.NewGuid();
        var nowUtc = DateTimeOffset.UtcNow;
        var db = CreateReportTestDb(companyId);

        AddOutgoingInvoiceWithCert(
            db,
            companyId,
            invoiceNumber: "00000401",
            signingTime: nowUtc.AddDays(-400),
            thumbprint: "ANCIENT_EXPIRED_THUMB",
            serial: "SER_OLD",
            subject: "CN=HỘ KINH DOANH MẪU THỊ GIẢ LẬP",
            commonName: "HỘ KINH DOANH MẪU THỊ GIẢ LẬP",
            notAfterUtc: nowUtc.AddDays(-200));

        AddOutgoingInvoiceWithCert(
            db,
            companyId,
            invoiceNumber: "00000402",
            signingTime: nowUtc.AddDays(-5),
            thumbprint: "CURRENT_EXPIRING_SOON_THUMB",
            serial: "SER_CUR",
            subject: "CN=HỘ KINH DOANH MẪU THỊ GIẢ LẬP",
            commonName: "HỘ KINH DOANH MẪU THỊ GIẢ LẬP",
            notAfterUtc: nowUtc.AddDays(6));

        var reportService = CreateReportService(db, companyId);
        var summary = await reportService.GetSummaryAsync(new ReportSummaryQuery(
            Direction: InvoiceDirection.OUTPUT,
            FromDate: DateOnly.FromDateTime(nowUtc.AddDays(-30).UtcDateTime),
            ToDate: DateOnly.FromDateTime(nowUtc.UtcDateTime)));

        summary.ExpiringCertAlerts.Should().ContainSingle();
        var alert = summary.ExpiringCertAlerts[0];
        alert.CertificateThumbprint.Should().Be("CURRENT_EXPIRING_SOON_THUMB");
        alert.Severity.Should().Be("CRITICAL");
        alert.AlertThresholdDays.Should().Be(7);
    }

    private static FakeReportDbContext CreateReportTestDb(Guid companyId)
    {
        var db = new FakeReportDbContext();
        db.CompaniesList.Add(new Company
        {
            Id = companyId,
            Name = "HỘ KINH DOANH TEST",
            TaxCode = "099000000243",
            SettingsJson = "{\"roundingTolerance\":1,\"priceSpikeThresholdPct\":15,\"certExpiryAlertDays\":[30,14,7],\"maskSensitiveFieldsForOwner\":true}"
        });
        return db;
    }

    private static void AddOutgoingInvoiceWithCert(
        FakeReportDbContext db,
        Guid companyId,
        string invoiceNumber,
        DateTimeOffset signingTime,
        string thumbprint,
        string serial,
        string subject,
        string commonName,
        DateTimeOffset notAfterUtc)
    {
        var invoice = new Invoice
        {
            Id = Guid.NewGuid(),
            CompanyId = companyId,
            Direction = InvoiceDirection.OUTPUT,
            TemplateCode = "2",
            SerialCode = "C26MGL",
            InvoiceNumber = invoiceNumber,
            IssueDate = DateOnly.FromDateTime(signingTime.UtcDateTime),
            SigningTime = signingTime,
            SellerTaxCode = "099000000243",
            SellerName = "HỘ KINH DOANH TEST",
            TotalBeforeTax = 100000m,
            TotalVat = 0m,
            TotalAmount = 100000m,
            LifecycleStatus = LifecycleStatus.ORIGINAL,
            AuditStatus = AuditStatus.VERIFIED,
            Deleted = false
        };

        var check = new AuditCheck
        {
            Id = Guid.NewGuid(),
            InvoiceId = invoice.Id,
            Invoice = invoice,
            CheckCode = AuditCheckCode.SIGNATURE,
            Status = AuditCheckStatus.PASS,
            Message = "Valid signature",
            DetailsJson = JsonSerializer.Serialize(new
            {
                certThumbprint = thumbprint,
                certSerialNumber = serial,
                certSubject = subject,
                certCommonName = commonName,
                certNotAfterUtc = notAfterUtc.ToString("O", CultureInfo.InvariantCulture)
            })
        };

        invoice.AuditChecks.Add(check);
        db.InvoicesList.Add(invoice);
        db.AuditChecksList.Add(check);
    }

    private static ReportService CreateReportService(FakeReportDbContext db, Guid companyId) =>
        new(db, new FakeReportCurrentUser(companyId), new DataMaskingService());

    private sealed class FakeReportCurrentUser : ICurrentUser
    {
        public FakeReportCurrentUser(Guid companyId) => CompanyId = companyId;
        public Guid? UserId => Guid.NewGuid();
        public Guid? CompanyId { get; }
        public string? Email => "admin@local.test";
        public UserRole? Role => UserRole.ADMIN;
        public string? IpAddress => "127.0.0.1";
        public bool IsAuthenticated => true;
    }

    private sealed class FakeReportDbContext : IAppDbContext
    {
        public List<Company> CompaniesList { get; } = new();
        public List<Invoice> InvoicesList { get; } = new();
        public List<InvoiceItem> InvoiceItemsList { get; } = new();
        public List<AuditCheck> AuditChecksList { get; } = new();

        public DbSet<Company> Companies => new InMemoryDbSet<Company>(CompaniesList);
        public DbSet<User> Users => throw new NotImplementedException();
        public DbSet<Invoice> Invoices => new InMemoryDbSet<Invoice>(InvoicesList);
        public DbSet<InvoiceItem> InvoiceItems => new InMemoryDbSet<InvoiceItem>(InvoiceItemsList);
        public DbSet<InvoiceFile> InvoiceFiles => throw new NotImplementedException();
        public DbSet<AuditCheck> AuditChecks => new InMemoryDbSet<AuditCheck>(AuditChecksList);
        public DbSet<InvoicePaymentConfirmation> InvoicePaymentConfirmations => new InMemoryDbSet<InvoicePaymentConfirmation>(PaymentConfirmationsList);
        public List<InvoicePaymentConfirmation> PaymentConfirmationsList { get; } = new();
        public DbSet<PartnerTaxCache> PartnerTaxCaches => throw new NotImplementedException();
        public DbSet<ReconciliationSession> ReconciliationSessions => throw new NotImplementedException();
        public DbSet<AuditLog> AuditLogs => throw new NotImplementedException();
        public DbSet<RevokedRefreshToken> RevokedRefreshTokens => throw new NotImplementedException();
        public DbSet<EmailSyncConfig> EmailSyncConfigs => throw new NotImplementedException();
        public DbSet<EmailSyncLog> EmailSyncLogs => throw new NotImplementedException();
        public DbSet<EmailSyncMessage> EmailSyncMessages => throw new NotImplementedException();

        public void ClearTracking()
        {
        }

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) => Task.FromResult(1);

        public Task<TResult> ExecuteInTransactionAsync<TResult>(
            Func<CancellationToken, Task<TResult>> operation,
            CancellationToken cancellationToken = default) => operation(cancellationToken);
    }

    private sealed class InMemoryDbSet<T> : DbSet<T>, IQueryable<T>, IAsyncEnumerable<T>
        where T : class
    {
        private readonly List<T> _items;
        private readonly IQueryable<T> _queryable;

        public InMemoryDbSet(List<T> items)
        {
            _items = items;
            _queryable = items.AsQueryable();
        }

        public override IEntityType EntityType => null!;
        public Type ElementType => _queryable.ElementType;
        public Expression Expression => _queryable.Expression;
        public IQueryProvider Provider => new InMemoryAsyncQueryProvider<T>(_queryable.Provider);

        public override EntityEntry<T> Add(T entity)
        {
            _items.Add(entity);
            return null!;
        }

        public IEnumerator<T> GetEnumerator() => _items.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => _items.GetEnumerator();

        public override IAsyncEnumerator<T> GetAsyncEnumerator(CancellationToken cancellationToken = default) =>
            new InMemoryAsyncEnumerator<T>(_items.GetEnumerator());
    }

    private sealed class InMemoryAsyncQueryProvider<TEntity> : IAsyncQueryProvider
    {
        private readonly IQueryProvider _inner;

        public InMemoryAsyncQueryProvider(IQueryProvider inner) => _inner = inner;

        public IQueryable CreateQuery(Expression expression) =>
            new InMemoryAsyncEnumerable<TEntity>(StripEfMethods(expression));

        public IQueryable<TElement> CreateQuery<TElement>(Expression expression) =>
            new InMemoryAsyncEnumerable<TElement>(StripEfMethods(expression));

        public object? Execute(Expression expression) => _inner.Execute(StripEfMethods(expression));
        public TResult Execute<TResult>(Expression expression) => _inner.Execute<TResult>(StripEfMethods(expression));

        public TResult ExecuteAsync<TResult>(Expression expression, CancellationToken cancellationToken = default)
        {
            var stripped = StripEfMethods(expression);
            var expectedResultType = typeof(TResult).GetGenericArguments()[0];
            var executeMethod = typeof(IQueryProvider)
                .GetMethod(nameof(IQueryProvider.Execute), 1, new[] { typeof(Expression) })!
                .MakeGenericMethod(expectedResultType);
            var result = executeMethod.Invoke(_inner, new object[] { stripped });
            return (TResult)typeof(Task).GetMethod(nameof(Task.FromResult))!
                .MakeGenericMethod(expectedResultType)
                .Invoke(null, new[] { result })!;
        }

        private static Expression StripEfMethods(Expression expression) =>
            new EfMethodStrippingVisitor().Visit(expression);
    }

    private sealed class EfMethodStrippingVisitor : ExpressionVisitor
    {
        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node.Method.DeclaringType == typeof(EntityFrameworkQueryableExtensions) &&
                node.Method.Name == nameof(EntityFrameworkQueryableExtensions.AsNoTracking) &&
                node.Arguments.Count >= 1)
            {
                return Visit(node.Arguments[0]);
            }

            return base.VisitMethodCall(node);
        }
    }

    private sealed class InMemoryAsyncEnumerable<T> : EnumerableQuery<T>, IAsyncEnumerable<T>, IQueryable<T>
    {
        public InMemoryAsyncEnumerable(Expression expression) : base(expression) { }

        public IAsyncEnumerator<T> GetAsyncEnumerator(CancellationToken cancellationToken = default) =>
            new InMemoryAsyncEnumerator<T>(this.AsEnumerable().GetEnumerator());

        IQueryProvider IQueryable.Provider => new InMemoryAsyncQueryProvider<T>(this);
    }

    private sealed class InMemoryAsyncEnumerator<T> : IAsyncEnumerator<T>
    {
        private readonly IEnumerator<T> _inner;
        public InMemoryAsyncEnumerator(IEnumerator<T> inner) => _inner = inner;
        public T Current => _inner.Current;
        public ValueTask<bool> MoveNextAsync() => new(_inner.MoveNext());
        public ValueTask DisposeAsync()
        {
            _inner.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
