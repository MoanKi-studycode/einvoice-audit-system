using FluentAssertions;

namespace EInvoiceAudit.UnitTests;

public class VatEstimatePageTests
{
    [Fact]
    public void Legal_Basis_Links_Should_Be_Separated()
    {
        var source = RepositoryFiles.Read("frontend/src/features/reports/VatEstimatePage.tsx");
        var start = source.IndexOf("label=\"Căn cứ\"", StringComparison.Ordinal);
        var end = source.IndexOf("data.legalBases.map", start, StringComparison.Ordinal);

        start.Should().BeGreaterThan(0);
        source[start..end].Should().Contain("split=");
    }
}
