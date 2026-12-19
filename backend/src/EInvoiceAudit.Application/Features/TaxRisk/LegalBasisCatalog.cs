namespace EInvoiceAudit.Application.Features.TaxRisk;

public static class LegalBasisCatalog
{
    public static readonly DateOnly Decree70EffectiveFrom = new(2025, 6, 1);
    public static readonly DateOnly Decree181EffectiveFrom = new(2025, 7, 1);

    private static readonly DateOnly Decree123EffectiveFrom = new(2022, 7, 1);
    private static readonly DateOnly Decree254EffectiveFrom = new(2026, 7, 1);
    private static readonly DateOnly Decree144EffectiveFrom = new(2026, 6, 20);

    private const string Decree123Url = "https://congbao.chinhphu.vn/van-ban/nghi-dinh-so-123-2020-nd-cp-32290.htm";
    private const string Decree123Document = "Nghị định 123/2020/NĐ-CP";
    private const string Decree70Url = "https://congbao.chinhphu.vn/van-ban/nghi-dinh-so-70-2025-nd-cp-44623.htm";
    private const string Decree181Url = "https://congbao.chinhphu.vn/van-ban/nghi-dinh-so-181-2025-nd-cp-45379.htm";
    private const string Decree144Url = "https://congbao.chinhphu.vn/van-ban/nghi-dinh-so-144-2026-nd-cp-469482.htm";
    private const string Decree254Url = "https://congbao.chinhphu.vn/van-ban/nghi-dinh-so-254-2026-nd-cp-469957.htm";
    private const string Circular91Url = "https://congbao.chinhphu.vn/van-ban/thong-tu-so-91-2026-tt-btc-470171/67424.htm";

    private static readonly IReadOnlyDictionary<RiskRule, IReadOnlyList<LegalBasis>> Entries =
        new Dictionary<RiskRule, IReadOnlyList<LegalBasis>>
        {
            [RiskRule.TAX_CASHLESS_SINGLE] = new[]
            {
                new LegalBasis("Nghị định 181/2025/NĐ-CP", "Điều 26", Decree181EffectiveFrom, null, Decree181Url),
                new LegalBasis("Nghị định 144/2026/NĐ-CP", "Điều 4 (mua trả chậm, trả góp)", Decree144EffectiveFrom, null, Decree144Url)
            },
            [RiskRule.TAX_SPLIT_INVOICE_DAY] = new[]
            {
                new LegalBasis("Nghị định 181/2025/NĐ-CP", "Khoản 3 Điều 26", Decree181EffectiveFrom, null, Decree181Url)
            },
            [RiskRule.TAX_LATE_SIGNING] = new[]
            {
                new LegalBasis(Decree123Document, "Khoản 9 Điều 10 (sửa đổi bởi điểm c khoản 7 Điều 1 Nghị định 70/2025/NĐ-CP)", Decree70EffectiveFrom, Decree254EffectiveFrom.AddDays(-1), Decree70Url),
                new LegalBasis("Nghị định 254/2026/NĐ-CP", "Điểm 7 Phụ lục", Decree254EffectiveFrom, null, Decree254Url)
            },
            [RiskRule.TAX_POST_2025_CANCELLED] = new[]
            {
                new LegalBasis(Decree123Document, "Điều 19 (sửa đổi bởi khoản 13 Điều 1 Nghị định 70/2025/NĐ-CP)", Decree70EffectiveFrom, Decree254EffectiveFrom.AddDays(-1), Decree70Url),
                new LegalBasis("Thông tư 91/2026/TT-BTC", "Khoản 1 Điều 10", Decree254EffectiveFrom, null, Circular91Url)
            },
            [RiskRule.ANOMALY_NUMBER_GAP] = new[]
            {
                new LegalBasis(Decree123Document, "Khoản 3 Điều 10", Decree123EffectiveFrom, Decree254EffectiveFrom.AddDays(-1), Decree123Url),
                new LegalBasis("Nghị định 254/2026/NĐ-CP", "Điểm 2 Phụ lục", Decree254EffectiveFrom, null, Decree254Url)
            }
        };

    public static IReadOnlyList<LegalBasis> Resolve(RiskRule rule, DateOnly issueDate) =>
        Entries.TryGetValue(rule, out var bases)
            ? bases.Where(basis => basis.EffectiveFrom <= issueDate && (basis.EffectiveTo is not { } end || issueDate <= end)).ToArray()
            : Array.Empty<LegalBasis>();
}
