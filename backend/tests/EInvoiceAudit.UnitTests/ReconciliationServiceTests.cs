using System.Collections;
using System.Linq.Expressions;
using ClosedXML.Excel;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Application.Features.Reconciliation;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Excel;
using EInvoiceAudit.Infrastructure.Security;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;

namespace EInvoiceAudit.UnitTests;

public class ReconciliationServiceTests
{
    [Theory]
    [InlineData("Hóa đơn đã bị hủy", LifecycleStatus.CANCELLED)]
    [InlineData("Đã hủy", LifecycleStatus.CANCELLED)]
    [InlineData("CANCELLED", LifecycleStatus.CANCELLED)]
    [InlineData("Hóa đơn đã bị thay thế", LifecycleStatus.REPLACED)]
    [InlineData("Bị thay thế", LifecycleStatus.REPLACED)]
    [InlineData("REPLACED", LifecycleStatus.REPLACED)]
    [InlineData("Hóa đơn đã bị điều chỉnh", LifecycleStatus.ADJUSTED)]
    [InlineData("ADJUSTED", LifecycleStatus.ADJUSTED)]
    [InlineData("Hóa đơn mới", LifecycleStatus.ORIGINAL)]
    [InlineData("Hóa đơn đã chuyển cơ quan thuế", LifecycleStatus.ORIGINAL)]
    [InlineData(null, null)]
    [InlineData("   ", null)]
    public void ClassifyGdtLifecycleStatus_Should_Identify_Cancelled_Replaced_Adjusted_And_Original(
        string? rawStatus,
        LifecycleStatus? expected)
    {
        ReconciliationService.ClassifyGdtLifecycleStatus(rawStatus).Should().Be(expected);
    }

    [Fact]
    public async Task RunAsync_Should_Flag_Original_Internal_Invoices_Cancelled_Or_Replaced_On_Gdt_As_Mismatch()
    {
        var companyId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var db = new FakeAppDbContext();
        db.CompaniesList.Add(new Company
        {
            Id = companyId,
            Name = "HỘ KINH DOANH TEST",
            TaxCode = "099000000243",
            SettingsJson = "{\"roundingTolerance\":1,\"priceSpikeThresholdPct\":15,\"certExpiryAlertDays\":[30,14,7],\"maskSensitiveFieldsForOwner\":true}"
        });

        var invCancelledOnGdt = CreateInvoice(companyId, "00000001", 500000m, LifecycleStatus.ORIGINAL);
        var invReplacedOnGdt = CreateInvoice(companyId, "00000002", 700000m, LifecycleStatus.ORIGINAL);
        var invAlreadyCancelledLocally = CreateInvoice(companyId, "00000003", 300000m, LifecycleStatus.CANCELLED);
        var invAlreadyReplacedLocally = CreateInvoice(companyId, "00000004", 400000m, LifecycleStatus.REPLACED);
        var invNormalMatched = CreateInvoice(companyId, "00000005", 600000m, LifecycleStatus.ORIGINAL);
        var invAmountMismatch = CreateInvoice(companyId, "00000006", 800000m, LifecycleStatus.ORIGINAL);

        db.InvoicesList.AddRange(new[]
        {
            invCancelledOnGdt,
            invReplacedOnGdt,
            invAlreadyCancelledLocally,
            invAlreadyReplacedLocally,
            invNormalMatched,
            invAmountMismatch
        });

        var gdtExcelBytes = BuildGdtExcel(new[]
        {
            ("9900000909", "1", "C26TAA", "00000001", "25/11/2026", 500000m, "Hóa đơn đã bị hủy"),
            ("9900000909", "1", "C26TAA", "00000002", "25/11/2026", 700000m, "Hóa đơn đã bị thay thế"),
            ("9900000909", "1", "C26TAA", "00000003", "25/11/2026", 300000m, "Hóa đơn đã bị hủy"),
            ("9900000909", "1", "C26TAA", "00000004", "25/11/2026", 400000m, "Hóa đơn đã bị thay thế"),
            ("9900000909", "1", "C26TAA", "00000005", "25/11/2026", 600000m, "Hóa đơn mới"),
            ("9900000909", "1", "C26TAA", "00000006", "25/11/2026", 850000m, "Hóa đơn mới")
        });

        var service = new ReconciliationService(
            db,
            new FakeCurrentUser(companyId, userId),
            new GdtExcelParser(),
            new NoOpGdtZipXmlParser(),
            new DataMaskingService(),
            new NoOpAuditLogService());

        var response = await service.RunAsync(new ReconciliationRunRequest(
            Direction: InvoiceDirection.INPUT,
            PeriodFrom: new DateOnly(2026, 11, 1),
            PeriodTo: new DateOnly(2026, 11, 30),
            FileName: "gdt-bang-ke.xlsx",
            FileContent: gdtExcelBytes));

        response.Summary.MatchedCount.Should().Be(3);
        response.Matched.Select(m => m.InvoiceNumber).Should().BeEquivalentTo(new[] { "00000003", "00000004", "00000005" });

        response.Summary.MissingOrMismatchInGdtCount.Should().Be(3);
        response.Summary.MissingInInternalCount.Should().Be(0);

        var cancelledMismatch = response.MissingOrMismatchInGdt.Should()
            .ContainSingle(m => m.InvoiceNumber == "00000001").Subject;
        cancelledMismatch.ReasonCode.Should().Be(ReconciliationService.StatusMismatchGdtCancelledCode);
        cancelledMismatch.GdtStatus.Should().Be("Hóa đơn đã bị hủy");
        cancelledMismatch.GdtTotalAmount.Should().Be(500000m);

        var replacedMismatch = response.MissingOrMismatchInGdt.Should()
            .ContainSingle(m => m.InvoiceNumber == "00000002").Subject;
        replacedMismatch.ReasonCode.Should().Be(ReconciliationService.StatusMismatchGdtReplacedCode);
        replacedMismatch.GdtStatus.Should().Be("Hóa đơn đã bị thay thế");
        replacedMismatch.GdtTotalAmount.Should().Be(700000m);

        var amountMismatch = response.MissingOrMismatchInGdt.Should()
            .ContainSingle(m => m.InvoiceNumber == "00000006").Subject;
        amountMismatch.ReasonCode.Should().Be("AMOUNT_MISMATCH");
        amountMismatch.GdtStatus.Should().Be("Hóa đơn mới");
    }

