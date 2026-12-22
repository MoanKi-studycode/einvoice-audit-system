using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.Common.Text;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Domain.Common;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace EInvoiceAudit.Application.Features.Invoices;

internal static class InvoiceAuditPersistenceHelper
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public const string ManualReviewSellerPlaceholder = "UNKNOWN";
    public const string ManualReviewSerialPlaceholder = "MANUAL";
    public const string ManualReviewNumberPrefix = "MR-";

    private const int MinimumIdentifyingLookupCodeLength = 10;

    public static string ComputeSha256Hex(byte[] content) =>
        Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();

    public static bool IsManualPlaceholder(Invoice invoice) =>
        string.Equals(invoice.SellerTaxCode, ManualReviewSellerPlaceholder, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(invoice.SerialCode, ManualReviewSerialPlaceholder, StringComparison.OrdinalIgnoreCase) ||
        invoice.InvoiceNumber.StartsWith(ManualReviewNumberPrefix, StringComparison.OrdinalIgnoreCase);

    public static string NormalizeInvoiceNumberForCompare(string? number)
    {
        if (string.IsNullOrWhiteSpace(number))
        {
            return string.Empty;
        }

        var trimmed = number.Trim().TrimStart('0');
        return trimmed.Length == 0 ? "0" : trimmed.ToUpperInvariant();
    }

    public static bool KeysMatch(
        string sellerTaxA,
        string? templateA,
        string serialA,
        string numberA,
        string sellerTaxB,
        string? templateB,
        string serialB,
        string numberB)
    {
        if (!TaxCodeNormalizer.AreEquivalent(sellerTaxA, sellerTaxB, allowBranchMatch: false))
        {
            return false;
        }

        if (!string.Equals(
                NormalizeInvoiceNumberForCompare(numberA),
                NormalizeInvoiceNumberForCompare(numberB),
                StringComparison.Ordinal))
        {
            return false;
        }

        return SerialsMatch(templateA, serialA, templateB, serialB) && TemplatesMatch(templateA, templateB);
    }

    private static bool IsLookupMatchConsistent(
        Invoice candidate,
        string? sellerTaxCode,
        string? templateCode,
        string? serialCode,
        string? invoiceNumber)
    {
        var candidateSellerKnown = !string.Equals(candidate.SellerTaxCode, ManualReviewSellerPlaceholder, StringComparison.OrdinalIgnoreCase);
        if (candidateSellerKnown && !string.IsNullOrWhiteSpace(sellerTaxCode) &&
            !TaxCodeNormalizer.AreEquivalent(candidate.SellerTaxCode, sellerTaxCode, allowBranchMatch: false))
        {
            return false;
        }

        var candidateNumberKnown = !candidate.InvoiceNumber.StartsWith(ManualReviewNumberPrefix, StringComparison.OrdinalIgnoreCase);
        if (candidateNumberKnown && !string.IsNullOrWhiteSpace(invoiceNumber) &&
            !string.Equals(
                NormalizeInvoiceNumberForCompare(candidate.InvoiceNumber),
                NormalizeInvoiceNumberForCompare(invoiceNumber),
                StringComparison.Ordinal))
        {
            return false;
        }

        var candidateSerialKnown = !string.Equals(candidate.SerialCode, ManualReviewSerialPlaceholder, StringComparison.OrdinalIgnoreCase);
        if (candidateSerialKnown && !string.IsNullOrWhiteSpace(serialCode) &&
            !SerialsMatch(candidate.TemplateCode, candidate.SerialCode, templateCode, serialCode))
        {
            return false;
        }

        return TemplatesMatch(candidate.TemplateCode, templateCode);
    }

    private static bool SerialsMatch(string? templateA, string serialA, string? templateB, string serialB)
    {
        var normSerialA = serialA.Trim().ToUpperInvariant();
        var normSerialB = serialB.Trim().ToUpperInvariant();
        var normTplA = (templateA ?? string.Empty).Trim().ToUpperInvariant();
        var normTplB = (templateB ?? string.Empty).Trim().ToUpperInvariant();

        return
            string.Equals(normSerialA, normSerialB, StringComparison.Ordinal) ||
            string.Equals(normSerialA, $"{normTplB}{normSerialB}", StringComparison.Ordinal) ||
            string.Equals($"{normTplA}{normSerialA}", normSerialB, StringComparison.Ordinal);
    }

    private static bool TemplatesMatch(string? templateA, string? templateB)
    {
        var normTplA = (templateA ?? string.Empty).Trim().ToUpperInvariant();
        var normTplB = (templateB ?? string.Empty).Trim().ToUpperInvariant();
        if (!string.IsNullOrEmpty(normTplA) && !string.IsNullOrEmpty(normTplB) &&
            !string.Equals(normTplA, "0", StringComparison.Ordinal) &&
            !string.Equals(normTplB, "0", StringComparison.Ordinal))
        {
            return string.Equals(normTplA, normTplB, StringComparison.Ordinal);
        }

        return true;
    }

    public static async Task<Invoice?> FindMatchingActiveInvoiceAsync(
        IAppDbContext dbContext,
        Guid companyId,
        string? sellerTaxCode,
        string? templateCode,
        string? serialCode,
        string? invoiceNumber,
        string? lookupCode,
        Guid? excludeInvoiceId = null,
        CancellationToken cancellationToken = default)
    {
        var query = dbContext.Invoices
            .Include(i => i.Items)
            .Include(i => i.Files)
            .Include(i => i.AuditChecks)
            .Where(i => i.CompanyId == companyId && !i.Deleted);

        if (excludeInvoiceId.HasValue)
        {
            var excludeId = excludeInvoiceId.Value;
            query = query.Where(i => i.Id != excludeId);
        }

        if (!string.IsNullOrWhiteSpace(lookupCode))
        {
            var trimmedLookup = lookupCode.Trim();
            var lookupCandidates = await query
                .Where(i => i.LookupCode != null && i.LookupCode == trimmedLookup)
                .ToListAsync(cancellationToken);
            var byLookup = lookupCandidates.FirstOrDefault(candidate =>
                IsLookupMatchConsistent(candidate, sellerTaxCode, templateCode, serialCode, invoiceNumber));
            if (byLookup is not null)
            {
                return byLookup;
            }
        }

        var normSeller = TaxCodeNormalizer.Normalize(sellerTaxCode);
        if (normSeller is null || string.IsNullOrWhiteSpace(serialCode) || string.IsNullOrWhiteSpace(invoiceNumber))
        {
            return null;
        }

        var numberSuffix = NormalizeInvoiceNumberForCompare(invoiceNumber);
        var candidateKeys = await query
            .AsNoTracking()
            .Where(i => i.SellerTaxCode == normSeller && i.InvoiceNumber.Trim().ToUpper().EndsWith(numberSuffix))
            .Select(i => new { i.Id, i.SellerTaxCode, i.TemplateCode, i.SerialCode, i.InvoiceNumber })
            .ToListAsync(cancellationToken);

        var match = candidateKeys.FirstOrDefault(candidate =>
            KeysMatch(
                candidate.SellerTaxCode,
                candidate.TemplateCode,
                candidate.SerialCode,
                candidate.InvoiceNumber,
                normSeller,
                templateCode,
                serialCode,
                invoiceNumber));

        return match is null
            ? null
            : await query.FirstOrDefaultAsync(i => i.Id == match.Id, cancellationToken);
    }

    public static async Task<Invoice?> FindInvoiceIdentifiedByLookupCodeAsync(
        IAppDbContext dbContext,
        Guid companyId,
        string? lookupCode,
        bool hasXml,
        CancellationToken cancellationToken = default)
    {
        var trimmedLookup = lookupCode?.Trim() ?? string.Empty;
        if (trimmedLookup.Length < MinimumIdentifyingLookupCodeLength)
        {
            return null;
        }

        var candidates = await dbContext.Invoices
            .Include(i => i.Items)
            .Include(i => i.Files)
            .Include(i => i.AuditChecks)
            .Where(i => i.CompanyId == companyId &&
                        !i.Deleted &&
                        i.LookupCode == trimmedLookup &&
                        i.Files.Any(f => !f.Deleted && f.FileType == InvoiceFileType.XML) == hasXml)
            .Take(2)
            .ToListAsync(cancellationToken);

        return candidates.Count == 1 ? candidates[0] : null;
    }

    public static void ApplyParsedXmlToInvoice(Invoice invoice, XmlAuditResult auditResult, InvoiceDirection? overrideDirection = null)
    {
        var parsed = auditResult.Invoice;

        if (overrideDirection.HasValue)
        {
            invoice.Direction = overrideDirection.Value;
        }

        invoice.InvoiceType = Truncate(parsed.InvoiceType, 150);
        invoice.TemplateCode = Truncate(parsed.TemplateCode.Trim().ToUpperInvariant(), 10) ?? "1";
        invoice.SerialCode = Truncate(parsed.SerialCode.Trim().ToUpperInvariant(), 20) ?? string.Empty;
        invoice.InvoiceNumber = Truncate(parsed.InvoiceNumber.Trim(), 20) ?? string.Empty;
        invoice.IssueDate = parsed.IssueDate;
        invoice.SigningTime = auditResult.SigningTimeUtc;
        invoice.PaymentMethod = Truncate(parsed.PaymentMethod, Invoice.PaymentMethodMaxLength);
        invoice.Mccqt = Truncate(parsed.Mccqt, 50);
        invoice.LookupCode = Truncate(parsed.LookupCode, 100) ?? invoice.LookupCode;
        invoice.SellerTaxCode = Truncate(TaxCodeNormalizer.Normalize(parsed.Seller.TaxCode) ?? parsed.Seller.TaxCode?.Trim() ?? string.Empty, 14) ?? string.Empty;
        invoice.SellerName = Truncate(parsed.Seller.Name?.Trim(), 255) ?? string.Empty;
        invoice.SellerAddress = parsed.Seller.Address;
        invoice.SellerBankAccount = Truncate(parsed.Seller.BankAccount, 50);
        invoice.BuyerTaxCode = Truncate(TaxCodeNormalizer.Normalize(parsed.Buyer.TaxCode) ?? parsed.Buyer.TaxCode?.Trim(), 14);
        invoice.BuyerName = Truncate(parsed.Buyer.Name?.Trim(), 255);
        invoice.BuyerAddress = parsed.Buyer.Address;
        invoice.CurrencyCode = Truncate(VndCurrencyConverter.NormalizeCurrencyCode(parsed.CurrencyCode), 10)!;
        invoice.ExchangeRate = VndCurrencyConverter.ResolveStoredRate(invoice.CurrencyCode, parsed.ExchangeRate);
        invoice.TotalBeforeTax = parsed.Totals.TotalBeforeTax ?? parsed.Items.Sum(x => x.LineTotal ?? 0m);
        invoice.TotalDiscount = parsed.Totals.TotalDiscount ?? parsed.Items.Sum(x => x.DiscountAmount ?? 0m);
        invoice.TotalVat = parsed.Totals.TotalVat ?? parsed.Items.Sum(x => x.VatAmount ?? 0m);
        invoice.TotalAmount = parsed.Totals.TotalAmount ?? (invoice.TotalBeforeTax - invoice.TotalDiscount + invoice.TotalVat);
        NumericLimits.EnsureStorable(invoice.TotalBeforeTax, NumericLimits.MaxAmount, nameof(invoice.TotalBeforeTax));
        NumericLimits.EnsureStorable(invoice.TotalDiscount, NumericLimits.MaxAmount, nameof(invoice.TotalDiscount));
        NumericLimits.EnsureStorable(invoice.TotalVat, NumericLimits.MaxAmount, nameof(invoice.TotalVat));
        NumericLimits.EnsureStorable(invoice.TotalAmount, NumericLimits.MaxAmount, nameof(invoice.TotalAmount));
        invoice.RelatedInvoiceRef = auditResult.RelatedInvoiceDirective?.RelatedInvoiceRefJson;
        invoice.RecalculateVndTotals();
    }

    public static List<InvoiceItem> BuildInvoiceItems(Guid invoiceId, ParsedInvoice parsed)
    {
        return parsed.Items.Select(item => new InvoiceItem
        {
            InvoiceId = invoiceId,
            LineNo = item.LineNo,
            Nature = item.Nature,
            ItemCode = Truncate(item.ItemCode, 50),
            ItemName = Truncate(string.IsNullOrWhiteSpace(item.ItemName) ? "(Không tên)" : item.ItemName.Trim(), 500)!,
            Unit = Truncate(item.Unit, 50),
            Quantity = item.Quantity ?? 0m,
            UnitPrice = item.UnitPrice ?? 0m,
            DiscountAmount = item.DiscountAmount ?? 0m,
            VatRate = Truncate(item.VatRate, 20),
            VatAmount = item.VatAmount ?? 0m,
            LineTotal = item.LineTotal ?? 0m
        }).ToList();
    }

    public static List<AuditCheck> BuildAuditCheckEntities(
        Guid invoiceId,
        IEnumerable<AuditCheckResult> results,
        SignerCertificateInfo? sellerCertificate = null)
    {
        var now = DateTimeOffset.UtcNow;
        var list = new List<AuditCheck>();

        foreach (var check in results)
        {
            Dictionary<string, string?>? mergedDetails = check.Details is null
                ? null
                : new Dictionary<string, string?>(check.Details, StringComparer.Ordinal);

            if (check.Code == AuditCheckCode.SIGNATURE && sellerCertificate is not null)
            {
                mergedDetails ??= new Dictionary<string, string?>(StringComparer.Ordinal);
                mergedDetails["certThumbprint"] = sellerCertificate.Thumbprint;
                mergedDetails["certSerialNumber"] = sellerCertificate.SerialNumber;
                mergedDetails["certSubject"] = sellerCertificate.Subject;
                mergedDetails["certCommonName"] = sellerCertificate.CommonName;
                mergedDetails["certNotBeforeUtc"] = sellerCertificate.NotBeforeUtc.ToString("O", CultureInfo.InvariantCulture);
                mergedDetails["certNotAfterUtc"] = sellerCertificate.NotAfterUtc.ToString("O", CultureInfo.InvariantCulture);
            }

            list.Add(new AuditCheck
            {
                InvoiceId = invoiceId,
                CheckCode = check.Code,
                Status = check.Status,
                Message = check.Message,
                DetailsJson = mergedDetails is { Count: > 0 } ? JsonSerializer.Serialize(mergedDetails, JsonOptions) : null,
                CheckedAt = now
            });
        }

        return list;
    }

    public static async Task<int> NextAuditRunNoAsync(
        IAppDbContext dbContext,
        Guid invoiceId,
        CancellationToken cancellationToken)
    {
        var lastRunNo = await dbContext.AuditChecks
            .IgnoreQueryFilters()
            .Where(check => check.InvoiceId == invoiceId)
            .MaxAsync(check => (int?)check.RunNo, cancellationToken);

        return (lastRunNo ?? 0) + 1;
    }

    public static async Task SupersedeAuditRecordsAsync(
        IAppDbContext dbContext,
        Invoice invoice,
        IReadOnlyCollection<AuditCheck> newChecks,
        Func<AuditCheck, bool> supersededChecks,
        IReadOnlyCollection<InvoiceItem>? replacementItems,
        CancellationToken cancellationToken)
    {
        var runNo = await NextAuditRunNoAsync(dbContext, invoice.Id, cancellationToken);

        foreach (var check in invoice.ActiveAuditChecks.Where(supersededChecks).ToList())
        {
            check.MarkDeleted();
        }

        if (replacementItems is not null)
        {
            foreach (var item in invoice.ActiveItems.ToList())
            {
                item.MarkDeleted();
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        foreach (var check in newChecks)
        {
            check.RunNo = runNo;
            dbContext.AuditChecks.Add(check);
            if (!invoice.AuditChecks.Contains(check))
            {
                invoice.AuditChecks.Add(check);
            }
        }

        foreach (var item in replacementItems ?? Array.Empty<InvoiceItem>())
        {
            dbContext.InvoiceItems.Add(item);
            if (!invoice.Items.Contains(item))
            {
                invoice.Items.Add(item);
            }
        }
    }

    public static AuditStatus ComputeOverallStatus(IEnumerable<AuditCheck> checks, bool hasXml, bool hasValidKey = true)
    {
        if (!hasXml)
        {
            return hasValidKey ? AuditStatus.PENDING_XML : AuditStatus.MANUAL_REVIEW;
        }

        var hasWarningOrUnverified = false;
        foreach (var check in checks)
        {
            if (check.Status == AuditCheckStatus.FAIL)
            {
                return AuditStatus.INVALID;
            }

            if (check.Status is AuditCheckStatus.WARNING or AuditCheckStatus.UNVERIFIED_EXTERNAL)
            {
                hasWarningOrUnverified = true;
            }
        }

        return hasWarningOrUnverified ? AuditStatus.WARNING : AuditStatus.VERIFIED;
    }

    public static InvoiceDetailDto MapToDetailDto(
        Invoice invoice,
        IDataMaskingService maskingService,
        bool shouldMask)
    {
        string? lookupHint = null;
        if (invoice.AuditStatus == AuditStatus.PENDING_XML)
        {
            lookupHint = string.IsNullOrWhiteSpace(invoice.LookupCode)
                ? "Chưa có tệp XML gốc. Vui lòng tải XML từ cổng tra cứu nhà cung cấp hoặc https://hoadondientu.gdt.gov.vn và đính kèm."
                : $"Chưa có tệp XML gốc. Mã tra cứu: {invoice.LookupCode}. Vui lòng tải XML từ cổng nhà cung cấp hoặc https://hoadondientu.gdt.gov.vn.";
        }
        else if (invoice.AuditStatus == AuditStatus.MANUAL_REVIEW)
        {
            lookupHint = "PDF dạng ảnh/scan không đọc được văn bản tự động. Vui lòng nhập khóa hóa đơn thủ công (PATCH /manual-key) hoặc đính kèm XML gốc.";
        }

        return new InvoiceDetailDto(
            Id: invoice.Id,
            CompanyId: invoice.CompanyId,
            Direction: invoice.Direction.ToString(),
            InvoiceType: invoice.InvoiceType,
            TemplateCode: invoice.TemplateCode,
            SerialCode: invoice.SerialCode,
            InvoiceNumber: invoice.InvoiceNumber,
            IssueDate: invoice.IssueDate,
            SigningTime: invoice.SigningTime,
            Mccqt: invoice.Mccqt,
            LookupCode: invoice.LookupCode,
            SellerTaxCode: maskingService.MaskTaxCode(invoice.SellerTaxCode, shouldMask) ?? invoice.SellerTaxCode,
            SellerName: invoice.SellerName,
            SellerAddress: invoice.SellerAddress,
            SellerBankAccount: maskingService.MaskBankAccount(invoice.SellerBankAccount, shouldMask),
            BuyerTaxCode: maskingService.MaskTaxCode(invoice.BuyerTaxCode, shouldMask),
            BuyerName: invoice.BuyerName,
            BuyerAddress: invoice.BuyerAddress,
            CurrencyCode: invoice.CurrencyCode,
            ExchangeRate: invoice.ExchangeRate,
            PaymentMethod: invoice.PaymentMethod,
            PaymentMethodKind: PaymentMethodClassifier.Classify(invoice.PaymentMethod).ToString(),
            TotalBeforeTax: invoice.TotalBeforeTax,
            TotalDiscount: invoice.TotalDiscount,
            TotalVat: invoice.TotalVat,
            TotalAmount: invoice.TotalAmount,
            TotalBeforeTaxVnd: invoice.TotalBeforeTaxVnd,
            TotalDiscountVnd: invoice.TotalDiscountVnd,
            TotalVatVnd: invoice.TotalVatVnd,
            TotalAmountVnd: invoice.TotalAmountVnd,
            LifecycleStatus: invoice.LifecycleStatus.ToString(),
            RelatedInvoiceRef: invoice.RelatedInvoiceRef,
            AuditStatus: invoice.AuditStatus.ToString(),
            LookupPortalHint: lookupHint,
            CreatedAt: invoice.CreatedDate,
            UpdatedAt: invoice.UpdatedDate ?? invoice.CreatedDate,
            Items: invoice.ActiveItems
                .OrderBy(i => i.LineNo)
                .Select(i => new InvoiceItemDto(
                    i.Id,
                    i.LineNo,
                    i.ItemCode,
                    i.ItemName,
                    i.Unit,
                    i.Quantity,
                    i.UnitPrice,
                    i.DiscountAmount,
                    i.VatRate,
                    i.VatAmount,
                    i.LineTotal))
                .ToList(),
            Files: invoice.ActiveFiles
                .OrderBy(f => f.UploadedAt)
                .Select(f => new InvoiceFileDto(
                    f.Id,
                    f.FileType.ToString(),
                    f.OriginalFilename,
                    f.Sha256Hash,
                    f.FileSizeBytes,
                    f.UploadedBy,
                    f.UploadedAt))
                .ToList(),
            AuditChecks: invoice.ActiveAuditChecks
                .OrderBy(c => c.CheckCode)
                .Select(c => new AuditCheckDto(
                    c.Id,
                    c.CheckCode.ToString(),
                    c.Status.ToString(),
                    maskingService.MaskText(c.Message, shouldMask) ?? c.Message,
                    maskingService.MaskDetailsJson(c.DetailsJson, shouldMask),
                    c.CheckedAt))
                .ToList());
    }

    public static string? Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value;
        }

        return value.Length <= maxLength ? value : value[..maxLength];
    }
}
