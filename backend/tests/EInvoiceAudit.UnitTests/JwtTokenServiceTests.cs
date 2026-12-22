using System.Collections;
using System.IdentityModel.Tokens.Jwt;
using System.Linq.Expressions;
using System.Security.Claims;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Security;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.Extensions.Options;

namespace EInvoiceAudit.UnitTests;

public class JwtTokenServiceTests
{
    private static JwtTokenService CreateService(FakeAppDbContext? dbContext = null)
    {
        var options = Options.Create(new JwtOptions
        {
            Secret = "unit_test_secret_key_that_is_at_least_32_bytes_long!",
            Issuer = "EInvoiceAuditApi",
            Audience = "EInvoiceAuditWeb",
            AccessTokenMinutes = 30,
            RefreshTokenDays = 7
        });
        return new JwtTokenService(options, dbContext ?? new FakeAppDbContext());
    }

    private static User CreateTestUser(UserRole role = UserRole.ADMIN) => new()
    {
        Id = Guid.NewGuid(),
        CompanyId = Guid.NewGuid(),
        Email = "tester@local.test",
        FullName = "Test User",
        Role = role,
        IsActive = true
    };

    [Fact]
    public void GenerateAccessToken_Should_Include_Expected_Claims_And_Expiry()
    {
        var service = CreateService();
        var user = CreateTestUser(UserRole.ACCOUNTANT);

        var result = service.GenerateAccessToken(user);

        result.ExpiresInSeconds.Should().Be(1800);
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(result.Token);
        jwt.Issuer.Should().Be("EInvoiceAuditApi");
        jwt.Audiences.Should().Contain("EInvoiceAuditWeb");
        jwt.Claims.First(c => c.Type == JwtRegisteredClaimNames.Sub).Value.Should().Be(user.Id.ToString());
        jwt.Claims.First(c => c.Type == JwtTokenService.CompanyIdClaim).Value.Should().Be(user.CompanyId.ToString());
        jwt.Claims.First(c => c.Type == ClaimTypes.Role).Value.Should().Be("ACCOUNTANT");
        jwt.Claims.First(c => c.Type == JwtTokenService.TokenTypeClaim).Value.Should().Be("access");
    }

    [Fact]
    public async Task RefreshToken_Should_Validate_And_Persist_Revocation_Across_Service_Instances()
    {
        var db = new FakeAppDbContext();
        var serviceBeforeRestart = CreateService(db);
        var user = CreateTestUser();

        var refresh = serviceBeforeRestart.GenerateRefreshToken(user);
        var claims = serviceBeforeRestart.ValidateRefreshToken(refresh.Token);

        claims.Should().NotBeNull();
        claims!.UserId.Should().Be(user.Id);
        claims.CompanyId.Should().Be(user.CompanyId);
        claims.Jti.Should().Be(refresh.Jti);
        (await serviceBeforeRestart.IsRefreshTokenRevokedAsync(claims.Jti)).Should().BeFalse();

        await serviceBeforeRestart.RevokeRefreshTokenAsync(claims.Jti, claims.UserId, claims.ExpiresAtUtc);

        db.RevokedRefreshTokensList.Should().ContainSingle(x =>
            x.Jti == claims.Jti &&
            x.UserId == user.Id &&
            x.ExpiresAt == claims.ExpiresAtUtc);

        var serviceAfterRestart = CreateService(db);
        (await serviceAfterRestart.IsRefreshTokenRevokedAsync(claims.Jti)).Should().BeTrue();
    }

    [Fact]
    public async Task RevokeRefreshTokenAsync_Should_Prune_Expired_Records_And_Be_Idempotent()
    {
        var db = new FakeAppDbContext();
        var now = DateTimeOffset.UtcNow;
        db.RevokedRefreshTokensList.AddRange(new[]
        {
            new RevokedRefreshToken
            {
                Jti = "expired_jti_1",
                UserId = Guid.NewGuid(),
                ExpiresAt = now.AddMinutes(-10),
                RevokedAt = now.AddDays(-1)
            },
            new RevokedRefreshToken
            {
                Jti = "active_revoked_jti",
                UserId = Guid.NewGuid(),
                ExpiresAt = now.AddHours(6),
                RevokedAt = now.AddMinutes(-5)
            }
        });

        var service = CreateService(db);
        var user = CreateTestUser();
        var refresh = service.GenerateRefreshToken(user);

        await service.RevokeRefreshTokenAsync(refresh.Jti, user.Id, refresh.ExpiresAtUtc);
        await service.RevokeRefreshTokenAsync(refresh.Jti, user.Id, refresh.ExpiresAtUtc);

        db.RevokedRefreshTokensList.Should().NotContain(x => x.Jti == "expired_jti_1");
        db.RevokedRefreshTokensList.Should().ContainSingle(x => x.Jti == "active_revoked_jti");
        db.RevokedRefreshTokensList.Should().ContainSingle(x => x.Jti == refresh.Jti && x.UserId == user.Id);
        (await service.IsRefreshTokenRevokedAsync(refresh.Jti)).Should().BeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task IsRefreshTokenRevokedAsync_Should_Return_True_For_Blank_Jti(string jti)
    {
        var service = CreateService();

        (await service.IsRefreshTokenRevokedAsync(jti)).Should().BeTrue();
    }

    [Fact]
    public void ValidateRefreshToken_Should_Reject_AccessToken()
    {
        var service = CreateService();
        var user = CreateTestUser();

        var access = service.GenerateAccessToken(user);

        service.ValidateRefreshToken(access.Token).Should().BeNull();
    }

    [Fact]
    public void Constructor_Should_Reject_Short_Secret()
    {
        var options = Options.Create(new JwtOptions { Secret = "too_short" });
        var act = () => new JwtTokenService(options, new FakeAppDbContext());

        act.Should().Throw<InvalidOperationException>();
    }

    private sealed class FakeAppDbContext : IAppDbContext
    {
        public List<RevokedRefreshToken> RevokedRefreshTokensList { get; } = new();

        public DbSet<Company> Companies => throw new NotImplementedException();
        public DbSet<User> Users => throw new NotImplementedException();
        public DbSet<Invoice> Invoices => throw new NotImplementedException();
        public DbSet<InvoiceItem> InvoiceItems => throw new NotImplementedException();
        public DbSet<InvoiceFile> InvoiceFiles => throw new NotImplementedException();
        public DbSet<AuditCheck> AuditChecks => throw new NotImplementedException();
        public DbSet<InvoicePaymentConfirmation> InvoicePaymentConfirmations => throw new NotImplementedException();
        public DbSet<PartnerTaxCache> PartnerTaxCaches => throw new NotImplementedException();
        public DbSet<ReconciliationSession> ReconciliationSessions => throw new NotImplementedException();
        public DbSet<AuditLog> AuditLogs => throw new NotImplementedException();
        public DbSet<RevokedRefreshToken> RevokedRefreshTokens =>
            new InMemoryDbSet<RevokedRefreshToken>(RevokedRefreshTokensList);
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

        public override void RemoveRange(IEnumerable<T> entities)
        {
            foreach (var entity in entities.ToList())
            {
                _items.Remove(entity);
            }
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
