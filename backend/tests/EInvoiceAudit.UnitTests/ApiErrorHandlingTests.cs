using System.Text.Json;
using System.Text.RegularExpressions;
using EInvoiceAudit.Api.Filters;
using EInvoiceAudit.Api.Middlewares;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Application.Validators;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Domain.Exceptions;
using FluentAssertions;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace EInvoiceAudit.UnitTests;

public class ApiErrorHandlingTests
{
    private static readonly Regex VietnameseLetters = new(
        "[ăâđêôơưáàảãạéèẻẽẹíìỉĩịóòỏõọúùủũụýỳỷỹỵ]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    [Theory]
    [InlineData(UploadRequestLimits.MaxRequestBytes + 1)]
    [InlineData(long.MaxValue)]
    public void Size_Guard_Should_Reject_A_Declared_Body_Above_The_Limit_With_413(long contentLength)
    {
        var context = ResourceContext(contentLength);

        var act = () => new UploadRequestSizeGuardAttribute().OnResourceExecuting(context);

        var exception = act.Should().Throw<DomainException>().Which;
        exception.StatusCode.Should().Be(StatusCodes.Status413PayloadTooLarge);
        exception.ErrorCode.Should().Be(UploadRequestLimits.PayloadTooLargeErrorCode);
        exception.Message.Should().Contain("60 MB");
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0L)]
    [InlineData(UploadRequestLimits.MaxRequestBytes)]
    public void Size_Guard_Should_Let_Bodies_Up_To_The_Limit_Through(long? contentLength)
    {
        var context = ResourceContext(contentLength);

        var act = () => new UploadRequestSizeGuardAttribute().OnResourceExecuting(context);

        act.Should().NotThrow();
    }

    [Fact]
    public async Task Middleware_Should_Map_Kestrel_Body_Too_Large_To_A_413_Problem()
    {
        var (status, contentType, problem) = await RunMiddlewareAsync(
            new BadHttpRequestException("Request body too large.", StatusCodes.Status413PayloadTooLarge));

        status.Should().Be(413);
        contentType.Should().Be("application/problem+json");
        problem.GetProperty("status").GetInt32().Should().Be(413);
        problem.GetProperty("title").GetString().Should().Be("Payload Too Large");
        problem.GetProperty("errorCode").GetString().Should().Be(UploadRequestLimits.PayloadTooLargeErrorCode);
        problem.GetProperty("detail").GetString().Should().Be(UploadRequestSizeGuardAttribute.PayloadTooLarge().Message);
    }

    [Fact]
    public async Task Middleware_Should_Give_The_Guard_Exception_A_413_Title()
    {
        var (status, _, problem) = await RunMiddlewareAsync(UploadRequestSizeGuardAttribute.PayloadTooLarge());

        status.Should().Be(413);
        problem.GetProperty("title").GetString().Should().Be("Payload Too Large");
        problem.GetProperty("errorCode").GetString().Should().Be(UploadRequestLimits.PayloadTooLargeErrorCode);
    }

    [Fact]
    public async Task Middleware_Should_Keep_Other_Bad_Http_Requests_As_Server_Errors_Without_Details_In_Production()
    {
        var (status, _, problem) = await RunMiddlewareAsync(
            new BadHttpRequestException("Unexpected end of request content.", StatusCodes.Status400BadRequest));

        status.Should().Be(500);
        problem.GetProperty("errorCode").GetString().Should().Be("INTERNAL_SERVER_ERROR");
        problem.GetProperty("detail").GetString().Should().NotContain("Unexpected end");
    }

    [Fact]
    public void Invalid_Model_State_Should_Become_An_Invalid_Request_Format_Problem()
    {
        var modelState = new ModelStateDictionary();
        modelState.AddModelError("$.settings.roundingTolerance", "The JSON value could not be converted to System.Decimal.");
        modelState.AddModelError("$", "'x' is an invalid start of a value.");
        modelState.AddModelError("id", "The value 'abc' is not valid.");
        var context = new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor(), modelState);

        var result = InvalidModelStateProblemFactory.Create(context).Should().BeOfType<ObjectResult>().Subject;

