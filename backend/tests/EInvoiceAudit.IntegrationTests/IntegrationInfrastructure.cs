using System.Net.Sockets;
using EInvoiceAudit.Infrastructure;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace EInvoiceAudit.IntegrationTests;

public static class IntegrationInfrastructure
{
    public const string RequiredVariable = "INTEGRATION_TESTS_REQUIRED";

    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(3);
    private static readonly Lazy<string?> Unavailability = new(Probe, LazyThreadSafetyMode.ExecutionAndPublication);

    public static string? UnavailableReason => Unavailability.Value;

    public static bool IsRequired =>
        bool.TryParse(Environment.GetEnvironmentVariable(RequiredVariable), out var required) && required;

    public static string? SkipReason =>
        IsRequired || UnavailableReason is null
            ? null
            : $"{UnavailableReason} Set {RequiredVariable}=true to fail instead of skipping.";

    public static void EnsureAvailable()
    {
        var reason = UnavailableReason;
        if (reason is not null)
        {
            throw new InvalidOperationException(reason);
        }
    }

    private static string? Probe()
    {
        var configuration = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true)
            .AddJsonFile("appsettings.Development.json", optional: true)
            .AddEnvironmentVariables()
            .Build();

        var postgres = new NpgsqlConnectionStringBuilder(DependencyInjection.BuildPostgresConnectionString(configuration));
        var postgresHost = postgres.Host ?? "localhost";
        var postgresPort = postgres.Port;

        var useSsl = bool.TryParse(configuration["MINIO_USE_SSL"], out var ssl) && ssl;
        var (minioHost, minioPort) = ParseEndpoint(configuration["MINIO_ENDPOINT"] ?? "localhost:9000", useSsl ? 443 : 80);

        var missing = new List<string>();
        if (!CanConnect(postgresHost, postgresPort))
        {
            missing.Add($"PostgreSQL at {postgresHost}:{postgresPort}");
        }

        if (!CanConnect(minioHost, minioPort))
        {
            missing.Add($"MinIO at {minioHost}:{minioPort}");
        }

        return missing.Count == 0
            ? null
            : $"Integration infrastructure is not reachable: {string.Join(" and ", missing)}. " +
              "Start it with `docker compose up -d postgres minio` and export POSTGRES_HOST/POSTGRES_PORT/MINIO_ENDPOINT.";
    }

    private static (string Host, int Port) ParseEndpoint(string endpoint, int defaultPort)
    {
        var trimmed = endpoint.Trim();
        var separator = trimmed.LastIndexOf(':');
        if (separator > 0 && int.TryParse(trimmed[(separator + 1)..], out var port))
        {
            return (trimmed[..separator], port);
        }

        return (trimmed, defaultPort);
    }

    private static bool CanConnect(string host, int port)
    {
        try
        {
            using var client = new TcpClient();
            using var timeout = new CancellationTokenSource(ProbeTimeout);
            client.ConnectAsync(host, port, timeout.Token).AsTask().GetAwaiter().GetResult();
            return client.Connected;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or ArgumentException)
        {
            return false;
        }
    }
}

public sealed class IntegrationFactAttribute : FactAttribute
{
    public IntegrationFactAttribute()
    {
        Skip = IntegrationInfrastructure.SkipReason;
    }
}

public sealed class IntegrationTheoryAttribute : TheoryAttribute
{
    public IntegrationTheoryAttribute()
    {
        Skip = IntegrationInfrastructure.SkipReason;
    }
}