    private static Invoice CreateInvoice(Guid companyId, string invoiceNumber, decimal totalAmount, LifecycleStatus lifecycleStatus) => new()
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
        TotalBeforeTax = totalAmount,
        TotalVat = 0m,
        TotalDiscount = 0m,
        TotalAmount = totalAmount,
        LifecycleStatus = lifecycleStatus,
        AuditStatus = AuditStatus.VERIFIED,
        Deleted = false
    };

    private static byte[] BuildGdtExcel(
        IEnumerable<(string SellerTax, string Template, string Serial, string Number, string IssueDate, decimal Total, string Status)> rows)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("BangKe");
        ws.Cell(1, 1).Value = "Mẫu số";
        ws.Cell(1, 2).Value = "Ký hiệu hóa đơn";
        ws.Cell(1, 3).Value = "Số hóa đơn";
        ws.Cell(1, 4).Value = "Ngày lập";
        ws.Cell(1, 5).Value = "MST người bán";
        ws.Cell(1, 6).Value = "Tên người bán";
        ws.Cell(1, 7).Value = "Tổng tiền thanh toán";
        ws.Cell(1, 8).Value = "Trạng thái hóa đơn";

        var rowIndex = 2;
        foreach (var r in rows)
        {
            ws.Cell(rowIndex, 1).Value = r.Template;
            ws.Cell(rowIndex, 2).Value = r.Serial;
            ws.Cell(rowIndex, 3).Value = r.Number;
            ws.Cell(rowIndex, 4).Value = r.IssueDate;
            ws.Cell(rowIndex, 5).Value = r.SellerTax;
            ws.Cell(rowIndex, 6).Value = "NCC TEST";
            ws.Cell(rowIndex, 7).Value = r.Total;
            ws.Cell(rowIndex, 8).Value = r.Status;
            rowIndex++;
        }

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private sealed class FakeCurrentUser : ICurrentUser
    {
        public FakeCurrentUser(Guid companyId, Guid userId)
        {
            CompanyId = companyId;
            UserId = userId;
        }

        public Guid? UserId { get; }
        public Guid? CompanyId { get; }
        public string? Email => "accountant@local.test";
        public UserRole? Role => UserRole.ACCOUNTANT;
        public string? IpAddress => "127.0.0.1";
        public bool IsAuthenticated => true;
    }

    private sealed class NoOpGdtZipXmlParser : IGdtZipXmlParser
    {
        public Task<IReadOnlyList<GdtInvoiceRecord>> ParseAsync(Stream zipStream, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<GdtInvoiceRecord>>(Array.Empty<GdtInvoiceRecord>());
    }

    private sealed class NoOpAuditLogService : IAuditLogService
    {
        public Task WriteAsync(
            Guid companyId,
            Guid? userId,
            string action,
            string entityType,
            string? entityId,
            object? payload,
            string? ipAddress,
            CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FakeAppDbContext : IAppDbContext
    {
        public List<Company> CompaniesList { get; } = new();
        public List<Invoice> InvoicesList { get; } = new();
        public List<ReconciliationSession> SessionsList { get; } = new();

        public DbSet<Company> Companies => new InMemoryDbSet<Company>(CompaniesList);
        public DbSet<User> Users => throw new NotImplementedException();
        public DbSet<Invoice> Invoices => new InMemoryDbSet<Invoice>(InvoicesList);
        public DbSet<InvoiceItem> InvoiceItems => throw new NotImplementedException();
        public DbSet<InvoiceFile> InvoiceFiles => throw new NotImplementedException();
        public DbSet<AuditCheck> AuditChecks => throw new NotImplementedException();
        public DbSet<InvoicePaymentConfirmation> InvoicePaymentConfirmations => throw new NotImplementedException();
        public DbSet<PartnerTaxCache> PartnerTaxCaches => throw new NotImplementedException();
        public DbSet<ReconciliationSession> ReconciliationSessions => new InMemoryDbSet<ReconciliationSession>(SessionsList);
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
                node.Method.Name == nameof(EntityFrameworkQueryableExtensions.AsNoTracking) &&
                node.Arguments.Count == 1)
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
