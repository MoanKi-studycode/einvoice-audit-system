using System.Globalization;
using EInvoiceAudit.Application.Common.Calendar;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.Common.Text;
using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Application.Features.TaxRisk;

public static class TaxRiskRules
{
    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);
    private static readonly NumberFormatInfo VietnameseNumbers = new() { NumberGroupSeparator = ".", NumberDecimalSeparator = "," };

    public static IReadOnlyList<RiskFinding> FindCashlessRisks(IEnumerable<RiskInvoice> invoices, RiskSettings settings) =>
        invoices
            .Where(invoice => IsCashlessScope(invoice) && invoice.TotalAmountVnd >= settings.CashlessThresholdVnd)
            .Where(invoice => invoice.PaymentMethodKind != PaymentMethodKind.NON_CASH)
            .Select(invoice => BuildCashlessFinding(invoice, settings.CashlessThresholdVnd))
            .ToList();

    public static IReadOnlyList<RiskFinding> FindSameDaySplits(IEnumerable<RiskInvoice> invoices, RiskSettings settings) =>
        invoices
            .Where(invoice => IsCashlessScope(invoice) && invoice.TotalAmountVnd < settings.CashlessThresholdVnd)
            .GroupBy(invoice => (Seller: TaxCodeNormalizer.Normalize(invoice.SellerTaxCode), invoice.IssueDate))
            .Where(group => group.Key.Seller is not null && group.Sum(invoice => invoice.TotalAmountVnd) >= settings.CashlessThresholdVnd)
            .Select(group => group.Where(invoice => invoice.TotalAmountVnd != 0m).OrderBy(invoice => invoice.InvoiceNumber, StringComparer.Ordinal).ToList())
            .Where(group => group.Count(invoice => invoice.TotalAmountVnd > 0m) >= 2)
            .Select(group => BuildSplitFinding(group, settings.CashlessThresholdVnd))
            .ToList();

    public static IReadOnlyList<RiskFinding> FindLateSignings(IEnumerable<RiskInvoice> invoices, RiskSettings settings)
    {
        var findings = new List<RiskFinding>();
        foreach (var invoice in invoices.Where(IsSigningDeadlineScope))
        {
            if (invoice.SigningTime is not { } signingTime)
            {
                continue;
            }

            var signedDate = DateOnly.FromDateTime(signingTime.ToOffset(VietnamOffset).DateTime);
            var deadline = WorkingDayCalendar.NextWorkingDay(invoice.IssueDate, settings.WorkingWeek, settings.PublicHolidays);
            if (signedDate > deadline)
            {
                findings.Add(BuildLateSigningFinding(invoice, signedDate, deadline));
            }
        }

        return findings;
    }

    public static IReadOnlyList<RiskFinding> FindCancelled(IEnumerable<RiskInvoice> invoices) =>
        invoices
            .Where(invoice => invoice.CancelledSource.HasValue && invoice.IssueDate >= LegalBasisCatalog.Decree70EffectiveFrom)
            .Select(BuildCancelledFinding)
            .ToList();

    public static bool IsCashlessScope(RiskInvoice invoice) =>
        invoice.Direction == InvoiceDirection.INPUT && invoice.IssueDate >= LegalBasisCatalog.Decree181EffectiveFrom;

    public static bool IsSigningDeadlineScope(RiskInvoice invoice) =>
        invoice.IssueDate >= LegalBasisCatalog.Decree70EffectiveFrom;

    private static RiskFinding BuildCashlessFinding(RiskInvoice invoice, decimal threshold)
    {
        var isCash = invoice.PaymentMethodKind == PaymentMethodKind.CASH;
        var amount = invoice.TotalAmountVnd!.Value;
        return CreateFinding(
            RiskRule.TAX_CASHLESS_SINGLE,
            isCash ? RiskSeverity.HIGH : RiskSeverity.INFO,
            isCash
                ? $"Hóa đơn {Money(amount)} ghi thanh toán bằng tiền mặt, trong khi từ {Money(threshold)} cần chứng từ thanh toán không dùng tiền mặt để khấu trừ thuế GTGT đầu vào."
                : $"Hóa đơn {Money(amount)}, từ ngưỡng {Money(threshold)}. Chưa xác định được hình thức thanh toán thực tế, cần kiểm tra chứng từ ngân hàng.",
            new[] { invoice },
            ("totalAmountVnd", Number(amount)),
            ("thresholdVnd", Number(threshold)),
            ("paymentMethodKind", invoice.PaymentMethodKind.ToString()));
    }

    private static RiskFinding BuildSplitFinding(IReadOnlyList<RiskInvoice> group, decimal threshold)
    {
        var total = group.Sum(invoice => invoice.TotalAmountVnd!.Value);
        var kinds = group.Select(invoice => invoice.PaymentMethodKind).ToHashSet();
        var severity = kinds.Contains(PaymentMethodKind.CASH)
            ? RiskSeverity.HIGH
            : kinds.Contains(PaymentMethodKind.MIXED) || kinds.Contains(PaymentMethodKind.UNKNOWN)
                ? RiskSeverity.MEDIUM
                : RiskSeverity.INFO;

        return CreateFinding(
            RiskRule.TAX_SPLIT_INVOICE_DAY,
            severity,
            $"{group.Count} hóa đơn của cùng người bán trong ngày {Date(group[0].IssueDate)}, mỗi tờ dưới {Money(threshold)} nhưng tổng {Money(total)}. Cần có chứng từ thanh toán không dùng tiền mặt để khấu trừ thuế GTGT đầu vào.",
            group,
            ("invoiceCount", group.Count.ToString(CultureInfo.InvariantCulture)),
            ("totalAmountVnd", Number(total)),
            ("thresholdVnd", Number(threshold)));
    }

    private static RiskFinding BuildLateSigningFinding(RiskInvoice invoice, DateOnly signedDate, DateOnly deadline) =>
        CreateFinding(
            RiskRule.TAX_LATE_SIGNING,
            RiskSeverity.MEDIUM,
            $"Lập ngày {Date(invoice.IssueDate)} nhưng ký số ngày {Date(signedDate)}, sau ngày làm việc tiếp theo là {Date(deadline)}. Không áp dụng nếu dữ liệu được gửi theo bảng tổng hợp; tệp XML không cho biết điều này.",
            new[] { invoice },
            ("issueDate", IsoDate(invoice.IssueDate)),
            ("signedDate", IsoDate(signedDate)),
            ("signingDeadline", IsoDate(deadline)));

    private static RiskFinding BuildCancelledFinding(RiskInvoice invoice) =>
        CreateFinding(
            RiskRule.TAX_POST_2025_CANCELLED,
            RiskSeverity.MEDIUM,
            (invoice.CancelledSource == CancelledSource.GDT_RECONCILIATION
                ? "Đối chiếu Cổng Thuế ghi nhận hóa đơn đã hủy. "
                : "Hệ thống ghi nhận hóa đơn đã hủy. ") +
            "Quy định áp dụng cho hóa đơn lập sai là điều chỉnh hoặc thay thế, nên cần kiểm tra hồ sơ xử lý và hóa đơn liên quan.",
            new[] { invoice },
            ("cancelledSource", invoice.CancelledSource!.Value.ToString()));

    private static RiskFinding CreateFinding(
        RiskRule rule,
        RiskSeverity severity,
        string message,
        IReadOnlyList<RiskInvoice> invoices,
        params (string Name, string Value)[] metrics) =>
        new(
            rule,
            severity,
            message,
            invoices,
            metrics.ToDictionary(metric => metric.Name, metric => metric.Value, StringComparer.Ordinal),
            LegalBasisCatalog.Resolve(rule, invoices[0].IssueDate));

    private static string Money(decimal value) => value.ToString("#,##0.##", VietnameseNumbers) + " đồng";

    private static string Number(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static string Date(DateOnly value) => value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    private static string IsoDate(DateOnly value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
