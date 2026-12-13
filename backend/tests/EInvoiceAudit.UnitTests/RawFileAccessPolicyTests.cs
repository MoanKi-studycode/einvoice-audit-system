using System.Reflection;
using EInvoiceAudit.Api.Controllers;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Security;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Application.Features.Invoices;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Domain.Exceptions;
using EInvoiceAudit.Infrastructure.Security;
using FluentAssertions;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;

namespace EInvoiceAudit.UnitTests;

public class RawFileAccessPolicyTests
{
    [Theory]
    [InlineData(UserRole.ADMIN, true)]
    [InlineData(UserRole.ACCOUNTANT, true)]
    [InlineData(UserRole.OWNER, false)]
    [InlineData(null, false)]
    public void CanAccessRawFiles_Should_Allow_Only_Admin_And_Accountant(UserRole? role, bool expected)
    {
        InvoiceService.CanAccessRawFiles(role).Should().Be(expected);
    }

    [Fact]
    public async Task Owner_Download_Should_Be_Forbidden_Before_Touching_Database_Storage_Or_Audit_Log()
    {
        var harness = new Harness(UserRole.OWNER);

        var act = () => harness.Service.DownloadFileAsync(Guid.NewGuid(), Guid.NewGuid());

        var error = (await act.Should().ThrowAsync<ForbiddenDomainException>()).Which;
        error.StatusCode.Should().Be(403);
        error.ErrorCode.Should().Be("FORBIDDEN");
        harness.AssertNoDependencyTouched();
    }

    [Fact]
    public async Task Owner_Export_Zip_Should_Be_Forbidden_Before_Validation_Database_Storage_Or_Audit_Log()
    {
        var harness = new Harness(UserRole.OWNER);

        var act = () => harness.Service.ExportZipAsync(new ExportZipRequest(new[] { Guid.NewGuid() }));

        var error = (await act.Should().ThrowAsync<ForbiddenDomainException>()).Which;
        error.StatusCode.Should().Be(403);
        harness.AssertNoDependencyTouched();
    }

    [Theory]
    [InlineData(UserRole.ADMIN)]
    [InlineData(UserRole.ACCOUNTANT)]
    public async Task Admin_And_Accountant_Should_Pass_The_Raw_File_Guard(UserRole role)
    {
        var harness = new Harness(role);

        var download = () => harness.Service.DownloadFileAsync(Guid.NewGuid(), Guid.NewGuid());
        var export = () => harness.Service.ExportZipAsync(new ExportZipRequest(new[] { Guid.NewGuid() }));

        await download.Should().NotThrowAsync<ForbiddenDomainException>();
        await export.Should().NotThrowAsync<ForbiddenDomainException>();
        harness.DbContext.Calls.Should().NotBeEmpty();
        harness.ExportZipValidator.Calls.Should().NotBeEmpty();
    }

    [Theory]
    [InlineData(nameof(InvoicesController.DownloadFile))]
    [InlineData(nameof(InvoicesController.ExportZip))]
    public void Raw_File_Endpoints_Should_Require_Accountant_Or_Admin_Policy(string actionName)
    {
        var action = typeof(InvoicesController).GetMethod(actionName, BindingFlags.Public | BindingFlags.Instance)!;

        action.GetCustomAttributes<AuthorizeAttribute>()
            .Select(a => a.Policy)
            .Should().Contain(AuthPolicies.RequireAccountantOrAdmin);
    }

    private sealed class Harness
    {
        public Harness(UserRole role)
        {
            DbContext = RecordingProxy<IAppDbContext>.Create();
            FileStorage = RecordingProxy<IFileStorage>.Create();
            AuditLog = RecordingProxy<IAuditLogService>.Create();
            ExportZipValidator = RecordingProxy<IValidator<ExportZipRequest>>.Create();

            Service = new InvoiceService(
                (IAppDbContext)(object)DbContext,
                new FixedCurrentUser(role),
                RecordingProxy<IFileSecurityGuard>.CreateTyped(),
                (IFileStorage)(object)FileStorage,
                RecordingProxy<IXmlAuditEngine>.CreateTyped(),
                RecordingProxy<IXmlInvoiceParser>.CreateTyped(),
                RecordingProxy<IPdfParser>.CreateTyped(),
                RecordingProxy<IPdfXmlCrossChecker>.CreateTyped(),
                new DataMaskingService(),
                (IAuditLogService)(object)AuditLog,
                RecordingProxy<IValidator<ManualKeyRequest>>.CreateTyped(),
                RecordingProxy<IValidator<SoftDeleteInvoiceRequest>>.CreateTyped(),
                (IValidator<ExportZipRequest>)(object)ExportZipValidator);
        }

        public InvoiceService Service { get; }
        public RecordingProxy<IAppDbContext> DbContext { get; }
        public RecordingProxy<IFileStorage> FileStorage { get; }
        public RecordingProxy<IAuditLogService> AuditLog { get; }
        public RecordingProxy<IValidator<ExportZipRequest>> ExportZipValidator { get; }

        public void AssertNoDependencyTouched()
        {
            DbContext.Calls.Should().BeEmpty();
            FileStorage.Calls.Should().BeEmpty();
            AuditLog.Calls.Should().BeEmpty();
            ExportZipValidator.Calls.Should().BeEmpty();
        }
    }

    private sealed class FixedCurrentUser(UserRole role) : ICurrentUser
    {
        public Guid? UserId { get; } = Guid.NewGuid();
        public Guid? CompanyId { get; } = Guid.NewGuid();
        public string? Email => "user@local.test";
        public UserRole? Role => role;
        public string? IpAddress => "127.0.0.1";
        public bool IsAuthenticated => true;
    }

    public class RecordingProxy<T> : DispatchProxy where T : class
    {
        private readonly List<string> _calls = new();

        public IReadOnlyList<string> Calls => _calls;

        public static RecordingProxy<T> Create() => (RecordingProxy<T>)(object)DispatchProxy.Create<T, RecordingProxy<T>>();

        public static T CreateTyped() => DispatchProxy.Create<T, RecordingProxy<T>>();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            _calls.Add(targetMethod?.Name ?? "<unknown>");
            throw new InvalidOperationException($"Unexpected call to {typeof(T).Name}.{targetMethod?.Name}.");
        }
    }
}
