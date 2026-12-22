using System.Collections;
using System.Linq.Expressions;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Application.Features.Invoices;
using EInvoiceAudit.Application.Features.Reports;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Domain.Exceptions;
using EInvoiceAudit.Infrastructure.Security;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;

namespace EInvoiceAudit.UnitTests;

public class InvoiceListSummaryTests
{
    [Fact]
    public async Task ListAsync_TotalAmountSum_Should_Exclude_Replaced_And_Cancelled_And_Match_ReportService()
    {
        var companyId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var db = CreateSeededDb(companyId);

        db.InvoicesList.AddRange(new[]
        {
            CreateInvoice(companyId, "00000001", 500000m, LifecycleStatus.ORIGINAL),
            CreateInvoice(companyId, "00000002", 250000m, LifecycleStatus.ADJUSTED),
            CreateInvoice(companyId, "00000003", 1000000m, LifecycleStatus.REPLACED),
            CreateInvoice(companyId, "00000004", 400000m, LifecycleStatus.CANCELLED),
            CreateInvoice(companyId, "00000005", 900000m, LifecycleStatus.ORIGINAL, isDeleted: true)
        });

        var currentUser = new FakeCurrentUser(companyId, userId);
        var masking = new DataMaskingService();
        var invoiceService = CreateInvoiceService(db, currentUser, masking);
        var reportService = new ReportService(db, currentUser, masking);

        var fromDate = new DateOnly(2026, 11, 1);
        var toDate = new DateOnly(2026, 11, 30);

        var listResponse = await invoiceService.ListAsync(new InvoiceListQuery(
            Direction: InvoiceDirection.INPUT,
            Status: null,
            FromDate: fromDate,
            ToDate: toDate,
            Search: null,
            Page: 1,
            PageSize: 20));

        var reportSummary = await reportService.GetSummaryAsync(new ReportSummaryQuery(
            Direction: InvoiceDirection.INPUT,
            FromDate: fromDate,
            ToDate: toDate));

        listResponse.TotalCount.Should().Be(4);
        listResponse.Items.Should().HaveCount(4);

        listResponse.TotalAmountSum.Should().Be(750000m);
        reportSummary.TotalAmount.Should().Be(750000m);
        listResponse.TotalAmountSum.Should().Be(reportSummary.TotalAmount);
    }

    [Fact]
    public async Task Invalid_Invoices_Should_Be_Listed_But_Excluded_From_Every_Total()
    {
        var companyId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var db = CreateSeededDb(companyId);
        var invalid = CreateInvoice(companyId, "00000012", 3000000m, LifecycleStatus.ORIGINAL);
        invalid.AuditStatus = AuditStatus.INVALID;
        var invalidWithoutRate = CreateInvoice(companyId, "00000013", 700m, LifecycleStatus.ORIGINAL, currencyCode: "USD", exchangeRate: null);
        invalidWithoutRate.AuditStatus = AuditStatus.INVALID;
        var warning = CreateInvoice(companyId, "00000014", 200000m, LifecycleStatus.ORIGINAL);
        warning.AuditStatus = AuditStatus.WARNING;
        db.InvoicesList.AddRange(new[]
        {
            CreateInvoice(companyId, "00000011", 500000m, LifecycleStatus.ORIGINAL),
            invalid,
            invalidWithoutRate,
            warning
        });

        var currentUser = new FakeCurrentUser(companyId, userId);
        var masking = new DataMaskingService();
        var fromDate = new DateOnly(2026, 11, 1);
        var toDate = new DateOnly(2026, 11, 30);

        var list = await CreateInvoiceService(db, currentUser, masking).ListAsync(new InvoiceListQuery(
            Direction: InvoiceDirection.INPUT, Status: null, FromDate: fromDate, ToDate: toDate, Search: null, Page: 1, PageSize: 20));
        var summary = await new ReportService(db, currentUser, masking).GetSummaryAsync(
            new ReportSummaryQuery(Direction: InvoiceDirection.INPUT, FromDate: fromDate, ToDate: toDate));

        list.TotalCount.Should().Be(4);
        list.TotalAmountSum.Should().Be(700000m);
        list.UnconvertedInvoiceCount.Should().Be(0);
        summary.TotalInvoices.Should().Be(2);
        summary.TotalAmount.Should().Be(700000m);
        summary.UnconvertedInvoiceCount.Should().Be(0);
        summary.MonthlyTrend.Should().ContainSingle().Which.TotalAmount.Should().Be(700000m);
        summary.TopPartners.Sum(p => p.TotalAmount).Should().Be(700000m);
        summary.TotalsByStatus.Should().ContainSingle(s => s.Status == nameof(AuditStatus.INVALID))
            .Which.Count.Should().Be(2);
    }

