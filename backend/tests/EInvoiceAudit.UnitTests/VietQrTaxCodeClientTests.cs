using System.Net;
using System.Text;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.External;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EInvoiceAudit.UnitTests;

public class VietQrTaxCodeClientTests
{
    [Fact]
    public async Task LookupAsync_Should_Use_30Day_Cache_Without_Calling_Http()
    {
        var cache = new InMemoryPartnerTaxCache();
        await cache.UpsertAsync(new PartnerTaxCacheEntry(
            "0100109106",
            "TẬP ĐOÀN CÔNG NGHIỆP - VIỄN THÔNG QUÂN ĐỘI",
            "Hà Nội",
            "{}",
            DateTimeOffset.UtcNow.AddDays(-5)));

        var handler = new StubHttpMessageHandler(_ => throw new InvalidOperationException("HTTP should not be called on fresh cache hit."));
        var client = CreateClient(handler, cache);

        var check = await client.VerifySellerAsync("0100109106", "Tập đoàn Công nghiệp - Viễn thông Quân đội");

        check.Status.Should().Be(AuditCheckStatus.PASS);
        check.Details.Should().ContainKey("fromCache").WhoseValue.Should().Be("true");
        handler.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task VerifySellerAsync_Should_Send_Only_TaxCode_Cache_Response_And_Compare_Name()
    {
        var cache = new InMemoryPartnerTaxCache();
        var handler = new StubHttpMessageHandler(req =>
        {
            const string json = """
                {
                  "code": "00",
                  "desc": "Success",
                  "data": {
                    "id": "0100109106",
                    "name": "TẬP ĐOÀN CÔNG NGHIỆP - VIỄN THÔNG QUÂN ĐỘI",
                    "address": "Hà Nội"
                  }
                }
                """;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        });

        var client = CreateClient(handler, cache);
        var check = await client.VerifySellerAsync("0100109106", "TẬP ĐOÀN CÔNG NGHIỆP - VIỄN THÔNG QUÂN ĐỘI");

        check.Status.Should().Be(AuditCheckStatus.PASS);
        handler.Requests.Should().ContainSingle();
        handler.Requests[0].Method.Should().Be(HttpMethod.Get);
        handler.Requests[0].RequestUri!.ToString().Should().Be("https://api.vietqr.io/v2/business/0100109106");
        handler.Requests[0].Content.Should().BeNull();

        // Subsequent call with different seller name uses cache and flags WARNING
        var mismatch = await client.VerifySellerAsync("0100109106", "CÔNG TY MA KHÔNG TỒN TẠI");
        mismatch.Status.Should().Be(AuditCheckStatus.WARNING);
        mismatch.Details.Should().ContainKey("errorCode").WhoseValue.Should().Be("SELLER_NAME_MISMATCH");
        handler.Requests.Should().HaveCount(1);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task VerifySellerAsync_Should_Fallback_To_UnverifiedExternal_On_429_Or_5xx(HttpStatusCode statusCode)
    {
        var cache = new InMemoryPartnerTaxCache();
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(statusCode));
        var client = CreateClient(handler, cache);

        var check = await client.VerifySellerAsync("0312345678", "CÔNG TY ABC");

        check.Status.Should().Be(AuditCheckStatus.UNVERIFIED_EXTERNAL);
        check.Details.Should().ContainKey("errorCode").WhoseValue.Should().Be("VIETQR_UNAVAILABLE");
    }

    [Fact]
    public async Task VerifySellerAsync_Should_Fallback_To_UnverifiedExternal_On_Timeout()
    {
        var cache = new InMemoryPartnerTaxCache();
        var handler = new StubHttpMessageHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var client = CreateClient(handler, cache, timeoutSeconds: 1);

        var check = await client.VerifySellerAsync("0312345678", "CÔNG TY ABC");

        check.Status.Should().Be(AuditCheckStatus.UNVERIFIED_EXTERNAL);
        check.Details.Should().ContainKey("reason").WhoseValue.Should().Be("TIMEOUT");
    }

    private static VietQrTaxCodeClient CreateClient(
        StubHttpMessageHandler handler,
        IPartnerTaxCacheRepository cache,
        int timeoutSeconds = 5) =>
        new(
            new HttpClient(handler),
            cache,
            Options.Create(new VietQrOptions
            {
                BaseUrl = "https://api.vietqr.io/v2/business",
                TimeoutSeconds = timeoutSeconds,
                CacheTtlDays = 30
            }),
            NullLogger<VietQrTaxCodeClient>.Instance);

    private sealed class InMemoryPartnerTaxCache : IPartnerTaxCacheRepository
    {
        private readonly Dictionary<string, PartnerTaxCacheEntry> _store = new(StringComparer.Ordinal);

        public Task<PartnerTaxCacheEntry?> GetAsync(string taxCode, CancellationToken cancellationToken = default) =>
            Task.FromResult(_store.TryGetValue(taxCode, out var entry) ? entry : null);

        public Task UpsertAsync(PartnerTaxCacheEntry entry, CancellationToken cancellationToken = default)
        {
            _store[entry.TaxCode] = entry;
            return Task.CompletedTask;
        }
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;

        public List<HttpRequestMessage> Requests { get; } = new();

        public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> syncResponder)
            : this((req, _) => Task.FromResult(syncResponder(req)))
        {
        }

        public StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> asyncResponder)
        {
            _responder = asyncResponder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return _responder(request, cancellationToken);
        }
    }
}
