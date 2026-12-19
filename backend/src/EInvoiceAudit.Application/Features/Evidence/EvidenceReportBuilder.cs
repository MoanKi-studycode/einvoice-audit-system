using System.Globalization;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Application.Features.Evidence;

public static class EvidenceReportBuilder
{
    public static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);

    private const string NotAvailable = "Không có";
    private static readonly NumberFormatInfo VietnameseNumbers = new() { NumberGroupSeparator = ".", NumberDecimalSeparator = "," };

    public static EvidenceReport Build(
        Invoice invoice,
        IReadOnlyList<AuditCheck> checks,
        IReadOnlyList<EvidenceManifestFile> files,
        IReadOnlyList<EvidenceManifestMissing> missing,
        DateTimeOffset createdAt) =>
        new(
            "BIÊN BẢN KẾT QUẢ HẬU KIỂM",
            "Hồ sơ kỹ thuật nội bộ, không phải văn bản công chứng, chứng thực",
            $"Hóa đơn {invoice.TemplateCode}{invoice.SerialCode} số {invoice.InvoiceNumber}, xuất lúc {FormatTime(createdAt)}",
            new[]
            {
                InvoiceSection(invoice),
                AuditSection(invoice, checks, createdAt),
                CertificateSection(checks),
                FileSection(files),
                RevocationSection(files, missing),
                LimitSection()
            });

    private static EvidenceReportSection InvoiceSection(Invoice invoice) => new(
        "1. Thông tin hóa đơn",
        new EvidenceReportField[]
        {
            new("Chiều hóa đơn", invoice.Direction == InvoiceDirection.INPUT ? "Đầu vào" : "Đầu ra"),
            new("Ký hiệu", $"{invoice.TemplateCode}{invoice.SerialCode}"),
            new("Số hóa đơn", invoice.InvoiceNumber),
            new("Ngày lập", invoice.IssueDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)),
            new("Mã của cơ quan thuế", Text(invoice.Mccqt)),
            new("Người bán", Text(invoice.SellerName)),
            new("MST người bán", Text(invoice.SellerTaxCode)),
            new("Người mua", Text(invoice.BuyerName)),
            new("MST người mua", Text(invoice.BuyerTaxCode)),
            new("Tiền chưa thuế", Money(invoice.TotalBeforeTax, invoice.CurrencyCode)),
            new("Tiền thuế GTGT", Money(invoice.TotalVat, invoice.CurrencyCode)),
            new("Tổng thanh toán", Money(invoice.TotalAmount, invoice.CurrencyCode)),
            new("Tình trạng hóa đơn", EvidenceText.LifecycleName(invoice.LifecycleStatus))
        },
        null,
        Array.Empty<string>());

    private static EvidenceReportSection AuditSection(Invoice invoice, IReadOnlyList<AuditCheck> checks, DateTimeOffset createdAt) => new(
        "2. Kết quả hậu kiểm đã lưu",
        new EvidenceReportField[]
        {
            new("Kết luận chung", EvidenceText.AuditStatusName(invoice.AuditStatus)),
            new("Lần hậu kiểm", checks.Count == 0 ? NotAvailable : string.Join(", ", checks.Select(c => c.RunNo).Distinct().Order())),
            new("Thời điểm hậu kiểm", checks.Count == 0 ? NotAvailable : FormatTime(checks.Max(c => c.CheckedAt))),
            new("Thời điểm xuất hồ sơ", FormatTime(createdAt))
        },
        new EvidenceReportTable(
            new[] { "Lớp kiểm tra", "Kết quả", "Lý do" },
            new[] { 0.27, 0.16, 0.57 },
            checks.Select(c => (IReadOnlyList<string>)new[]
            {
                EvidenceText.CheckName(c.CheckCode),
                EvidenceText.CheckStatus(c.Status),
                EvidenceText.Reason(c, EvidencePackService.ReadDetails(c.DetailsJson))
            }).ToList()),
        new[] { "Biên bản ghi lại kết quả đã lưu. Việc xuất hồ sơ không chạy lại hậu kiểm." });

    private static EvidenceReportSection CertificateSection(IReadOnlyList<AuditCheck> checks)
    {
        var signature = Details(checks, AuditCheckCode.SIGNATURE);
        var signingTime = Details(checks, AuditCheckCode.SIGNING_TIME);
        var chain = Details(checks, AuditCheckCode.CA_CHAIN);
        return new(
            "3. Chứng thư số của người ký",
            new EvidenceReportField[]
            {
                new("Chủ thể", Text(signature.GetValueOrDefault("certSubject"))),
                new("Số sê-ri", Text(signature.GetValueOrDefault("certSerialNumber"))),
                new("Dấu vân tay (SHA-1)", Text(signature.GetValueOrDefault("certThumbprint"))),
                new("Hiệu lực từ", TimeText(signature.GetValueOrDefault("certNotBeforeUtc") ?? signingTime.GetValueOrDefault("certNotBeforeUtc"))),
                new("Hiệu lực đến", TimeText(signature.GetValueOrDefault("certNotAfterUtc") ?? signingTime.GetValueOrDefault("certNotAfterUtc"))),
                new("Thời điểm ký", TimeText(signingTime.GetValueOrDefault("signingTimeUtc"))),
                new("Chuỗi chứng thư", Text(chain.GetValueOrDefault("chain")?.Replace(" -> ", " / ", StringComparison.Ordinal))),
                new("Kiểm tra thu hồi", RevocationText(chain.GetValueOrDefault("revocationCheck"))),
                new("Chi tiết thu hồi", Text(chain.GetValueOrDefault("revocationEvidence")))
            },
            null,
            Array.Empty<string>());
    }

    private static EvidenceReportSection FileSection(IReadOnlyList<EvidenceManifestFile> files) => new(
        "4. Tệp gốc trong hồ sơ",
        Array.Empty<EvidenceReportField>(),
        FileTable(files.Where(f => f.Kind != EvidenceFileKinds.Crl)),
        new[] { "Mã băm của chính biên bản này và của mọi tệp khác nằm trong manifest.json." });

    private static EvidenceReportSection RevocationSection(
        IReadOnlyList<EvidenceManifestFile> files,
        IReadOnlyList<EvidenceManifestMissing> missing)
    {
        var crls = files.Where(f => f.Kind == EvidenceFileKinds.Crl).ToList();
        var fields = crls.Select(f => new EvidenceReportField(
            f.Usage == EvidenceCrlUsages.UsedInAudit ? "CRL đã dùng khi hậu kiểm" : "CRL cùng nơi cấp, chưa rõ có được dùng",
            $"Nơi cấp {f.Crl!.Issuer}, số {f.Crl.Number ?? "không ghi"}, phát hành {FormatTime(f.Crl.ThisUpdateUtc)}"));
        return new(
            "5. Bằng chứng thu hồi và phần còn thiếu",
            fields.ToList(),
            crls.Count == 0 ? null : FileTable(crls),
            missing.Count == 0
                ? new[] { "Không ghi nhận phần còn thiếu." }
                : missing.Select(m => $"Còn thiếu: {m.Description}").ToList());
    }

    private static EvidenceReportSection LimitSection() => new(
        "6. Giới hạn của hồ sơ",
        Array.Empty<EvidenceReportField>(),
        null,
        new[]
        {
            "Mã băm SHA-256 giúp phát hiện tệp bị đổi so với manifest.json. Mã băm không chứng minh thời điểm tạo hồ sơ và không ngăn người có quyền tạo lại cả hồ sơ.",
            "Hồ sơ chưa có dấu thời gian độc lập và không phải chữ ký lưu trữ dài hạn theo chuẩn PAdES hoặc XAdES.",
            "Hệ thống chỉ lưu CRL dùng để kiểm tra chứng thư CA, không lưu CRL của chứng thư người ký và phản hồi OCSP."
        });

    private static EvidenceReportTable FileTable(IEnumerable<EvidenceManifestFile> files) => new(
        new[] { "Tệp", "Kích thước (byte)", "SHA-256" },
        new[] { 0.36, 0.18, 0.46 },
        files.Select(f => (IReadOnlyList<string>)new[]
        {
            f.Path,
            f.SizeBytes.ToString("#,##0", VietnameseNumbers),
            f.Sha256
        }).ToList());

    private static Dictionary<string, string> Details(IReadOnlyList<AuditCheck> checks, AuditCheckCode code) =>
        EvidencePackService.ReadDetails(checks.FirstOrDefault(c => c.CheckCode == code)?.DetailsJson);

    private static string RevocationText(string? value) => value switch
    {
        null or "" => NotAvailable,
        "VERIFIED" => "Đã kiểm tra, chưa bị thu hồi",
        "REVOKED" => "Đã bị thu hồi",
        "REVOKED_AFTER_SIGNING" => "Bị thu hồi sau thời điểm ký",
        "UNAVAILABLE" => "Chưa xác minh được vì không kết nối được máy chủ thu hồi",
        "INCONCLUSIVE" => "Dữ liệu thu hồi không đủ để kết luận",
        "DISABLED_BY_CONFIG" => "Không kiểm tra vì đang tắt trong cấu hình",
        _ => value
    };

    private static string Text(string? value) => string.IsNullOrWhiteSpace(value) ? NotAvailable : value.Trim();

    private static string Money(decimal value, string currency) => $"{value.ToString("#,##0.##", VietnameseNumbers)} {currency}";

    private static string TimeText(string? value) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)
            ? FormatTime(time)
            : Text(value);

    private static string FormatTime(DateTimeOffset value) =>
        value.ToOffset(VietnamOffset).ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture) + " (UTC+7)";
}
