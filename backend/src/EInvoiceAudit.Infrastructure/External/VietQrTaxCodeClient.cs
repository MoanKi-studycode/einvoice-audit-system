using System.Net;
using System.Text.Json;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.Common.Text;
using EInvoiceAudit.Domain.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EInvoiceAudit.Infrastructure.External;

/// <summary>
/// Looks up business tax codes via VietQR Business API (PRD UC-07 &amp; AGENTS.md §4.5):
/// <list type="bullet">
/// <item>Checks <c>partner_tax_cache</c> first (30-day TTL).</item>
/// <item>Transmits ONLY the tax code string (<c>GET {BaseUrl}/{taxCode}</c>) — never invoice payload or buyer info.</item>
/// <item>5-second timeout with graceful <c>UNVERIFIED_EXTERNAL</c> fallback on HTTP 429/5xx or timeout.</item>
/// </list>
/// </summary>
public sealed class VietQrTaxCodeClient : IVietQrClient
{
    private readonly HttpClient _httpClient;
    private readonly IPartnerTaxCacheRepository _cacheRepository;
    private readonly VietQrOptions _options;
    private readonly ILogger<VietQrTaxCodeClient> _logger;

    public VietQrTaxCodeClient(
        HttpClient httpClient,
        IPartnerTaxCacheRepository cacheRepository,
        IOptions<VietQrOptions> options,
        ILogger<VietQrTaxCodeClient> logger)
    {
        _httpClient = httpClient;
        _cacheRepository = cacheRepository;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<TaxCodeLookupResult> LookupAsync(string taxCode, CancellationToken cancellationToken = default)
    {
        var normalized = TaxCodeNormalizer.Normalize(taxCode);
        if (normalized is null || !TaxCodeNormalizer.IsValidFormat(normalized))
        {
            return new TaxCodeLookupResult(
                TaxCodeLookupOutcome.InvalidFormat,
                taxCode ?? string.Empty,
                null,
                null,
                FromCache: false,
                FailureReason: "INVALID_TAX_CODE_FORMAT");
        }

        // 1. Check 30-day cache first
        var cached = await _cacheRepository.GetAsync(normalized, cancellationToken);
        var cacheExpiry = DateTimeOffset.UtcNow.AddDays(-Math.Max(1, _options.CacheTtlDays));
        if (cached is not null && cached.FetchedAtUtc >= cacheExpiry)
        {
            return new TaxCodeLookupResult(
                string.IsNullOrWhiteSpace(cached.LegalName) ? TaxCodeLookupOutcome.NotFound : TaxCodeLookupOutcome.Found,
                normalized,
                cached.LegalName,
                cached.Address,
                FromCache: true,
                FailureReason: null);
        }

        // 2. Call VietQR API sending ONLY the tax code string in the URL path
        var baseUrl = (_options.BaseUrl ?? "https://api.vietqr.io/v2/business").TrimEnd('/');
        var requestUri = $"{baseUrl}/{Uri.EscapeDataString(normalized)}";

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, _options.TimeoutSeconds)));

        try
        {
            using var response = await _httpClient.GetAsync(requestUri, timeoutCts.Token);
            if (response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500)
            {
                _logger.LogWarning("VietQR API returned HTTP {StatusCode} for tax code {TaxCode}.", (int)response.StatusCode, normalized);
                return Unavailable(normalized, $"HTTP_{(int)response.StatusCode}");
            }

            var rawBody = await response.Content.ReadAsStringAsync(timeoutCts.Token);
            if (!response.IsSuccessStatusCode)
            {
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    return new TaxCodeLookupResult(TaxCodeLookupOutcome.NotFound, normalized, null, null, false, "HTTP_404");
                }

                return Unavailable(normalized, $"HTTP_{(int)response.StatusCode}");
            }

            return await ParseAndCacheResponseAsync(normalized, rawBody, cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("VietQR API lookup timed out after {TimeoutSeconds}s for tax code {TaxCode}.", _options.TimeoutSeconds, normalized);
            return Unavailable(normalized, "TIMEOUT");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "VietQR API network error for tax code {TaxCode}.", normalized);
            return Unavailable(normalized, "NETWORK_ERROR");
        }
    }

    public async Task<AuditCheckResult> VerifySellerAsync(
        string? sellerTaxCode,
        string? sellerName,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sellerTaxCode))
        {
            return AuditCheckResult.Fail(
                AuditCheckCode.TAX_CODE,
                "Seller tax code is missing from the invoice.",
                AuditDetails.Of(("errorCode", "SELLER_TAX_CODE_MISSING")));
        }

        var lookup = await LookupAsync(sellerTaxCode, cancellationToken);
        var details = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["taxCode"] = lookup.TaxCode,
            ["sellerName"] = sellerName,
            ["registeredName"] = lookup.LegalName,
            ["registeredAddress"] = lookup.Address,
            ["fromCache"] = lookup.FromCache ? "true" : "false"
        };

        switch (lookup.Outcome)
        {
            case TaxCodeLookupOutcome.InvalidFormat:
                details["errorCode"] = "INVALID_TAX_CODE_FORMAT";
                return AuditCheckResult.Fail(
                    AuditCheckCode.TAX_CODE,
                    $"Seller tax code '{sellerTaxCode}' does not match Vietnamese tax code format (10, 10-3, or 12 digits).",
                    details);

            case TaxCodeLookupOutcome.Unavailable:
                details["errorCode"] = "VIETQR_UNAVAILABLE";
                details["reason"] = lookup.FailureReason;
                return AuditCheckResult.Unverified(
                    AuditCheckCode.TAX_CODE,
                    $"Unable to verify seller tax code '{lookup.TaxCode}' via VietQR API ({lookup.FailureReason}). Retry later.",
                    details);

            case TaxCodeLookupOutcome.NotFound:
                details["errorCode"] = "TAX_CODE_NOT_FOUND";
                return AuditCheckResult.Warning(
                    AuditCheckCode.TAX_CODE,
                    $"Seller tax code '{lookup.TaxCode}' was not found in VietQR business registry (may be an individual/household business).",
                    details);

            case TaxCodeLookupOutcome.Found:
                if (VietnameseTextNormalizer.NamesMatch(lookup.LegalName, sellerName))
                {
                    return AuditCheckResult.Pass(
                        AuditCheckCode.TAX_CODE,
                        $"Seller tax code '{lookup.TaxCode}' is active and legal name matches.",
                        details);
                }

                details["errorCode"] = "SELLER_NAME_MISMATCH";
                return AuditCheckResult.Warning(
                    AuditCheckCode.TAX_CODE,
                    $"Seller name '{sellerName}' differs from VietQR registered name '{lookup.LegalName}'.",
                    details);

            default:
                return AuditCheckResult.Unverified(AuditCheckCode.TAX_CODE, "Tax code lookup returned an unknown state.", details);
        }
    }

    private async Task<TaxCodeLookupResult> ParseAndCacheResponseAsync(
        string normalizedTaxCode,
        string rawBody,
        CancellationToken cancellationToken)
    {
        try
        {
            using var doc = JsonDocument.Parse(rawBody);
            var root = doc.RootElement;
            var code = root.TryGetProperty("code", out var codeProp) ? codeProp.GetString() : null;

            if (!string.Equals(code, "00", StringComparison.Ordinal))
            {
                // VietQR returns code != "00" (e.g., "01" / "51") when tax code is not found
                if (string.Equals(code, "01", StringComparison.Ordinal) ||
                    string.Equals(code, "51", StringComparison.Ordinal) ||
                    (root.TryGetProperty("data", out var emptyData) && emptyData.ValueKind == JsonValueKind.Null))
                {
                    await _cacheRepository.UpsertAsync(
                        new PartnerTaxCacheEntry(normalizedTaxCode, null, null, rawBody, DateTimeOffset.UtcNow),
                        cancellationToken);

                    return new TaxCodeLookupResult(TaxCodeLookupOutcome.NotFound, normalizedTaxCode, null, null, false, $"VIETQR_CODE_{code}");
                }

                return Unavailable(normalizedTaxCode, $"VIETQR_CODE_{code ?? "UNKNOWN"}");
            }

            if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            {
                return new TaxCodeLookupResult(TaxCodeLookupOutcome.NotFound, normalizedTaxCode, null, null, false, "EMPTY_DATA");
            }

            var legalName = TryGetString(data, "name") ?? TryGetString(data, "shortName");
            var address = TryGetString(data, "address");

            await _cacheRepository.UpsertAsync(
                new PartnerTaxCacheEntry(normalizedTaxCode, legalName, address, rawBody, DateTimeOffset.UtcNow),
                cancellationToken);

            var outcome = string.IsNullOrWhiteSpace(legalName)
                ? TaxCodeLookupOutcome.NotFound
                : TaxCodeLookupOutcome.Found;

            return new TaxCodeLookupResult(outcome, normalizedTaxCode, legalName, address, FromCache: false, FailureReason: null);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "VietQR API returned invalid JSON for tax code {TaxCode}.", normalizedTaxCode);
            return Unavailable(normalizedTaxCode, "INVALID_JSON");
        }
    }

    private static string? TryGetString(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var prop) || prop.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var value = prop.GetString()?.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    private static TaxCodeLookupResult Unavailable(string taxCode, string reason) =>
        new(TaxCodeLookupOutcome.Unavailable, taxCode, null, null, FromCache: false, FailureReason: reason);
}
