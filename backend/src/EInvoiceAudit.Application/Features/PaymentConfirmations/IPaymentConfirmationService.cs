using EInvoiceAudit.Application.DTOs;

namespace EInvoiceAudit.Application.Features.PaymentConfirmations;

public interface IPaymentConfirmationService
{
    Task<UpdatePaymentConfirmationsResponse> UpdateAsync(
        UpdatePaymentConfirmationsRequest request,
        CancellationToken cancellationToken = default);
}
