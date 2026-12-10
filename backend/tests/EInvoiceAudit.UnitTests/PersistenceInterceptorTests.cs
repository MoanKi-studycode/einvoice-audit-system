using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Domain.Exceptions;
using EInvoiceAudit.Infrastructure.Persistence;
using EInvoiceAudit.Infrastructure.Persistence.Interceptors;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace EInvoiceAudit.UnitTests;

public sealed class PersistenceInterceptorTests
{
    private static readonly DateTimeOffset CreationTime = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ModificationTime = new(2026, 12, 2, 9, 30, 0, TimeSpan.Zero);

    private readonly string _databaseName = $"interceptors-{Guid.NewGuid():N}";
    private readonly AdjustableTimeProvider _clock = new(CreationTime);
    private readonly Guid _companyId = Guid.NewGuid();

    [Fact]
    public async Task Added_Entity_Should_Take_Creator_From_Authenticated_User_And_Ignore_Client_Supplied_Values()
    {
        var actorId = Guid.NewGuid();
        var spoofedCreator = Guid.NewGuid();
        await using var db = CreateContext(new StubCurrentUser(actorId));

        var company = new Company
        {
            Id = _companyId,
            Name = "Creator Probe",
            TaxCode = "0312345678",
            CreatedUser = spoofedCreator,
            CreatedDate = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero),
            UpdatedUser = spoofedCreator,
            UpdatedDate = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero)
        };
        db.Companies.Add(company);
        await db.SaveChangesAsync();

        var stored = await ReadCompanyAsync();
        stored.CreatedUser.Should().Be(actorId);
        stored.CreatedDate.Should().Be(CreationTime);
        stored.UpdatedUser.Should().BeNull();
        stored.UpdatedDate.Should().BeNull();
        stored.Deleted.Should().BeFalse();
    }

    [Fact]
    public async Task Added_Entity_Without_Authenticated_User_Should_Be_Recorded_As_System()
    {
        await using var db = CreateContext(StubCurrentUser.Anonymous);

        db.Companies.Add(new Company { Id = _companyId, Name = "System Seed", TaxCode = "0312345678" });
        await db.SaveChangesAsync();

        (await ReadCompanyAsync()).CreatedUser.Should().BeNull();
    }

    [Fact]
    public async Task Modified_Entity_Should_Stamp_Updater_And_Keep_Creation_Columns_Immutable()
    {
        var creatorId = Guid.NewGuid();
        var editorId = Guid.NewGuid();
        await SeedCompanyAsync(creatorId);

        _clock.UtcNow = ModificationTime;
        await using (var db = CreateContext(new StubCurrentUser(editorId)))
        {
            var company = await db.Companies.SingleAsync(c => c.Id == _companyId);
            company.Address = "Updated address";
            company.CreatedUser = editorId;
            company.CreatedDate = ModificationTime;
            await db.SaveChangesAsync();
        }

        var stored = await ReadCompanyAsync();
        stored.Address.Should().Be("Updated address");
        stored.UpdatedUser.Should().Be(editorId);
        stored.UpdatedDate.Should().Be(ModificationTime);
        stored.CreatedUser.Should().Be(creatorId);
        stored.CreatedDate.Should().Be(CreationTime);
    }

    [Fact]
    public async Task Removed_Entity_Should_Be_Persisted_As_Soft_Delete_And_Hidden_From_Default_Queries()
    {
        var actorId = Guid.NewGuid();
        var invoice = await SeedInvoiceAsync(actorId);
        var check = new AuditCheck
        {
            InvoiceId = invoice.Id,
            CheckCode = AuditCheckCode.SIGNATURE,
            Status = AuditCheckStatus.PASS,
            Message = "superseded run"
        };

        await using (var db = CreateContext(new StubCurrentUser(actorId)))
        {
            db.AuditChecks.Add(check);
            await db.SaveChangesAsync();
        }

        _clock.UtcNow = ModificationTime;
        await using (var db = CreateContext(new StubCurrentUser(actorId)))
        {
            var tracked = await db.AuditChecks.SingleAsync(c => c.Id == check.Id);
            db.AuditChecks.Remove(tracked);
            await db.SaveChangesAsync();
        }

        await using var verify = CreateContext(StubCurrentUser.Anonymous);
        (await verify.AuditChecks.AnyAsync(c => c.Id == check.Id)).Should().BeFalse();
        var persisted = await verify.AuditChecks.IgnoreQueryFilters().SingleAsync(c => c.Id == check.Id);
        persisted.Deleted.Should().BeTrue();
        persisted.UpdatedUser.Should().Be(actorId);
        persisted.UpdatedDate.Should().Be(ModificationTime);
        persisted.Message.Should().Be("superseded run");
    }

    [Fact]
    public async Task Child_Row_Referencing_Missing_Parent_Should_Be_Rejected()
    {
        await using var db = CreateContext(new StubCurrentUser(Guid.NewGuid()));
        db.AuditChecks.Add(new AuditCheck
        {
            InvoiceId = Guid.NewGuid(),
            CheckCode = AuditCheckCode.MATH,
            Status = AuditCheckStatus.PASS,
            Message = "orphan"
        });

        var save = async () => await db.SaveChangesAsync();

        var thrown = await save.Should().ThrowAsync<ReferentialIntegrityException>();
        thrown.Which.DependentEntity.Should().Be(nameof(AuditCheck));
        thrown.Which.PrincipalEntity.Should().Be(nameof(Invoice));
        thrown.Which.ErrorCode.Should().Be(ReferentialIntegrityException.Code);
        thrown.Which.StatusCode.Should().Be(409);
    }

    [Fact]
    public async Task Child_Row_Referencing_Soft_Deleted_Parent_Should_Be_Rejected()
    {
        var actorId = Guid.NewGuid();
        var invoice = await SeedInvoiceAsync(actorId, deleted: true);
        await using var db = CreateContext(new StubCurrentUser(actorId));
        db.InvoiceItems.Add(new InvoiceItem { InvoiceId = invoice.Id, LineNo = 1, ItemName = "late item" });

        var save = async () => await db.SaveChangesAsync();

        await save.Should().ThrowAsync<ReferentialIntegrityException>();
    }

    [Fact]
    public async Task Child_Row_Referencing_Existing_Untracked_Parent_Should_Be_Saved()
    {
        var actorId = Guid.NewGuid();
        var invoice = await SeedInvoiceAsync(actorId);

        await using (var db = CreateContext(new StubCurrentUser(actorId)))
        {
            db.InvoiceItems.Add(new InvoiceItem { InvoiceId = invoice.Id, LineNo = 1, ItemName = "valid item" });
            await db.SaveChangesAsync();
        }

        await using var verify = CreateContext(StubCurrentUser.Anonymous);
        (await verify.InvoiceItems.CountAsync(i => i.InvoiceId == invoice.Id)).Should().Be(1);
    }

    [Fact]
    public async Task Parent_And_Children_Added_Together_Should_Be_Saved()
    {
        var actorId = Guid.NewGuid();
        await using (var db = CreateContext(new StubCurrentUser(actorId)))
        {
            var company = new Company { Id = _companyId, Name = "Aggregate", TaxCode = "0312345678" };
            var invoice = BuildInvoice();
            invoice.Items.Add(new InvoiceItem { InvoiceId = invoice.Id, LineNo = 1, ItemName = "item" });
            invoice.AuditChecks.Add(new AuditCheck
            {
                InvoiceId = invoice.Id,
                CheckCode = AuditCheckCode.MATH,
                Status = AuditCheckStatus.PASS,
                Message = "ok"
            });
            db.Companies.Add(company);
            db.Invoices.Add(invoice);
            await db.SaveChangesAsync();
        }

        await using var verify = CreateContext(StubCurrentUser.Anonymous);
        (await verify.Invoices.Include(i => i.Items).Include(i => i.AuditChecks).SingleAsync())
            .Should().Match<Invoice>(i => i.Items.Count == 1 && i.AuditChecks.Count == 1 && i.CreatedUser == actorId);
    }

    [Fact]
    public async Task Repointing_Foreign_Key_To_Missing_Parent_Should_Be_Rejected()
    {
        var actorId = Guid.NewGuid();
        var invoice = await SeedInvoiceAsync(actorId);
        var item = new InvoiceItem { InvoiceId = invoice.Id, LineNo = 1, ItemName = "movable" };
        await using (var db = CreateContext(new StubCurrentUser(actorId)))
        {
            db.InvoiceItems.Add(item);
            await db.SaveChangesAsync();
        }

        await using var editor = CreateContext(new StubCurrentUser(actorId));
        var tracked = await editor.InvoiceItems.SingleAsync(i => i.Id == item.Id);
        tracked.InvoiceId = Guid.NewGuid();

        var save = async () => await editor.SaveChangesAsync();

        await save.Should().ThrowAsync<ReferentialIntegrityException>();
    }

    private AppDbContext CreateContext(ICurrentUser currentUser)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(_databaseName)
            .AddInterceptors(
                new AuditableEntitySaveChangesInterceptor(currentUser, _clock),
                new ApplicationReferentialIntegrityInterceptor())
            .Options;
        return new AppDbContext(options);
    }

    private async Task SeedCompanyAsync(Guid actorId)
    {
        await using var db = CreateContext(new StubCurrentUser(actorId));
        db.Companies.Add(new Company { Id = _companyId, Name = "Seed", TaxCode = "0312345678" });
        await db.SaveChangesAsync();
    }

    private async Task<Invoice> SeedInvoiceAsync(Guid actorId, bool deleted = false)
    {
        await SeedCompanyAsync(actorId);
        var invoice = BuildInvoice();
        invoice.Deleted = deleted;
        await using var db = CreateContext(new StubCurrentUser(actorId));
        db.Invoices.Add(invoice);
        await db.SaveChangesAsync();
        return invoice;
    }

    private Invoice BuildInvoice() => new()
    {
        Id = Guid.NewGuid(),
        CompanyId = _companyId,
        Direction = InvoiceDirection.INPUT,
        TemplateCode = "1",
        SerialCode = "C26UNT",
        InvoiceNumber = "1",
        IssueDate = new DateOnly(2026, 11, 30),
        SellerTaxCode = "0312345678",
        SellerName = "Seller",
        AuditStatus = AuditStatus.VERIFIED
    };

    private async Task<Company> ReadCompanyAsync()
    {
        await using var db = CreateContext(StubCurrentUser.Anonymous);
        return await db.Companies.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == _companyId);
    }

    private sealed class AdjustableTimeProvider : TimeProvider
    {
        public AdjustableTimeProvider(DateTimeOffset utcNow) => UtcNow = utcNow;

        public DateTimeOffset UtcNow { get; set; }

        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    private sealed class StubCurrentUser : ICurrentUser
    {
        public static readonly StubCurrentUser Anonymous = new(null);

        public StubCurrentUser(Guid? userId) => UserId = userId;

        public Guid? UserId { get; }
        public Guid? CompanyId => null;
        public string? Email => null;
        public UserRole? Role => null;
        public bool IsAuthenticated => UserId.HasValue;
        public string? IpAddress => null;
    }
}
