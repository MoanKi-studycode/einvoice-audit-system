using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.Features.TaxRisk;
using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Application.Features.VatEstimate;

public static class VatEstimateCalculator
{
    public static VatEstimateResult Calculate(
        IReadOnlyCollection<VatEstimateInvoice> invoices,
        RiskSettings risk,
        VatMethod method,
        decimal carriedForwardVnd)
    {
        var scope = CashlessVoucherScope.Resolve(
            invoices.Where(invoice => invoice.AuditStatus != AuditStatus.INVALID).Select(invoice => invoice.ToRiskInvoice()),
            risk);
        var singleIds = scope.SingleInvoices.Select(invoice => invoice.Id).ToHashSet();
        var groupIds = scope.SameDayGroups.SelectMany(group => group).Select(invoice => invoice.Id).ToHashSet();

        var classified = invoices
            .Select(invoice => Classify(invoice, singleIds, groupIds))
            .ToList();
        var groups = Enum.GetValues<VatEstimateGroup>()
            .Select(group =>
            {
                var members = classified.Where(invoice => invoice.Group == group).ToList();
                return new VatEstimateGroupTotal(
                    group,
                    members.Count,
                    members.Sum(invoice => invoice.Invoice.TotalVatVnd ?? 0m),
                    members.Sum(invoice => invoice.Invoice.TotalAmountVnd ?? 0m));
            })
            .ToList();

        decimal Vat(VatEstimateGroup group) => groups.Single(total => total.Group == group).VatVnd;

        var output = Vat(VatEstimateGroup.OUTPUT);
        var eligible = Vat(VatEstimateGroup.ELIGIBLE);
        var confirmed = Vat(VatEstimateGroup.CONFIRMED);
        var pending = Vat(VatEstimateGroup.PENDING);
        var applicable = method == VatMethod.DEDUCTION;
        var difference = output - eligible - confirmed - carriedForwardVnd;
        var scenario = difference - pending;
        var warnings = classified.Count(invoice =>
            invoice.Invoice.AuditStatus == AuditStatus.WARNING &&
            invoice.Group is VatEstimateGroup.OUTPUT or VatEstimateGroup.ELIGIBLE or VatEstimateGroup.CONFIRMED);

        return new VatEstimateResult(
            Invoices: classified,
            Groups: groups,
            Applicable: applicable,
            OutputVatVnd: output,
            EligibleVatVnd: eligible,
            ConfirmedVatVnd: confirmed,
            PendingVatVnd: pending,
            ExcludedVatVnd: Vat(VatEstimateGroup.EXCLUDED),
            CarriedForwardVnd: carriedForwardVnd,
            DeductibleVatVnd: applicable ? eligible + confirmed : null,
            DifferenceVnd: applicable ? difference : null,
            PayableVnd: applicable ? Math.Max(difference, 0m) : null,
            CreditCarriedForwardVnd: applicable ? Math.Max(-difference, 0m) : null,
            ScenarioDifferenceVnd: applicable ? scenario : null,
            ScenarioPayableVnd: applicable ? Math.Max(scenario, 0m) : null,
            ScenarioCreditCarriedForwardVnd: applicable ? Math.Max(-scenario, 0m) : null,
            WarningInvoiceCount: warnings);
    }

    private static ClassifiedVatInvoice Classify(
        VatEstimateInvoice invoice,
        IReadOnlySet<Guid> singleIds,
        IReadOnlySet<Guid> groupIds)
    {
        var (group, reason) = invoice.Direction == InvoiceDirection.OUTPUT
            ? ClassifyOutput(invoice)
            : ClassifyInput(invoice, singleIds, groupIds);
        return new ClassifiedVatInvoice(invoice, group, reason);
    }

    private static (VatEstimateGroup, VatEstimateReason) ClassifyOutput(VatEstimateInvoice invoice) =>
        invoice.AuditStatus == AuditStatus.INVALID
            ? (VatEstimateGroup.OUTPUT_EXCLUDED, VatEstimateReason.INVALID)
            : Unevaluated(invoice, checkDecree181: false) is { } reason
                ? (VatEstimateGroup.UNEVALUATED, reason)
                : (VatEstimateGroup.OUTPUT, VatEstimateReason.OUTPUT);

    private static (VatEstimateGroup, VatEstimateReason) ClassifyInput(
        VatEstimateInvoice invoice,
        IReadOnlySet<Guid> singleIds,
        IReadOnlySet<Guid> groupIds)
    {
        if (invoice.AuditStatus == AuditStatus.INVALID)
        {
            return (VatEstimateGroup.EXCLUDED, VatEstimateReason.INVALID);
        }

        if (Unevaluated(invoice, checkDecree181: true) is { } unevaluated)
        {
            return (VatEstimateGroup.UNEVALUATED, unevaluated);
        }

        var voucherReason = singleIds.Contains(invoice.Id)
            ? VatEstimateReason.SINGLE_OVER_THRESHOLD
            : groupIds.Contains(invoice.Id)
                ? VatEstimateReason.SAME_DAY_GROUP
                : (VatEstimateReason?)null;

        return voucherReason switch
        {
            null => (VatEstimateGroup.ELIGIBLE, VatEstimateReason.BELOW_THRESHOLD),
            { } needed => invoice.PaymentConfirmation switch
            {
                PaymentConfirmationStatus.CONFIRMED_NON_CASH => (VatEstimateGroup.CONFIRMED, needed),
                PaymentConfirmationStatus.CONFIRMED_CASH => (VatEstimateGroup.EXCLUDED, VatEstimateReason.CASH_CONFIRMED),
                _ => (VatEstimateGroup.PENDING, needed)
            }
        };
    }

    private static VatEstimateReason? Unevaluated(VatEstimateInvoice invoice, bool checkDecree181) =>
        invoice.TotalVatVnd is null || invoice.TotalAmountVnd is null
            ? VatEstimateReason.AMOUNT_NOT_CONVERTED
            : invoice.AuditStatus == AuditStatus.PENDING_XML
                ? VatEstimateReason.PENDING_XML
                : invoice.AuditStatus == AuditStatus.MANUAL_REVIEW
                    ? VatEstimateReason.MANUAL_REVIEW
                    : checkDecree181 && invoice.IssueDate < LegalBasisCatalog.Decree181EffectiveFrom
                        ? VatEstimateReason.BEFORE_DECREE_181
                        : null;
}
