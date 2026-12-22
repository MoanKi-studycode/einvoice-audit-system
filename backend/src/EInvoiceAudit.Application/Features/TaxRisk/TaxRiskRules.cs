using System.Globalization;
using EInvoiceAudit.Application.Common.Calendar;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Application.Features.TaxRisk;

public static class TaxRiskRules
{
    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);

    public static IReadOnlyList<RiskFinding> FindCashlessRisks(IEnumerable<RiskInvoice> invoices, RiskSettings settings) =>
        CashlessVoucherScope.Resolve(invoices, settings).SingleInvoices
            .Where(invoice => invoice.PaymentConfirmation != PaymentConfirmationStatus.CONFIRMED_NON_CASH)
            .Where(invoice => IsConfirmedCash(invoice) || invoice.PaymentMethodKind != PaymentMethodKind.NON_CASH)
            .Select(invoice => BuildCashlessFinding(invoice, settings.CashlessThresholdVnd))
            .ToList();

    public static IReadOnlyList<RiskFinding> FindSameDaySplits(IEnumerable<RiskInvoice> invoices, RiskSettings settings) =>
        CashlessVoucherScope.Resolve(invoices, settings).SameDayGroups
            .Select(group => (Group: group, Open: group
                .Where(invoice => invoice.PaymentConfirmation != PaymentConfirmationStatus.CONFIRMED_NON_CASH)
                .ToList()))
            .Where(split => split.Open.Count > 0)
            .Select(split => BuildSplitFinding(split.Group, split.Open, settings.CashlessThresholdVnd))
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

    private static bool IsConfirmedCash(RiskInvoice invoice) =>
        invoice.PaymentConfirmation == PaymentConfirmationStatus.CONFIRMED_CASH;

    private static bool IsCash(RiskInvoice invoice) =>
        IsConfirmedCash(invoice) || invoice.PaymentMethodKind == PaymentMethodKind.CASH;

    private static RiskFinding BuildCashlessFinding(RiskInvoice invoice, decimal threshold)
    {
        var amount = invoice.TotalAmountVnd!.Value;
        return CreateFinding(
            RiskRule.TAX_CASHLESS_SINGLE,
            IsCash(invoice) ? RiskSeverity.HIGH : RiskSeverity.INFO,
            IsConfirmedCash(invoice)
                ? $"Hóa đơn {RiskFormat.Money(amount)} được kế toán xác nhận đã trả bằng tiền mặt, trong khi từ {RiskFormat.Money(threshold)} cần chứng từ thanh toán không dùng tiền mặt để khấu trừ thuế GTGT đầu vào."
                : IsCash(invoice)
                ? $"Hóa đơn {RiskFormat.Money(amount)} ghi thanh toán bằng tiền mặt, trong khi từ {RiskFormat.Money(threshold)} cần chứng từ thanh toán không dùng tiền mặt để khấu trừ thuế GTGT đầu vào."
                : $"Hóa đơn {RiskFormat.Money(amount)}, từ ngưỡng {RiskFormat.Money(threshold)}. Chưa xác định được hình thức thanh toán thực tế, cần kiểm tra chứng từ ngân hàng.",
            new[] { invoice },
            ("totalAmountVnd", RiskFormat.Number(amount)),
            ("thresholdVnd", RiskFormat.Number(threshold)),
            ("paymentMethodKind", invoice.PaymentMethodKind.ToString()));
    }

    private static RiskFinding BuildSplitFinding(IReadOnlyList<RiskInvoice> group, IReadOnlyList<RiskInvoice> open, decimal threshold)
    {
        var total = group.Sum(invoice => invoice.TotalAmountVnd!.Value);
        var kinds = open.Select(invoice => IsConfirmedCash(invoice) ? PaymentMethodKind.CASH : invoice.PaymentMethodKind).ToHashSet();
        var severity = kinds.Contains(PaymentMethodKind.CASH)
            ? RiskSeverity.HIGH
            : kinds.Contains(PaymentMethodKind.MIXED) || kinds.Contains(PaymentMethodKind.UNKNOWN)
                ? RiskSeverity.MEDIUM
                : RiskSeverity.INFO;
        var confirmed = group.Count - open.Count;
        var message = $"{group.Count} hóa đơn của cùng người bán trong ngày {RiskFormat.Date(group[0].IssueDate)}, mỗi tờ dưới {RiskFormat.Money(threshold)} nhưng tổng {RiskFormat.Money(total)}. Cần có chứng từ thanh toán không dùng tiền mặt để khấu trừ thuế GTGT đầu vào.";

        return CreateFinding(
            RiskRule.TAX_SPLIT_INVOICE_DAY,
            severity,
            confirmed == 0 ? message : $"{message} Đã xác nhận chứng từ cho {confirmed} tờ, còn {open.Count} tờ cần kiểm tra.",
            open,
            ("invoiceCount", group.Count.ToString(CultureInfo.InvariantCulture)),
            ("totalAmountVnd", RiskFormat.Number(total)),
            ("thresholdVnd", RiskFormat.Number(threshold)));
    }

    private static RiskFinding BuildLateSigningFinding(RiskInvoice invoice, DateOnly signedDate, DateOnly deadline) =>
        CreateFinding(
            RiskRule.TAX_LATE_SIGNING,
            RiskSeverity.MEDIUM,
            $"Lập ngày {RiskFormat.Date(invoice.IssueDate)} nhưng ký số ngày {RiskFormat.Date(signedDate)}, sau ngày làm việc tiếp theo là {RiskFormat.Date(deadline)}. Không áp dụng nếu dữ liệu được gửi theo bảng tổng hợp; tệp XML không cho biết điều này.",
            new[] { invoice },
            ("issueDate", RiskFormat.IsoDate(invoice.IssueDate)),
            ("signedDate", RiskFormat.IsoDate(signedDate)),
            ("signingDeadline", RiskFormat.IsoDate(deadline)));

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
}