        result.StatusCode.Should().Be(400);
        result.ContentTypes.Should().ContainSingle().Which.Should().Be("application/problem+json");
        using var problem = JsonDocument.Parse(JsonSerializer.Serialize(result.Value));
        problem.RootElement.GetProperty("errorCode").GetString().Should().Be(InvalidModelStateProblemFactory.ErrorCode);
        problem.RootElement.GetProperty("status").GetInt32().Should().Be(400);
        var errors = problem.RootElement.GetProperty("errors");
        errors.EnumerateObject().Select(p => p.Name)
            .Should().BeEquivalentTo("settings.roundingTolerance", "request", "id");
        errors.EnumerateObject().SelectMany(p => p.Value.EnumerateArray().Select(v => v.GetString()))
            .Should().OnlyContain(message => message == InvalidModelStateProblemFactory.FieldMessage);
        JsonSerializer.Serialize(result.Value).Should().NotContain("System.Decimal").And.NotContain("invalid start");
    }

    [Theory]
    [InlineData("$.email", "email")]
    [InlineData("$", "request")]
    [InlineData("", "request")]
    [InlineData("files", "files")]
    public void Model_State_Keys_Should_Be_Normalized(string key, string expected)
    {
        InvalidModelStateProblemFactory.NormalizeFieldName(key).Should().Be(expected);
    }

    public static TheoryData<string, Func<ValidationResult>> InvalidRequests => new()
    {
        { "login", () => new LoginRequestValidator().Validate(new LoginRequest("not-an-email" + new string('a', 300), new string('p', 201))) },
        { "login-empty", () => new LoginRequestValidator().Validate(new LoginRequest("", "")) },
        { "manual-key", () => new ManualKeyRequestValidator().Validate(new ManualKeyRequest("12", "", "", "", new DateOnly(2026, 1, 1), -1m, new string('n', 300), new string('c', 120))) },
        { "manual-key-long", () => new ManualKeyRequestValidator().Validate(new ManualKeyRequest(new string('1', 15), new string('1', 11), new string('A', 21), new string('9', 21), new DateOnly(2026, 1, 1), 0m, null, null)) },
        { "soft-delete", () => new SoftDeleteInvoiceRequestValidator().Validate(new SoftDeleteInvoiceRequest(new string('r', 1001))) },
        { "soft-delete-empty", () => new SoftDeleteInvoiceRequestValidator().Validate(new SoftDeleteInvoiceRequest("  ")) },
        { "export-empty", () => new ExportZipRequestValidator().Validate(new ExportZipRequest(Array.Empty<Guid>())) },
        { "export-many", () => new ExportZipRequestValidator().Validate(new ExportZipRequest(Enumerable.Range(0, 501).Select(_ => Guid.NewGuid()).ToList())) },
        { "create-user", () => new CreateUserRequestValidator().Validate(new CreateUserRequest("bad", "short", "", (UserRole)99)) },
        { "create-user-long", () => new CreateUserRequestValidator().Validate(new CreateUserRequest(new string('a', 250) + "@x.vn", new string('p', 129), new string('n', 151), UserRole.OWNER)) },
        { "update-user", () => new UpdateUserRequestValidator().Validate(new UpdateUserRequest("", (UserRole)99, null, "short")) },
        { "update-user-long", () => new UpdateUserRequestValidator().Validate(new UpdateUserRequest(new string('n', 151), null, null, new string('p', 129))) },
        { "company", () => new UpdateCompanyRequestValidator().Validate(new UpdateCompanyRequest("", "12", "x", null, new CompanySettingsDto(-1m, 0m, new[] { 0, 400 }))) },
        { "company-limits", () => new UpdateCompanyRequestValidator().Validate(new UpdateCompanyRequest(new string('n', 256), new string('1', 15), new string('1', 15), null, new CompanySettingsDto(2000m, 2000m, Array.Empty<int>()))) },
        { "company-no-settings", () => new UpdateCompanyRequestValidator().Validate(new UpdateCompanyRequest("A", "0101234567", null, null, null!)) },
        { "delete-user", () => new DeleteUserRequestValidator().Validate(new DeleteUserRequest("")) },
        { "delete-user-long", () => new DeleteUserRequestValidator().Validate(new DeleteUserRequest(new string('r', 501))) },
    };

    [Theory]
    [MemberData(nameof(InvalidRequests))]
    public void Every_Validation_Message_Should_Be_Vietnamese(string scenario, Func<ValidationResult> validate)
    {
        var result = validate();

        result.IsValid.Should().BeFalse(scenario);
        result.Errors.Should().OnlyContain(
            e => VietnameseLetters.IsMatch(e.ErrorMessage) && !e.ErrorMessage.Contains('\''),
            $"{scenario} must not fall back to FluentValidation's English defaults");
    }

    [Fact]
    public void Length_Messages_Should_State_The_Configured_Limit()
    {
        var result = new DeleteUserRequestValidator().Validate(new DeleteUserRequest(new string('r', 501)));

        result.Errors.Should().ContainSingle().Which.ErrorMessage.Should().Be("Không được vượt quá 500 ký tự.");
        new CreateUserRequestValidator().Validate(new CreateUserRequest("a@b.vn", "short", "Tên", UserRole.OWNER))
            .Errors.Should().ContainSingle().Which.ErrorMessage.Should().Be("Mật khẩu phải có ít nhất 8 ký tự.");
    }

    private static ResourceExecutingContext ResourceContext(long? contentLength)
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.ContentLength = contentLength;
        var actionContext = new ActionContext(httpContext, new RouteData(), new ActionDescriptor());
        return new ResourceExecutingContext(actionContext, new List<IFilterMetadata>(), new List<IValueProviderFactory>());
    }

    private static async Task<(int Status, string? ContentType, JsonElement Problem)> RunMiddlewareAsync(Exception exception)
    {
        var middleware = new GlobalExceptionMiddleware(
            _ => throw exception,
            NullLogger<GlobalExceptionMiddleware>.Instance,
            new ProductionEnvironment());
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        context.Response.Body.Position = 0;
        using var document = await JsonDocument.ParseAsync(context.Response.Body);
        return (context.Response.StatusCode, context.Response.ContentType, document.RootElement.Clone());
    }

    private sealed class ProductionEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Production;
        public string ApplicationName { get; set; } = "EInvoiceAudit.Api";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
