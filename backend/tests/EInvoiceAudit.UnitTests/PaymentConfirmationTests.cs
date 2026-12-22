using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Application.Validators;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Security;
using FluentAssertions;

namespace EInvoiceAudit.UnitTests;

public class PaymentConfirmationTests
{
    private static readonly UpdatePaymentConfirmationsRequestValidator Validator = new();

    [Theory]
    [InlineData(null)]
    [InlineData("""{"roundingTolerance": 2}""")]
    [InlineData("""{"vatMethod": "SOMETHING"}""")]
    [InlineData("""{"vatMethod": 7}""")]
    public void Missing_Or_Unknown_Vat_Method_Should_Read_As_Unconfirmed_Deduction(string? json)
    {
        var settings = CompanySettings.Parse(json);

        settings.VatMethod.Should().BeNull();
        settings.EffectiveVatMethod.Should().Be(VatMethod.DEDUCTION);
    }

    [Theory]
    [InlineData("DEDUCTION", VatMethod.DEDUCTION)]
    [InlineData("DIRECT", VatMethod.DIRECT)]
    public void Saved_Vat_Method_Should_Round_Trip_And_Keep_Other_Keys(string saved, VatMethod expected)
    {
        var json = $$"""{"roundingTolerance": 2, "priceSpikeThresholdPct": 15, "cashlessThresholdVnd": 7000000, "vatMethod": "{{saved}}"}""";

        var settings = CompanySettings.Parse(CompanySettings.Parse(json).ToJson());

        settings.VatMethod.Should().Be(expected);
        settings.EffectiveVatMethod.Should().Be(expected);
        settings.RoundingTolerance.Should().Be(2m);
        settings.PriceSpikeThresholdPct.Should().Be(15m);
        settings.Risk.CashlessThresholdVnd.Should().Be(7_000_000m);
    }

    [Fact]
    public void Non_Cash_Confirmation_Should_Require_A_Reference_And_A_Payment_Date()
    {
        var result = Validator.Validate(Request(PaymentConfirmationStatus.CONFIRMED_NON_CASH, reference: "  ", withDate: false));

        result.Errors.Select(e => e.PropertyName).Should().BeEquivalentTo(new[] { "Reference", "PaymentDate" });
    }

    [Fact]
    public void Cash_Confirmation_And_Reset_Should_Not_Require_A_Reference()
    {
        Validator.Validate(Request(PaymentConfirmationStatus.CONFIRMED_CASH, reference: null, withDate: false)).IsValid.Should().BeTrue();
        Validator.Validate(Request(PaymentConfirmationStatus.UNVERIFIED, reference: null, withDate: false)).IsValid.Should().BeTrue();
    }

    [Fact]
    public void Batch_Should_Hold_Between_One_And_Two_Hundred_Distinct_Invoices()
    {
        Validator.Validate(Request(PaymentConfirmationStatus.CONFIRMED_CASH, ids: Array.Empty<Guid>())).IsValid.Should().BeFalse();
        Validator.Validate(Request(PaymentConfirmationStatus.CONFIRMED_CASH, nullIds: true)).IsValid.Should().BeFalse();
        Validator.Validate(Request(PaymentConfirmationStatus.CONFIRMED_CASH, ids: Enumerable.Range(0, 201).Select(_ => Guid.NewGuid()).ToArray()))
            .IsValid.Should().BeFalse();
        Validator.Validate(Request(PaymentConfirmationStatus.CONFIRMED_CASH, ids: Enumerable.Range(0, 200).Select(_ => Guid.NewGuid()).ToArray()))
            .IsValid.Should().BeTrue();
        var id = Guid.NewGuid();
        Validator.Validate(Request(PaymentConfirmationStatus.CONFIRMED_CASH, ids: new[] { id, id })).IsValid.Should().BeFalse();
        Validator.Validate(Request(PaymentConfirmationStatus.CONFIRMED_CASH, ids: new[] { Guid.Empty })).IsValid.Should().BeFalse();
    }

    [Fact]
    public void Status_Should_Be_Present_And_Known()
    {
        Validator.Validate(Request(null)).IsValid.Should().BeFalse();
        Validator.Validate(Request((PaymentConfirmationStatus)99)).IsValid.Should().BeFalse();
    }

    [Fact]
    public void Reference_And_Note_Should_Respect_Their_Column_Lengths()
    {
        Validator.Validate(Request(PaymentConfirmationStatus.CONFIRMED_NON_CASH, reference: new string('R', 101)))
            .Errors.Should().ContainSingle(e => e.PropertyName == "Reference");
        Validator.Validate(Request(PaymentConfirmationStatus.CONFIRMED_NON_CASH, note: new string('N', 501)))
            .Errors.Should().ContainSingle(e => e.PropertyName == "Note");
    }

    [Theory]
    [InlineData("UNC chuyển từ TK 0123456789012 ngày 01/12", "UNC chuyển từ TK *********9012 ngày 01/12")]
    [InlineData("CCCD 001203004005", "CCCD ********4005")]
    [InlineData("UNC-2026/15 trả 5.000.000", "UNC-2026/15 trả 5.000.000")]
    public void Free_Text_Masking_Should_Hide_Long_Digit_Runs(string input, string expected)
    {
        var masking = new DataMaskingService();

        masking.MaskFreeText(input, shouldMask: true).Should().Be(expected);
        masking.MaskFreeText(input, shouldMask: false).Should().Be(input);
    }

    private static UpdatePaymentConfirmationsRequest Request(
        PaymentConfirmationStatus? status,
        string? reference = "UNC-01",
        bool withDate = true,
        string? note = null,
        IReadOnlyList<Guid>? ids = null,
        bool nullIds = false) =>
        new(
            InvoiceIds: nullIds ? null : ids ?? new[] { Guid.NewGuid() },
            Status: status,
            Reference: reference,
            PaymentDate: withDate ? new DateOnly(2026, 12, 1) : null,
            Note: note);
}
