using EInvoiceAudit.Application.Common.Models;
using FluentAssertions;

namespace EInvoiceAudit.UnitTests;

public class PaymentMethodClassifierTests
{
    [Theory]
    [InlineData("TM", PaymentMethodKind.CASH)]
    [InlineData(" tm ", PaymentMethodKind.CASH)]
    [InlineData("Tiền mặt", PaymentMethodKind.CASH)]
    [InlineData("TIEN MAT", PaymentMethodKind.CASH)]
    [InlineData("Thanh toán bằng tiền mặt", PaymentMethodKind.CASH)]
    [InlineData("CK", PaymentMethodKind.NON_CASH)]
    [InlineData("Chuyển khoản", PaymentMethodKind.NON_CASH)]
    [InlineData("Chuyển khoản ngân hàng", PaymentMethodKind.NON_CASH)]
    [InlineData("Thẻ tín dụng", PaymentMethodKind.NON_CASH)]
    [InlineData("Thẻ", PaymentMethodKind.NON_CASH)]
    [InlineData("Ví điện tử", PaymentMethodKind.NON_CASH)]
    [InlineData("Thẻ/CK", PaymentMethodKind.NON_CASH)]
    [InlineData("Không dùng tiền mặt", PaymentMethodKind.NON_CASH)]
    [InlineData("Thanh toán không dùng tiền mặt", PaymentMethodKind.NON_CASH)]
    [InlineData("TM/CK", PaymentMethodKind.MIXED)]
    [InlineData("tm/ck", PaymentMethodKind.MIXED)]
    [InlineData("TM, CK", PaymentMethodKind.MIXED)]
    [InlineData("TM-CK", PaymentMethodKind.MIXED)]
    [InlineData("TMCK", PaymentMethodKind.MIXED)]
    [InlineData("Tiền mặt/Chuyển khoản", PaymentMethodKind.MIXED)]
    [InlineData("Tiền mặt hoặc chuyển khoản", PaymentMethodKind.MIXED)]
    [InlineData("Tiền mặt/Khác", PaymentMethodKind.MIXED)]
    [InlineData(null, PaymentMethodKind.UNKNOWN)]
    [InlineData("", PaymentMethodKind.UNKNOWN)]
    [InlineData("   ", PaymentMethodKind.UNKNOWN)]
    [InlineData("Đối trừ công nợ", PaymentMethodKind.UNKNOWN)]
    [InlineData("Không thu tiền", PaymentMethodKind.UNKNOWN)]
    [InlineData("Không thể xác định", PaymentMethodKind.UNKNOWN)]
    [InlineData("ABTMX", PaymentMethodKind.UNKNOWN)]
    public void Classify_Should_Group_Declared_Payment_Method(string? declared, PaymentMethodKind expected)
    {
        PaymentMethodClassifier.Classify(declared).Should().Be(expected);
    }
}
