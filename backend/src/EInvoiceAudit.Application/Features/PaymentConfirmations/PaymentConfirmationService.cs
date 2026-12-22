using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Validation;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Domain.Exceptions;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace EInvoiceAudit.Application.Features.PaymentConfirmations;

public sealed class PaymentConfirmationService : IPaymentConfirmationService
{
    public const string AuditAction = "PAYMENT_CONFIRM";

    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);

    private readonly IAppDbContext _dbContext;
    private readonly ICurrentUser _currentUser;
    private readonly IAuditLogService _auditLogService;
    private readonly IValidator<UpdatePaymentConfirmationsRequest> _validator;
    private readonly TimeProvider _timeProvider;

    public PaymentConfirmationService(
        IAppDbContext dbContext,
        ICurrentUser currentUser,
        IAuditLogService auditLogService,
        IValidator<UpdatePaymentConfirmationsRequest> validator,
        TimeProvider timeProvider)
    {
        _dbContext = dbContext;
        _currentUser = currentUser;
        _auditLogService = auditLogService;
        _validator = validator;
        _timeProvider = timeProvider;
    }

    public async Task<UpdatePaymentConfirmationsResponse> UpdateAsync(
        UpdatePaymentConfirmationsRequest request,
        CancellationToken cancellationToken = default)
    {
        await ValidationHelper.ValidateAndThrowDomainAsync(_validator, request, cancellationToken);
        var (companyId, userId) = RequireAuthenticatedContext();

        var ids = request.InvoiceIds!;
        var status = request.Status!.Value;
        var confirmed = status != PaymentConfirmationStatus.UNVERIFIED;
        var reference = confirmed ? Clean(request.Reference) : null;
        var paymentDate = confirmed ? request.PaymentDate : null;
        var note = confirmed ? Clean(request.Note) : null;

        var today = DateOnly.FromDateTime(_timeProvider.GetUtcNow().ToOffset(VietnamOffset).DateTime);
        if (paymentDate > today)
        {
            throw new DomainException("PAYMENT_DATE_IN_FUTURE", "The payment date cannot be later than today (Vietnam time).", 400);
        }

        var invoices = await _dbContext.Invoices
            .AsNoTracking()
            .Where(i => i.CompanyId == companyId && ids.Contains(i.Id))
            .Select(i => new { i.Id, i.Direction, i.SerialCode, i.InvoiceNumber })
            .ToDictionaryAsync(i => i.Id, cancellationToken);

        if (invoices.Count != ids.Count)
        {
            throw new NotFoundException(
                "One or more invoices were not found or have been deleted.",
                "PAYMENT_CONFIRMATION_INVOICE_NOT_FOUND");
        }

        if (invoices.Values.Any(i => i.Direction != InvoiceDirection.INPUT))
        {
            throw new DomainException(
                "PAYMENT_CONFIRMATION_OUTPUT_INVOICE",
                "Payment vouchers can only be confirmed for purchase (INPUT) invoices.",
                400);
        }

        return await _dbContext.ExecuteInTransactionAsync(async ct =>
        {
            var current = await _dbContext.InvoicePaymentConfirmations
                .Where(c => c.CompanyId == companyId && ids.Contains(c.InvoiceId))
                .ToDictionaryAsync(c => c.InvoiceId, ct);

            var changes = new List<(Guid InvoiceId, PaymentConfirmationStatus Before)>();
            foreach (var invoiceId in ids)
            {
                current.TryGetValue(invoiceId, out var existing);
                if (existing is null ? !confirmed : IsSame(existing, status, reference, paymentDate, note))
                {
                    continue;
                }

                existing?.MarkDeleted();
                changes.Add((invoiceId, existing?.Status ?? PaymentConfirmationStatus.UNVERIFIED));
            }

            await _dbContext.SaveChangesAsync(ct);

            if (confirmed)
            {
                foreach (var (invoiceId, _) in changes)
                {
                    _dbContext.InvoicePaymentConfirmations.Add(new InvoicePaymentConfirmation
                    {
                        CompanyId = companyId,
                        InvoiceId = invoiceId,
                        Status = status,
                        Reference = reference,
                        PaymentDate = paymentDate,
                        Note = note
                    });
                }

                await _dbContext.SaveChangesAsync(ct);
            }

            foreach (var (invoiceId, before) in changes)
            {
                var invoice = invoices[invoiceId];
                await _auditLogService.WriteAsync(
                    companyId,
                    userId,
                    AuditAction,
                    "Invoice",
                    invoiceId.ToString(),
                    new
                    {
                        before = before.ToString(),
                        after = status.ToString(),
                        reference,
                        paymentDate,
                        note,
                        serialCode = invoice.SerialCode,
                        invoiceNumber = invoice.InvoiceNumber,
                        batchSize = ids.Count
                    },
                    _currentUser.IpAddress,
                    ct);
            }

            return new UpdatePaymentConfirmationsResponse(ids, status.ToString(), changes.Count);
        }, cancellationToken);
    }

    private static bool IsSame(
        InvoicePaymentConfirmation existing,
        PaymentConfirmationStatus status,
        string? reference,
        DateOnly? paymentDate,
        string? note) =>
        existing.Status == status &&
        existing.Reference == reference &&
        existing.PaymentDate == paymentDate &&
        existing.Note == note;

    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private (Guid CompanyId, Guid UserId) RequireAuthenticatedContext()
    {
        if (!_currentUser.IsAuthenticated || !_currentUser.CompanyId.HasValue || !_currentUser.UserId.HasValue)
        {
            throw new UnauthorizedDomainException("Authenticated user context is required.");
        }

        return (_currentUser.CompanyId.Value, _currentUser.UserId.Value);
    }
}
