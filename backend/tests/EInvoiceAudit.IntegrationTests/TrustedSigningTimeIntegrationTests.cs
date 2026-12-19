using EInvoiceAudit.Application.Features.Invoices;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace EInvoiceAudit.IntegrationTests;

public class TrustedSigningTimeIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    private const string Signed = """{"signingTimeUtc":"2026-03-09T02:00:00.0000000+00:00","signingTimeCoverage":"Signed"}""";
    private const string SupersededSigned = """{"signingTimeUtc":"2026-01-01T00:00:00.0000000+00:00","signingTimeCoverage":"Signed"}""";
    private const string NotSigned = """{"unsignedSigningTime":"2026-03-09T09:00:00","signingTimeCoverage":"NotSigned"}""";

    private readonly ApiWebApplicationFactory _factory;

    public TrustedSigningTimeIntegrationTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [IntegrationFact]
    public async Task Missing_Signing_Time_Should_Come_From_The_Latest_Signed_Check_Only()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Signing Fallback");
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var signed = AddInvoice(db, tenant.CompanyId, "1", (1, SupersededSigned, true), (2, Signed, false));
        var unsigned = AddInvoice(db, tenant.CompanyId, "2", (1, SupersededSigned, true), (2, NotSigned, false));
        var withoutCheck = AddInvoice(db, tenant.CompanyId, "3");
        await db.SaveChangesAsync();

        var resolved = await TrustedSigningTime.LoadFromAuditChecksAsync(db, new[] { signed, unsigned, withoutCheck }, CancellationToken.None);

        resolved.Should().ContainSingle()
            .Which.Should().Be(new KeyValuePair<Guid, DateTimeOffset>(signed, new DateTimeOffset(2026, 3, 9, 2, 0, 0, TimeSpan.Zero)));
    }

    private static Guid AddInvoice(AppDbContext db, Guid companyId, string number, params (int RunNo, string Details, bool Deleted)[] checks)
    {
        var invoice = new Invoice
        {
            CompanyId = companyId,
            Direction = InvoiceDirection.INPUT,
            TemplateCode = "1",
            SerialCode = "C26TSF",
            InvoiceNumber = number,
            IssueDate = new DateOnly(2026, 3, 6),
            SellerTaxCode = "0100000002",
            SellerName = "Người bán giả lập",
            AuditStatus = AuditStatus.WARNING
        };
        db.Invoices.Add(invoice);
        foreach (var (runNo, details, deleted) in checks)
        {
            var check = new AuditCheck
            {
                InvoiceId = invoice.Id,
                RunNo = runNo,
                CheckCode = AuditCheckCode.SIGNING_TIME,
                Status = AuditCheckStatus.PASS,
                Message = "x",
                DetailsJson = details,
                CheckedAt = DateTimeOffset.UtcNow
            };
            if (deleted)
            {
                check.MarkDeleted();
            }

            db.AuditChecks.Add(check);
        }

        return invoice.Id;
    }
}
