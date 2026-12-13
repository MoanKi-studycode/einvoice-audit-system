using EInvoiceAudit.Api.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EInvoiceAudit.UnitTests;

public class AuthCookieSecurityTests
{
    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("true", true)]
    [InlineData("TRUE", true)]
    [InlineData(" yes ", true)]
    [InlineData("0", true)]
    [InlineData("false", false)]
    [InlineData(" False ", false)]
    public void ParseSecure_Should_Default_To_Secure_And_Only_Turn_Off_For_An_Explicit_False(string? value, bool expected)
    {
        AuthCookieOptions.ParseSecure(value).Should().Be(expected);
    }

    [Fact]
    public void Default_Options_Should_Be_Secure()
    {
        new AuthCookieOptions().Secure.Should().BeTrue();
    }

    [Fact]
    public async Task Startup_Check_Should_Warn_When_The_Cookie_Is_Not_Secure()
    {
        var logger = new RecordingLogger<AuthCookieSecurityStartupCheck>();
        var check = new AuthCookieSecurityStartupCheck(Options.Create(new AuthCookieOptions { Secure = false }), logger);

        await check.StartAsync(CancellationToken.None);

        logger.Entries.Should().ContainSingle()
            .Which.Should().Match<(LogLevel Level, string Message)>(e =>
                e.Level == LogLevel.Warning &&
                e.Message.Contains("AUTH_COOKIE_SECURE=false") &&
                e.Message.Contains("plain HTTP"));
    }

    [Fact]
    public async Task Startup_Check_Should_Stay_Silent_When_The_Cookie_Is_Secure()
    {
        var logger = new RecordingLogger<AuthCookieSecurityStartupCheck>();
        var check = new AuthCookieSecurityStartupCheck(Options.Create(new AuthCookieOptions()), logger);

        await check.StartAsync(CancellationToken.None);

        logger.Entries.Should().BeEmpty();
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }
}
