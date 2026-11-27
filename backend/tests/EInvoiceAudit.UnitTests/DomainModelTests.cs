using EInvoiceAudit.Domain.Exceptions;
using EInvoiceAudit.Domain.ValueObjects;
using FluentAssertions;

namespace EInvoiceAudit.UnitTests;

public class DomainModelTests
{
    [Fact]
    public void InvoiceKey_Should_Normalize_And_Compare_By_Value()
    {
        var key1 = new InvoiceKey(" 0312345678 ", " 1 ", " c26myy ", " 00000913 ");
        var key2 = new InvoiceKey("0312345678", "1", "C26MYY", "00000913");

        key1.Should().Be(key2);
        key1.ToCompositeKey().Should().Be("0312345678|1|C26MYY|00000913");
    }

    [Theory]
    [InlineData("", "1", "C26MYY", "00000913")]
    [InlineData("0312345678", " ", "C26MYY", "00000913")]
    [InlineData("0312345678", "1", "", "00000913")]
    [InlineData("0312345678", "1", "C26MYY", " ")]
    public void InvoiceKey_Should_Reject_Empty_Parts(
        string sellerTaxCode,
        string templateCode,
        string serialCode,
        string invoiceNumber)
    {
        var act = () => new InvoiceKey(sellerTaxCode, templateCode, serialCode, invoiceNumber);
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void DuplicateInvoiceException_Should_Expose_409_And_Duplicate_ErrorCode()
    {
        var key = new InvoiceKey("0312345678", "1", "C26MYY", "00000913");
        var ex = new DuplicateInvoiceException(key);

        ex.StatusCode.Should().Be(409);
        ex.ErrorCode.Should().Be("DUPLICATE_INVOICE");
        ex.InvoiceKey.Should().Be(key);
    }

    [Fact]
    public void SecurityValidationException_Should_Expose_400_And_Custom_ErrorCode()
    {
        var ex = new SecurityValidationException("ZIP_SLIP_DETECTED", "Path traversal detected.");

        ex.StatusCode.Should().Be(400);
        ex.ErrorCode.Should().Be("ZIP_SLIP_DETECTED");
    }
}
