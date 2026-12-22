using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.DTOs;
using Microsoft.EntityFrameworkCore;

namespace EInvoiceAudit.Application.Features.PaymentConfirmations;

public static class PaymentConfirmationReader
{
    public static async Task<PaymentConfirmationDto> GetAsync(
        IAppDbContext dbContext,
        Guid companyId,
        Guid invoiceId,
        IDataMaskingService maskingService,
        bool shouldMask,
        CancellationToken cancellationToken)
    {
        var row = await dbContext.InvoicePaymentConfirmations
            .AsNoTracking()
            .Where(c => !c.Deleted && c.CompanyId == companyId && c.InvoiceId == invoiceId)
            .Select(c => new
            {
                c.Status,
                c.Reference,
                c.PaymentDate,
                c.Note,
                c.CreatedUser,
                c.CreatedDate,
                ConfirmedByName = dbContext.Users
                    .IgnoreQueryFilters()
                    .Where(u => u.Id == c.CreatedUser)
                    .Select(u => u.FullName)
                    .FirstOrDefault()
            })
            .FirstOrDefaultAsync(cancellationToken);

        return row is null
            ? PaymentConfirmationDto.Unverified
            : new PaymentConfirmationDto(
                row.Status.ToString(),
                maskingService.MaskFreeText(row.Reference, shouldMask),
                row.PaymentDate,
                maskingService.MaskFreeText(row.Note, shouldMask),
                row.CreatedUser,
                row.ConfirmedByName,
                row.CreatedDate);
    }
}
