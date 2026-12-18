using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Application.Features.Upload;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Persistence;
using EInvoiceAudit.TestFixtures;
using FluentAssertions;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.Extensions.DependencyInjection;

namespace EInvoiceAudit.IntegrationTests;

public class UploadScalingIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    private const string SellerTaxCode = "0312345660";
    private const string SellerName = "CÔNG TY TNHH NHIỀU HÓA ĐƠN";
    private const int StoredInvoices = 40;

    private readonly ApiWebApplicationFactory _factory;

    public UploadScalingIntegrationTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [IntegrationFact]
    public async Task Upload_Should_Not_Load_Other_Invoices_Of_The_Same_Seller()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Upload Scaling", (SellerTaxCode, SellerName));
        await SeedInvoicesAsync(tenant);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var loaded = new HashSet<Guid>();
        db.ChangeTracker.Tracked += (_, args) => Record(args, loaded);
        var service = ActivatorUtilities.CreateInstance<InvoiceUploadService>(
            scope.ServiceProvider, db, new TenantUser(tenant));

        var response = await service.UploadBatchAsync(
            new[]
            {
                new UploadFileInput("first.xml", Xml("00000901")),
                new UploadFileInput("second.xml", Xml("00000902")),
                new UploadFileInput("existing.xml", Xml("00000005"))
            },
            InvoiceDirection.INPUT);

        response.Processed.Should().HaveCount(3);
        response.Processed.Single(p => p.Filename == "existing.xml").InvoiceId
            .Should().Be(InvoiceId(tenant, 5), "a stored number without leading zeros is still the same invoice");
        loaded.Should().ContainSingle().Which.Should().Be(InvoiceId(tenant, 5));
        db.ChangeTracker.Entries<Invoice>().Should().ContainSingle();
    }

    private static void Record(EntityTrackedEventArgs args, HashSet<Guid> loaded)
    {
        if (args.FromQuery && args.Entry.Entity is Invoice invoice)
        {
            loaded.Add(invoice.Id);
        }
    }

    private async Task SeedInvoicesAsync(UploadTestTenant tenant)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Invoices.AddRange(Enumerable.Range(1, StoredInvoices).Select(number => new Invoice
        {
            Id = InvoiceId(tenant, number),
            CompanyId = tenant.CompanyId,
            Direction = InvoiceDirection.INPUT,
            TemplateCode = "2",
            SerialCode = "C26MSC",
            InvoiceNumber = number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            IssueDate = new DateOnly(2026, 11, 25),
            SellerTaxCode = SellerTaxCode,
            SellerName = SellerName,
            AuditStatus = AuditStatus.PENDING_XML
        }));
        await db.SaveChangesAsync();
    }

    private static Guid InvoiceId(UploadTestTenant tenant, int number)
    {
        var bytes = tenant.CompanyId.ToByteArray();
        bytes[0] = (byte)number;
        bytes[1] ^= 0xFF;
        return new Guid(bytes);
    }

    private static byte[] Xml(string invoiceNumber) =>
        SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            sellerTaxCode: SellerTaxCode,
            sellerName: SellerName,
            certTaxCode: SellerTaxCode,
            certCommonName: SellerName,
            serialCode: "C26MSC",
            invoiceNumber: invoiceNumber,
            issuer: TestPki.SharedRoot,
            dlhdonId: $"SCALING{invoiceNumber}",
            buyerTaxCode: "0105555555").XmlBytes;

    private sealed class TenantUser : ICurrentUser
    {
        private readonly UploadTestTenant _tenant;

        public TenantUser(UploadTestTenant tenant) => _tenant = tenant;

        public Guid? UserId => _tenant.UserId;
        public Guid? CompanyId => _tenant.CompanyId;
        public string? Email => _tenant.Email;
        public UserRole? Role => UserRole.ACCOUNTANT;
        public bool IsAuthenticated => true;
        public string? IpAddress => "127.0.0.1";
    }
}
