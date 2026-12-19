using EInvoiceAudit.Application.Features.Invoices;
using FluentAssertions;

namespace EInvoiceAudit.UnitTests;

public class TrustedSigningTimeTests
{
    [Fact]
    public void Signed_Value_In_Details_Should_Be_Used()
    {
        TrustedSigningTime.FromDetails("""{"signingTimeUtc":"2026-03-06T10:15:00.0000000+00:00","signingTimeCoverage":"Signed"}""")
            .Should().Be(new DateTimeOffset(2026, 3, 6, 10, 15, 0, TimeSpan.Zero));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{not json")]
    [InlineData("[]")]
    [InlineData("""{"signingTimeCoverage":"Signed"}""")]
    [InlineData("""{"signingTimeUtc":"2026-03-06T10:15:00.0000000+00:00"}""")]
    [InlineData("""{"signingTimeUtc":"hôm qua","signingTimeCoverage":"Signed"}""")]
    [InlineData("""{"signingTimeUtc":"2026-03-06T10:15:00.0000000+00:00","signingTimeCoverage":"Ambiguous"}""")]
    [InlineData("""{"unsignedSigningTime":"2026-03-06T10:15:00","signingTimeCoverage":"NotSigned"}""")]
    public void Untrusted_Or_Broken_Details_Should_Be_Ignored(string? details)
    {
        TrustedSigningTime.FromDetails(details).Should().BeNull();
    }
}
