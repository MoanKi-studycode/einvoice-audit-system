using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Application.Features.Invoices;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EInvoiceAudit.IntegrationTests;

public class InvoiceAccentInsensitiveSearchIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    private const string Password = "TestPass@123";
    private const string NgocLanNumber = "00000101";
    private const string DienLucNumber = "00000202";
    private const string PlainNameNumber = "00000303";
    private const string WildcardNumber = "00000404";
    private const string DecomposedNumber = "00000505";
    private const string NgocLanMccqt = "00A7F3C91B2D4E5F60718293A4B5C6D7E8";
    private const string DienLucTaxCode = "0100101114";

    private readonly ApiWebApplicationFactory _factory;

    public InvoiceAccentInsensitiveSearchIntegrationTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    public static TheoryData<string, string[]> SearchCases => new()
    {
        { "ngoc lan", new[] { NgocLanNumber } },
        { "NGỌC LAN", new[] { NgocLanNumber } },
        { "Ngọc Lan", new[] { NgocLanNumber } },
        { "ngoc   lan", new[] { NgocLanNumber } },
        { "lai thi", new[] { NgocLanNumber } },
        { "dien luc", new[] { DienLucNumber } },
        { "Điện lực", new[] { DienLucNumber } },
        { "ĐIỆN LỰC", new[] { DienLucNumber } },
        { "đông á", new[] { DienLucNumber } },
        { "dong a", new[] { DienLucNumber } },
        { "công ty", new[] { DienLucNumber, PlainNameNumber, WildcardNumber } },
        { "cong ty", new[] { DienLucNumber, PlainNameNumber, WildcardNumber } },
        { "CONG TY TNHH", new[] { DienLucNumber, PlainNameNumber } },
        { "nguyen van duc", new[] { DecomposedNumber } },
        { "Nguyễn Văn Đức", new[] { DecomposedNumber } },
        { DienLucTaxCode, new[] { DienLucNumber } },
        { "01001011", new[] { DienLucNumber } },
        { PlainNameNumber, new[] { PlainNameNumber } },
        { "c26tnl", new[] { NgocLanNumber } },
        { "1C26TNL", new[] { NgocLanNumber } },
        { " 1c26tnl ", new[] { NgocLanNumber } },
        { "1C26TN", new[] { NgocLanNumber, DecomposedNumber } },
        { "1C26", new[] { NgocLanNumber, DienLucNumber, PlainNameNumber, WildcardNumber, DecomposedNumber } },
        { "2C26TNL", Array.Empty<string>() },
        { "a7f3c91b", new[] { NgocLanNumber } },
        { "abc_123%", new[] { WildcardNumber } },
        { "%", new[] { WildcardNumber } },
        { "_", new[] { WildcardNumber } },
        { "abc%", Array.Empty<string>() },
        { "không tồn tại", Array.Empty<string>() }
    };

    [IntegrationTheory]
    [MemberData(nameof(SearchCases))]
    public async Task Invoice_List_Search_Should_Ignore_Vietnamese_Diacritics_And_Case(string search, string[] expectedNumbers)
    {
        await using var tenant = await SearchTenant.CreateAsync(_factory);
        using var client = _factory.CreateClient();
        var token = await LoginAsync(client, tenant.Email);

        var response = await ListAsync(client, token, search);

        response.Items.Select(i => i.InvoiceNumber).Should().BeEquivalentTo(expectedNumbers);
        response.TotalCount.Should().Be(expectedNumbers.Length);
        response.TotalAmountSum.Should().Be(expectedNumbers.Sum(SearchTenant.AmountOf));
    }

    [IntegrationFact]
    public async Task Search_Should_Keep_Pagination_And_Filtered_Totals()
    {
        await using var tenant = await SearchTenant.CreateAsync(_factory);
        using var client = _factory.CreateClient();
        var token = await LoginAsync(client, tenant.Email);

        var firstPage = await ListAsync(client, token, "cong ty", page: 1, pageSize: 2);
        var secondPage = await ListAsync(client, token, "cong ty", page: 2, pageSize: 2);

        firstPage.TotalCount.Should().Be(3);
        secondPage.TotalCount.Should().Be(3);
        firstPage.Items.Should().HaveCount(2);
        secondPage.Items.Should().ContainSingle();
        firstPage.Items.Concat(secondPage.Items).Select(i => i.InvoiceNumber)
            .Should().BeEquivalentTo(new[] { DienLucNumber, PlainNameNumber, WildcardNumber });
        var expectedSum = new[] { DienLucNumber, PlainNameNumber, WildcardNumber }.Sum(SearchTenant.AmountOf);
        firstPage.TotalAmountSum.Should().Be(expectedSum);
        secondPage.TotalAmountSum.Should().Be(expectedSum);
    }

    [IntegrationFact]
    public async Task Search_Text_Should_Be_Recomputed_When_Invoice_Fields_Change()
    {
        await using var tenant = await SearchTenant.CreateAsync(_factory);
        using var client = _factory.CreateClient();
        var token = await LoginAsync(client, tenant.Email);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var invoice = await db.Invoices.SingleAsync(i => i.CompanyId == tenant.CompanyId && i.InvoiceNumber == PlainNameNumber);
            invoice.SellerName = "CÔNG TY TNHH THỰC PHẨM ĐÀ LẠT";
            await db.SaveChangesAsync();
            invoice.SearchText.Should().Contain("cong ty tnhh thuc pham da lat");
        }

        (await ListAsync(client, token, "thuc pham da lat")).Items.Select(i => i.InvoiceNumber)
            .Should().Equal(PlainNameNumber);
        (await ListAsync(client, token, "khong dau")).Items.Should().BeEmpty();
    }

    [IntegrationFact]
    public async Task Search_Text_Should_Be_A_Stored_Generated_Column_With_Trigram_Index_And_No_Foreign_Keys()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var generated = await db.Database
            .SqlQueryRaw<string>(
                "SELECT attgenerated::text AS \"Value\" FROM pg_attribute WHERE attrelid = 'invoices'::regclass AND attname = 'search_text'")
            .SingleAsync();
        generated.Should().Be("s");

        var indexDefinition = await db.Database
            .SqlQueryRaw<string>(
                "SELECT indexdef AS \"Value\" FROM pg_indexes WHERE tablename = 'invoices' AND indexname = 'ix_invoices_search_text_trgm'")
            .SingleAsync();
        indexDefinition.Should().Contain("USING gin (search_text gin_trgm_ops)");

        var foreignKeys = await db.Database
            .SqlQueryRaw<int>(
                "SELECT count(*)::int AS \"Value\" FROM pg_constraint WHERE contype = 'f' AND conrelid = 'invoices'::regclass")
            .SingleAsync();
        foreignKeys.Should().Be(0);

        var auditColumns = await db.Database
            .SqlQueryRaw<int>(
                "SELECT count(*)::int AS \"Value\" FROM information_schema.columns WHERE table_name = 'invoices' AND column_name IN ('deleted', 'created_date', 'created_user', 'updated_date', 'updated_user')")
            .SingleAsync();
        auditColumns.Should().Be(5);
    }

    [IntegrationFact]
    public async Task Search_Query_Should_Use_Single_Like_On_Search_Text_Served_By_Trigram_Index()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var sql = db.Invoices.WhereMatchesSearch("Điện lực").ToQueryString();
        sql.Should().Contain("search_text LIKE").And.Contain("ESCAPE");
        sql.Should().NotContain("lower(");

        var connection = db.Database.GetDbConnection();
        await connection.OpenAsync();
        try
        {
            await using var transaction = await connection.BeginTransactionAsync();
            await ExecuteAsync(connection, transaction, "SET LOCAL enable_seqscan = off");

            foreach (var pattern in new[] { "%dien luc%", $"%{DienLucTaxCode}%", $"%{PlainNameNumber}%" })
            {
                var plan = await ExplainAsync(connection, transaction, pattern);
                plan.Should().Contain("ix_invoices_search_text_trgm", pattern);
            }

            await transaction.RollbackAsync();
        }
        finally
        {
            await connection.CloseAsync();
        }
    }

    private static async Task ExecuteAsync(DbConnection connection, DbTransaction transaction, string sql)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<string> ExplainAsync(DbConnection connection, DbTransaction transaction, string pattern)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "EXPLAIN SELECT id FROM invoices WHERE search_text LIKE @pattern ESCAPE '\\'";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "pattern";
        parameter.Value = pattern;
        command.Parameters.Add(parameter);

        var plan = new StringBuilder();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            plan.AppendLine(reader.GetString(0));
        }

        return plan.ToString();
    }

    private static async Task<string> LoginAsync(HttpClient client, string email)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, Password));
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await resp.Content.ReadFromJsonAsync<LoginResponse>();
        return dto!.AccessToken;
    }

    private static async Task<InvoiceListResponse> ListAsync(HttpClient client, string token, string search, int page = 1, int pageSize = 50)
    {
        var url = $"/api/v1/invoices?search={Uri.EscapeDataString(search)}&page={page}&pageSize={pageSize}";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var resp = await client.SendAsync(req);
        var body = await resp.Content.ReadAsStringAsync();
        resp.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return (await resp.Content.ReadFromJsonAsync<InvoiceListResponse>())!;
    }

    private sealed class SearchTenant : IAsyncDisposable
    {
        private readonly ApiWebApplicationFactory _factory;

        private SearchTenant(ApiWebApplicationFactory factory, Guid companyId, Guid userId, string email)
        {
            _factory = factory;
            CompanyId = companyId;
            UserId = userId;
            Email = email;
        }

        public Guid CompanyId { get; }
        public Guid UserId { get; }
        public string Email { get; }

        public static decimal AmountOf(string invoiceNumber) => invoiceNumber switch
        {
            NgocLanNumber => 110000m,
            DienLucNumber => 220000m,
            PlainNameNumber => 330000m,
            WildcardNumber => 440000m,
            DecomposedNumber => 550000m,
            _ => throw new ArgumentOutOfRangeException(nameof(invoiceNumber))
        };

        public static async Task<SearchTenant> CreateAsync(ApiWebApplicationFactory factory)
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();

            var company = new Company
            {
                Id = Guid.NewGuid(),
                Name = "Accent Search Test Company",
                TaxCode = "0106666666"
            };
            var user = new User
            {
                Id = Guid.NewGuid(),
                CompanyId = company.Id,
                Email = $"accent-search-{Guid.NewGuid():N}@local.test",
                PasswordHash = hasher.Hash(Password),
                FullName = "Accent Search Admin",
                Role = UserRole.ADMIN,
                IsActive = true
            };
            db.Companies.Add(company);
            db.Users.Add(user);

            db.Invoices.AddRange(
                NewInvoice(company.Id, NgocLanNumber, "C26TNL", "8012345678", "HỘ KINH DOANH LẠI THỊ NGỌC LAN", mccqt: NgocLanMccqt),
                NewInvoice(company.Id, DienLucNumber, "C26TDL", DienLucTaxCode, "TỔNG CÔNG TY ĐIỆN LỰC TP HÀ NỘI", buyerName: "Công ty TNHH Thương mại Đông Á"),
                NewInvoice(company.Id, PlainNameNumber, "C26TKD", "0109000003", "CONG TY TNHH KHONG DAU"),
                NewInvoice(company.Id, WildcardNumber, "C26TWC", "0109000004", "CÔNG TY CỔ PHẦN DƯỢC PHẨM", lookupCode: "ABC_123%"),
                NewInvoice(company.Id, DecomposedNumber, "C26TND", "0109000005", "HỘ KINH DOANH NGUYỄN VĂN ĐỨC".Normalize(NormalizationForm.FormD)));
            await db.SaveChangesAsync();

            return new SearchTenant(factory, company.Id, user.Id, user.Email);
        }

        private static Invoice NewInvoice(
            Guid companyId,
            string invoiceNumber,
            string serialCode,
            string sellerTaxCode,
            string sellerName,
            string? buyerName = null,
            string? mccqt = null,
            string? lookupCode = null)
        {
            var invoice = new Invoice
            {
                Id = Guid.NewGuid(),
                CompanyId = companyId,
                Direction = InvoiceDirection.INPUT,
                TemplateCode = "1",
                SerialCode = serialCode,
                InvoiceNumber = invoiceNumber,
                IssueDate = new DateOnly(2026, 11, 20),
                Mccqt = mccqt,
                LookupCode = lookupCode,
                SellerTaxCode = sellerTaxCode,
                SellerName = sellerName,
                BuyerTaxCode = "0106666666",
                BuyerName = buyerName ?? "ACCENT SEARCH TEST BUYER",
                TotalAmount = AmountOf(invoiceNumber),
                LifecycleStatus = LifecycleStatus.ORIGINAL,
                AuditStatus = AuditStatus.PENDING_XML,
                CreatedDate = DateTimeOffset.UtcNow
            };
            invoice.RecalculateVndTotals();
            return invoice;
        }

        public async ValueTask DisposeAsync()
        {
            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM invoices WHERE company_id = {CompanyId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM audit_logs WHERE company_id = {CompanyId} OR user_id = {UserId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM revoked_refresh_tokens WHERE user_id = {UserId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM users WHERE id = {UserId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM companies WHERE id = {CompanyId}");
        }
    }
}
