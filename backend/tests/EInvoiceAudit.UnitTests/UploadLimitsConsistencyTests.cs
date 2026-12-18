using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using EInvoiceAudit.Api.Controllers;
using EInvoiceAudit.Api.Filters;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Infrastructure.Security;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;

namespace EInvoiceAudit.UnitTests;

public class UploadLimitsConsistencyTests
{
    private const long Megabyte = 1024L * 1024L;

    public static TheoryData<Type, string> UploadEndpoints => new()
    {
        { typeof(InvoicesController), nameof(InvoicesController.Upload) },
        { typeof(InvoicesController), nameof(InvoicesController.AttachXml) },
        { typeof(ReconciliationController), nameof(ReconciliationController.Run) },
    };

    [Fact]
    public void Request_Limit_Should_Be_60_MB()
    {
        UploadRequestLimits.MaxRequestMegabytes.Should().Be(60);
        UploadRequestLimits.MaxRequestBytes.Should().Be(60 * Megabyte);
    }

    [Fact]
    public void Nginx_Client_Max_Body_Size_Should_Match_The_Backend_Request_Limit()
    {
        var sizes = Regex.Matches(RepositoryFiles.Read("frontend/nginx.conf"), @"client_max_body_size\s+(\d+)m\s*;")
            .Select(m => int.Parse(m.Groups[1].Value))
            .ToList();

        sizes.Should().ContainSingle().Which.Should().Be(UploadRequestLimits.MaxRequestMegabytes);
    }

    [Theory]
    [MemberData(nameof(UploadEndpoints))]
    public void Upload_Endpoints_Should_Share_The_Request_Limit_And_The_Size_Guard(Type controller, string action)
    {
        var method = controller.GetMethod(action)!;

        method.GetCustomAttribute<RequestSizeLimitAttribute>().Should().NotBeNull();
        ReadRequestSizeLimit(method).Should().Be(UploadRequestLimits.MaxRequestBytes);
        method.GetCustomAttribute<UploadRequestSizeGuardAttribute>().Should().NotBeNull();
        method.GetCustomAttributes<ProducesResponseTypeAttribute>()
            .Should().Contain(a => a.StatusCode == 413);
    }

    [Fact]
    public void No_Controller_Should_Declare_A_Different_Request_Size_Limit()
    {
        var limits = typeof(InvoicesController).Assembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t))
            .SelectMany(t => t.GetMethods())
            .Where(m => m.GetCustomAttribute<RequestSizeLimitAttribute>() is not null)
            .Select(ReadRequestSizeLimit)
            .ToList();

        limits.Should().NotBeEmpty().And.OnlyContain(l => l == UploadRequestLimits.MaxRequestBytes);
    }

    [Fact]
    public void Nginx_413_Problem_Should_Match_The_Backend_Problem()
    {
        var nginx = RepositoryFiles.Read("frontend/nginx.conf");
        var body = Regex.Match(nginx, @"location @payload_too_large \{[^}]*return 413 '([^']+)';", RegexOptions.Singleline);
        body.Success.Should().BeTrue();
        nginx.Should().Contain("error_page 413 = @payload_too_large;");
        Regex.Match(nginx, @"location @payload_too_large \{[^}]*\}", RegexOptions.Singleline).Value
            .Should().Contain("default_type application/problem+json;");

        using var problem = JsonDocument.Parse(body.Groups[1].Value);
        problem.RootElement.GetProperty("status").GetInt32().Should().Be(413);
        problem.RootElement.GetProperty("errorCode").GetString().Should().Be(UploadRequestLimits.PayloadTooLargeErrorCode);
        problem.RootElement.GetProperty("detail").GetString()
            .Should().Be(UploadRequestSizeGuardAttribute.PayloadTooLarge().Message);
    }

    [Fact]
    public void Frontend_Request_Limit_Constant_Should_Match_The_Backend()
    {
        var source = RepositoryFiles.Read("frontend/src/utils/uploadLimits.ts");

        ReadNumber(source, @"export const MAX_UPLOAD_REQUEST_MB = (\d+);").Should().Be(UploadRequestLimits.MaxRequestMegabytes);
        source.Should().Contain("maxRequestMegabytes: MAX_UPLOAD_REQUEST_MB,");
    }

    [Fact]
    public void Frontend_Fallback_Limits_Should_Match_The_Backend_Defaults()
    {
        var source = RepositoryFiles.Read("frontend/src/utils/uploadLimits.ts");
        var defaults = new UploadLimitsOptions();

        ReadNumber(source, @"maxFileMegabytes: (\d+),").Should().Be(defaults.MaxFileBytes / Megabyte);
        ReadNumber(source, @"maxZipUncompressedMegabytes: (\d+),").Should().Be(defaults.MaxZipUncompressedBytes / Megabyte);
        ReadNumber(source, @"maxZipEntries: (\d+),").Should().Be(defaults.MaxZipEntries);
        ReadNumber(source, @"maxBatchFiles: (\d+),").Should().Be(defaults.MaxBatchFiles);
        ReadNumber(source, @"maxBatchUncompressedMegabytes: (\d+),").Should().Be(defaults.MaxBatchUncompressedBytes / Megabyte);
    }

    [Fact]
    public void Frontend_Should_Not_Apply_The_Per_File_Limit_To_Zip_Containers()
    {
        var source = RepositoryFiles.Read("frontend/src/utils/uploadLimits.ts");

        source.Should().Contain("isZipFile(fileName) ? limits.maxZipUncompressedMegabytes : limits.maxFileMegabytes");
        source.Should().Contain("file.size > maxMegabytesFor(file.name, limits) * BYTES_PER_MB");
    }

    [Fact]
    public void Upload_Page_Should_Render_The_Limits_Instead_Of_A_Hard_Coded_Hint()
    {
        var page = RepositoryFiles.Read("frontend/src/features/upload/UploadDropzonePage.tsx");

        page.Should().Contain("invoicesApi.uploadLimits()");
        page.Should().Contain("describeUploadLimits(limits)");
        page.Should().NotMatchRegex(@"\d+\s*MB/tệp");
        RepositoryFiles.Read("frontend/src/api/endpoints/invoices.ts").Should().Contain("'/invoices/upload-limits'");
    }

    private static long ReadRequestSizeLimit(MethodInfo method)
    {
        var attribute = method.GetCustomAttribute<RequestSizeLimitAttribute>()!;
        var field = typeof(RequestSizeLimitAttribute).GetField("_bytes", BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (long)field.GetValue(attribute)!;
    }

    private static long ReadNumber(string source, string pattern)
    {
        var match = Regex.Match(source, pattern);
        match.Success.Should().BeTrue(pattern);
        return long.Parse(match.Groups[1].Value);
    }
}

internal static class RepositoryFiles
{
    public static readonly string Root = Locate();

    public static string Read(string relativePath) =>
        File.ReadAllText(Path.Combine(Root, relativePath)).Replace("\r\n", "\n");

    private static string Locate()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "docker-compose.yml")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root with docker-compose.yml was not found.");
    }
}