    [Fact]
    public async Task ListAsync_And_Report_Should_Convert_Foreign_Currency_To_Vnd_And_Exclude_Invoices_Without_Exchange_Rate()
    {
        var companyId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var db = CreateSeededDb(companyId);

        db.InvoicesList.AddRange(new[]
        {
            CreateInvoice(companyId, "00000101", 10000000m, LifecycleStatus.ORIGINAL),
            CreateInvoice(companyId, "00000102", 1000m, LifecycleStatus.ORIGINAL, currencyCode: "USD", exchangeRate: 25400m, totalVat: 100m),
            CreateInvoice(companyId, "00000103", 500m, LifecycleStatus.ORIGINAL, currencyCode: "EUR", exchangeRate: null),
            CreateInvoice(companyId, "00000104", 200m, LifecycleStatus.ORIGINAL, currencyCode: "USD", exchangeRate: 0m)
        });

        var currentUser = new FakeCurrentUser(companyId, userId);
        var masking = new DataMaskingService();
        var invoiceService = CreateInvoiceService(db, currentUser, masking);
        var reportService = new ReportService(db, currentUser, masking);
        var fromDate = new DateOnly(2026, 11, 1);
        var toDate = new DateOnly(2026, 11, 30);

        var listResponse = await invoiceService.ListAsync(new InvoiceListQuery(
            Direction: InvoiceDirection.INPUT,
            Status: null,
            FromDate: fromDate,
            ToDate: toDate,
            Search: null,
            Page: 1,
            PageSize: 20));
        var reportSummary = await reportService.GetSummaryAsync(new ReportSummaryQuery(
            Direction: InvoiceDirection.INPUT,
            FromDate: fromDate,
            ToDate: toDate));

        listResponse.TotalAmountSum.Should().Be(35400000m);
        listResponse.UnconvertedInvoiceCount.Should().Be(2);
        reportSummary.TotalAmount.Should().Be(35400000m);
        reportSummary.TotalVat.Should().Be(2540000m);
        reportSummary.UnconvertedInvoiceCount.Should().Be(2);
        reportSummary.TopPartners.Single().TotalAmount.Should().Be(35400000m);

        var usdRow = listResponse.Items.Single(i => i.InvoiceNumber == "00000102");
        usdRow.CurrencyCode.Should().Be("USD");
        usdRow.ExchangeRate.Should().Be(25400m);
        usdRow.TotalAmount.Should().Be(1000m);
        usdRow.TotalAmountVnd.Should().Be(25400000m);
        listResponse.Items.Single(i => i.InvoiceNumber == "00000103").TotalAmountVnd.Should().BeNull();
    }

    [Fact]
    public async Task ListAsync_TotalAmountSum_Should_Return_Zero_When_All_Matching_Invoices_Are_Replaced_Or_Cancelled()
    {
        var companyId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var db = CreateSeededDb(companyId);

        db.InvoicesList.AddRange(new[]
        {
            CreateInvoice(companyId, "00000010", 300000m, LifecycleStatus.REPLACED),
            CreateInvoice(companyId, "00000011", 200000m, LifecycleStatus.CANCELLED)
        });

        var currentUser = new FakeCurrentUser(companyId, userId);
        var masking = new DataMaskingService();
        var invoiceService = CreateInvoiceService(db, currentUser, masking);
        var reportService = new ReportService(db, currentUser, masking);

        var fromDate = new DateOnly(2026, 11, 1);
        var toDate = new DateOnly(2026, 11, 30);

        var listResponse = await invoiceService.ListAsync(new InvoiceListQuery(
            Direction: InvoiceDirection.INPUT,
            Status: null,
            FromDate: fromDate,
            ToDate: toDate,
            Search: null,
            Page: 1,
            PageSize: 20));

        var reportSummary = await reportService.GetSummaryAsync(new ReportSummaryQuery(
            Direction: InvoiceDirection.INPUT,
            FromDate: fromDate,
            ToDate: toDate));

        listResponse.TotalCount.Should().Be(2);
        listResponse.TotalAmountSum.Should().Be(0m);
        reportSummary.TotalAmount.Should().Be(0m);
    }

    [Fact]
    public async Task ListAsync_With_IncludeDeleted_Should_Return_Deleted_Invoices_For_Admin_And_Exclude_From_TotalAmountSum()
    {
        var companyId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        var db = CreateSeededDb(companyId);

        var activeInvoice = CreateInvoice(companyId, "00000101", 500000m, LifecycleStatus.ORIGINAL, isDeleted: false);
        var deletedInvoice = CreateInvoice(companyId, "00000102", 900000m, LifecycleStatus.ORIGINAL, isDeleted: true);
        deletedInvoice.DeletedReason = "Xóa nhầm hóa đơn";
        deletedInvoice.DeletedAt = DateTimeOffset.UtcNow.AddHours(-1);
        db.InvoicesList.AddRange(new[] { activeInvoice, deletedInvoice });

        var adminUser = new FakeCurrentUser(companyId, adminId, UserRole.ADMIN);
        var invoiceService = CreateInvoiceService(db, adminUser, new DataMaskingService());

        var result = await invoiceService.ListAsync(new InvoiceListQuery(
            Direction: InvoiceDirection.INPUT,
            IncludeDeleted: true));

        result.TotalCount.Should().Be(2);
        result.Items.Should().HaveCount(2);
        result.Items[0].Id.Should().Be(deletedInvoice.Id);
        result.Items[0].IsDeleted.Should().BeTrue();
        result.Items[0].DeletedReason.Should().Be("Xóa nhầm hóa đơn");
        result.Items[0].DeletedAt.Should().NotBeNull();
        result.TotalAmountSum.Should().Be(500000m);
    }

    [Theory]
    [InlineData(UserRole.ACCOUNTANT)]
    [InlineData(UserRole.OWNER)]
    public async Task ListAsync_With_IncludeDeleted_Should_Throw_403_For_NonAdmin(UserRole role)
    {
        var companyId = Guid.NewGuid();
        var db = CreateSeededDb(companyId);
        var invoiceService = CreateInvoiceService(db, new FakeCurrentUser(companyId, Guid.NewGuid(), role), new DataMaskingService());

        var act = () => invoiceService.ListAsync(new InvoiceListQuery(IncludeDeleted: true));

        var ex = (await act.Should().ThrowAsync<DomainException>()).Which;
        ex.StatusCode.Should().Be(403);
        ex.ErrorCode.Should().Be("FORBIDDEN");
    }

    [Fact]
    public async Task RestoreAsync_Should_Restore_SoftDeleted_Invoice_And_Write_Restore_AuditLog()
    {
        var companyId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        var db = CreateSeededDb(companyId);

        var deletedInvoice = CreateInvoice(companyId, "00000201", 350000m, LifecycleStatus.ORIGINAL, isDeleted: true);
        deletedInvoice.DeletedReason = "Kế toán xóa nhầm";
        deletedInvoice.DeletedBy = Guid.NewGuid();
        deletedInvoice.DeletedAt = DateTimeOffset.UtcNow.AddMinutes(-30);
        db.InvoicesList.Add(deletedInvoice);

        var auditLog = new RecordingAuditLogService();
        var invoiceService = CreateInvoiceService(
            db,
            new FakeCurrentUser(companyId, adminId, UserRole.ADMIN),
            new DataMaskingService(),
            auditLog);

        var response = await invoiceService.RestoreAsync(deletedInvoice.Id);

        response.Id.Should().Be(deletedInvoice.Id);
        response.IsDeleted.Should().BeFalse();
        deletedInvoice.Deleted.Should().BeFalse();
        deletedInvoice.DeletedReason.Should().BeNull();
        deletedInvoice.DeletedBy.Should().BeNull();
        deletedInvoice.DeletedAt.Should().BeNull();

        auditLog.Entries.Should().ContainSingle(e =>
            e.Action == "RESTORE" &&
            e.EntityType == "Invoice" &&
            e.EntityId == deletedInvoice.Id.ToString() &&
            e.UserId == adminId);
    }

    [Theory]
    [InlineData(UserRole.ACCOUNTANT)]
    [InlineData(UserRole.OWNER)]
    public async Task RestoreAsync_Should_Throw_403_For_NonAdmin(UserRole role)
    {
        var companyId = Guid.NewGuid();
        var db = CreateSeededDb(companyId);
        var deletedInvoice = CreateInvoice(companyId, "00000202", 350000m, LifecycleStatus.ORIGINAL, isDeleted: true);
        db.InvoicesList.Add(deletedInvoice);

        var invoiceService = CreateInvoiceService(
            db,
            new FakeCurrentUser(companyId, Guid.NewGuid(), role),
            new DataMaskingService(),
            new RecordingAuditLogService());

        var act = () => invoiceService.RestoreAsync(deletedInvoice.Id);

        var ex = (await act.Should().ThrowAsync<DomainException>()).Which;
        ex.StatusCode.Should().Be(403);
        ex.ErrorCode.Should().Be("FORBIDDEN");
        deletedInvoice.Deleted.Should().BeTrue();
    }

    [Fact]
    public async Task RestoreAsync_Should_Throw_409_When_Active_Invoice_With_Same_Key_Exists()
    {
        var companyId = Guid.NewGuid();
        var db = CreateSeededDb(companyId);

        var activeInvoice = CreateInvoice(companyId, "00000203", 500000m, LifecycleStatus.ORIGINAL, isDeleted: false);
        var deletedDuplicate = CreateInvoice(companyId, "00000203", 500000m, LifecycleStatus.ORIGINAL, isDeleted: true);
        deletedDuplicate.DeletedReason = "Trùng bản cũ";
        db.InvoicesList.AddRange(new[] { activeInvoice, deletedDuplicate });

        var auditLog = new RecordingAuditLogService();
        var invoiceService = CreateInvoiceService(
            db,
            new FakeCurrentUser(companyId, Guid.NewGuid(), UserRole.ADMIN),
            new DataMaskingService(),
            auditLog);

        var act = () => invoiceService.RestoreAsync(deletedDuplicate.Id);

        var ex = (await act.Should().ThrowAsync<DuplicateInvoiceException>()).Which;
        ex.StatusCode.Should().Be(409);
        ex.ErrorCode.Should().Be("DUPLICATE_INVOICE");
        deletedDuplicate.Deleted.Should().BeTrue();
        auditLog.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task RestoreAsync_Should_Throw_400_When_Invoice_Is_Already_Active()
    {
        var companyId = Guid.NewGuid();
        var db = CreateSeededDb(companyId);
        var activeInvoice = CreateInvoice(companyId, "00000204", 500000m, LifecycleStatus.ORIGINAL, isDeleted: false);
        db.InvoicesList.Add(activeInvoice);

        var invoiceService = CreateInvoiceService(
            db,
            new FakeCurrentUser(companyId, Guid.NewGuid(), UserRole.ADMIN),
            new DataMaskingService(),
            new RecordingAuditLogService());

        var act = () => invoiceService.RestoreAsync(activeInvoice.Id);

        var ex = (await act.Should().ThrowAsync<DomainException>()).Which;
        ex.StatusCode.Should().Be(400);
        ex.ErrorCode.Should().Be("INVOICE_NOT_DELETED");
    }

    private static FakeAppDbContext CreateSeededDb(Guid companyId)
    {
        var db = new FakeAppDbContext();
        db.CompaniesList.Add(new Company
        {
            Id = companyId,
            Name = "HỘ KINH DOANH TEST",
            TaxCode = "099000000243",
            SettingsJson = "{\"roundingTolerance\":1,\"priceSpikeThresholdPct\":15,\"certExpiryAlertDays\":[30,14,7],\"maskSensitiveFieldsForOwner\":true}"
        });
        return db;
    }

    private static InvoiceService CreateInvoiceService(
        IAppDbContext db,
        ICurrentUser currentUser,
        IDataMaskingService masking,
        IAuditLogService? auditLogService = null) => new(
            db,
            currentUser,
            null!,
            null!,
            null!,
            null!,
            null!,
            null!,
            masking,
            auditLogService ?? new RecordingAuditLogService(),
            null!,
            null!,
            null!);

    private static Invoice CreateInvoice(
        Guid companyId,
        string invoiceNumber,
        decimal totalAmount,
        LifecycleStatus lifecycleStatus,
        bool isDeleted = false,
        string currencyCode = "VND",
        decimal? exchangeRate = 1m,
        decimal totalVat = 0m)
    {
        var invoice = BuildInvoiceEntity(companyId, invoiceNumber, totalAmount, lifecycleStatus, isDeleted, currencyCode, exchangeRate, totalVat);
        invoice.RecalculateVndTotals();
        return invoice;
    }

    private static Invoice BuildInvoiceEntity(
        Guid companyId,
        string invoiceNumber,
        decimal totalAmount,
        LifecycleStatus lifecycleStatus,
        bool isDeleted,
        string currencyCode,
        decimal? exchangeRate,
        decimal totalVat) => new()
    {
        Id = Guid.NewGuid(),
        CompanyId = companyId,
        Direction = InvoiceDirection.INPUT,
        TemplateCode = "1",
        SerialCode = "C26TAA",
        InvoiceNumber = invoiceNumber,
        IssueDate = new DateOnly(2026, 11, 25),
        SellerTaxCode = "9900000909",
        SellerName = "NCC TEST",
        CurrencyCode = currencyCode,
        ExchangeRate = exchangeRate,
        TotalBeforeTax = totalAmount - totalVat,
        TotalVat = totalVat,
        TotalDiscount = 0m,
        TotalAmount = totalAmount,
        LifecycleStatus = lifecycleStatus,
        AuditStatus = AuditStatus.VERIFIED,
        Deleted = isDeleted,
        CreatedDate = DateTimeOffset.UtcNow
    };

    private sealed class FakeCurrentUser : ICurrentUser
    {
        public FakeCurrentUser(Guid companyId, Guid userId, UserRole role = UserRole.ACCOUNTANT)
        {
            CompanyId = companyId;
            UserId = userId;
            Role = role;
        }

        public Guid? UserId { get; }
        public Guid? CompanyId { get; }
        public string? Email => Role == UserRole.ADMIN ? "admin@local.test" : "accountant@local.test";
        public UserRole? Role { get; }
        public string? IpAddress => "127.0.0.1";
        public bool IsAuthenticated => true;
    }

    private sealed class RecordingAuditLogService : IAuditLogService
    {
        public List<(Guid CompanyId, Guid? UserId, string Action, string EntityType, string? EntityId)> Entries { get; } = new();

        public Task WriteAsync(
            Guid companyId,
            Guid? userId,
            string action,
            string entityType,
            string? entityId,
            object? payload,
            string? ipAddress,
            CancellationToken cancellationToken = default)
        {
            Entries.Add((companyId, userId, action, entityType, entityId));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeAppDbContext : IAppDbContext
    {
        public List<Company> CompaniesList { get; } = new();
        public List<Invoice> InvoicesList { get; } = new();
        public List<InvoiceItem> InvoiceItemsList { get; } = new();
        public List<AuditCheck> AuditChecksList { get; } = new();

        public DbSet<Company> Companies => new InMemoryDbSet<Company>(CompaniesList);
        public DbSet<User> Users => throw new NotImplementedException();
        public DbSet<Invoice> Invoices => new InMemoryDbSet<Invoice>(InvoicesList);
        public DbSet<InvoiceItem> InvoiceItems => new InMemoryDbSet<InvoiceItem>(InvoiceItemsList);
        public DbSet<InvoiceFile> InvoiceFiles => throw new NotImplementedException();
        public DbSet<AuditCheck> AuditChecks => new InMemoryDbSet<AuditCheck>(AuditChecksList);
        public DbSet<InvoicePaymentConfirmation> InvoicePaymentConfirmations => new InMemoryDbSet<InvoicePaymentConfirmation>(PaymentConfirmationsList);
        public List<InvoicePaymentConfirmation> PaymentConfirmationsList { get; } = new();
        public DbSet<PartnerTaxCache> PartnerTaxCaches => throw new NotImplementedException();
        public DbSet<ReconciliationSession> ReconciliationSessions => throw new NotImplementedException();
        public DbSet<AuditLog> AuditLogs => throw new NotImplementedException();
        public DbSet<RevokedRefreshToken> RevokedRefreshTokens => throw new NotImplementedException();
        public DbSet<EmailSyncConfig> EmailSyncConfigs => throw new NotImplementedException();
        public DbSet<EmailSyncLog> EmailSyncLogs => throw new NotImplementedException();
        public DbSet<EmailSyncMessage> EmailSyncMessages => throw new NotImplementedException();

        public void ClearTracking()
        {
        }

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) => Task.FromResult(1);

        public Task<TResult> ExecuteInTransactionAsync<TResult>(
            Func<CancellationToken, Task<TResult>> operation,
            CancellationToken cancellationToken = default) => operation(cancellationToken);
    }

    private sealed class InMemoryDbSet<T> : DbSet<T>, IQueryable<T>, IAsyncEnumerable<T>
        where T : class
    {
        private readonly List<T> _items;
        private readonly IQueryable<T> _queryable;

        public InMemoryDbSet(List<T> items)
        {
            _items = items;
            _queryable = items.AsQueryable();
        }

        public override IEntityType EntityType => null!;
        public Type ElementType => _queryable.ElementType;
        public Expression Expression => _queryable.Expression;
        public IQueryProvider Provider => new InMemoryAsyncQueryProvider<T>(_queryable.Provider);

        public override EntityEntry<T> Add(T entity)
        {
            _items.Add(entity);
            return null!;
        }

        public IEnumerator<T> GetEnumerator() => _items.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => _items.GetEnumerator();

        public override IAsyncEnumerator<T> GetAsyncEnumerator(CancellationToken cancellationToken = default) =>
            new InMemoryAsyncEnumerator<T>(_items.GetEnumerator());
    }

    private sealed class InMemoryAsyncQueryProvider<TEntity> : IAsyncQueryProvider
    {
        private readonly IQueryProvider _inner;

        public InMemoryAsyncQueryProvider(IQueryProvider inner) => _inner = inner;

        public IQueryable CreateQuery(Expression expression) =>
            new InMemoryAsyncEnumerable<TEntity>(StripEfMethods(expression));

        public IQueryable<TElement> CreateQuery<TElement>(Expression expression) =>
            new InMemoryAsyncEnumerable<TElement>(StripEfMethods(expression));

        public object? Execute(Expression expression) => _inner.Execute(StripEfMethods(expression));
        public TResult Execute<TResult>(Expression expression) => _inner.Execute<TResult>(StripEfMethods(expression));

        public TResult ExecuteAsync<TResult>(Expression expression, CancellationToken cancellationToken = default)
        {
            var stripped = StripEfMethods(expression);
            var expectedResultType = typeof(TResult).GetGenericArguments()[0];
            var executeMethod = typeof(IQueryProvider)
                .GetMethod(nameof(IQueryProvider.Execute), 1, new[] { typeof(Expression) })!
                .MakeGenericMethod(expectedResultType);
            var result = executeMethod.Invoke(_inner, new object[] { stripped });
            return (TResult)typeof(Task).GetMethod(nameof(Task.FromResult))!
                .MakeGenericMethod(expectedResultType)
                .Invoke(null, new[] { result })!;
        }

        private static Expression StripEfMethods(Expression expression) =>
            new EfMethodStrippingVisitor().Visit(expression);
    }

    private sealed class EfMethodStrippingVisitor : ExpressionVisitor
    {
        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node.Method.DeclaringType == typeof(EntityFrameworkQueryableExtensions) &&
                (node.Method.Name == nameof(EntityFrameworkQueryableExtensions.AsNoTracking) ||
                 node.Method.Name == nameof(EntityFrameworkQueryableExtensions.Include) ||
                 node.Method.Name == nameof(EntityFrameworkQueryableExtensions.IgnoreQueryFilters)) &&
                node.Arguments.Count >= 1)
            {
                return Visit(node.Arguments[0]);
            }

            return base.VisitMethodCall(node);
        }
    }

    private sealed class InMemoryAsyncEnumerable<T> : EnumerableQuery<T>, IAsyncEnumerable<T>, IQueryable<T>
    {
        public InMemoryAsyncEnumerable(Expression expression) : base(expression) { }

        public IAsyncEnumerator<T> GetAsyncEnumerator(CancellationToken cancellationToken = default) =>
            new InMemoryAsyncEnumerator<T>(this.AsEnumerable().GetEnumerator());

        IQueryProvider IQueryable.Provider => new InMemoryAsyncQueryProvider<T>(this);
    }

    private sealed class InMemoryAsyncEnumerator<T> : IAsyncEnumerator<T>
    {
        private readonly IEnumerator<T> _inner;
        public InMemoryAsyncEnumerator(IEnumerator<T> inner) => _inner = inner;
        public T Current => _inner.Current;
        public ValueTask<bool> MoveNextAsync() => new(_inner.MoveNext());
        public ValueTask DisposeAsync()
        {
            _inner.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
