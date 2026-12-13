using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace EInvoiceAudit.Infrastructure.Security;

public sealed class InsecureProductionConfigurationException : InvalidOperationException
{
    public InsecureProductionConfigurationException(string environmentName, IReadOnlyList<string> findings)
        : base(BuildMessage(environmentName, findings))
    {
        Findings = findings;
    }

    public IReadOnlyList<string> Findings { get; }

    private static string BuildMessage(string environmentName, IReadOnlyList<string> findings) =>
        $"Refusing to start in the '{environmentName}' environment because it still uses default or placeholder secrets:"
        + Environment.NewLine
        + string.Join(Environment.NewLine, findings.Select(f => " - " + f))
        + Environment.NewLine
        + "Set strong, unique values in the deployment environment (for example `openssl rand -base64 48`) and restart. "
        + "Default secrets are allowed only when ASPNETCORE_ENVIRONMENT is Development or Testing.";
}

public sealed class SecretsEnforcementOptions
{
    public bool EnforceProductionSecrets { get; set; }
    public string EnvironmentName { get; set; } = "Production";
}

public static partial class ProductionSecretsGuard
{
    public const int MinimumJwtSecretBytes = 32;

    private static readonly HashSet<string> KnownWeakValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "minioadmin",
        "admin",
        "password",
        "postgres",
        "secret",
        "changeme",
        "123456",
        "12345678"
    };

    public static bool IsProductionLike(string? environmentName) =>
        !string.Equals(environmentName, "Development", StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(environmentName, "Testing", StringComparison.OrdinalIgnoreCase);

    public static bool IsPlaceholder(string? value) =>
        string.IsNullOrWhiteSpace(value) ||
        KnownWeakValues.Contains(value.Trim()) ||
        ChangeMePattern().IsMatch(value);

    public static IReadOnlyList<string> FindInsecureSecrets(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var findings = new List<string>();

        var jwtSecret = configuration["JWT_SECRET"];
        if (string.IsNullOrWhiteSpace(jwtSecret))
        {
            findings.Add("JWT_SECRET is not set.");
        }
        else if (IsPlaceholder(jwtSecret))
        {
            findings.Add("JWT_SECRET still uses the published default/placeholder value, so anyone could sign valid access tokens.");
        }
        else if (Encoding.UTF8.GetByteCount(jwtSecret) < MinimumJwtSecretBytes)
        {
            findings.Add($"JWT_SECRET must be at least {MinimumJwtSecretBytes} bytes long.");
        }

        var seedAdminPassword = configuration["SEED_ADMIN_PASSWORD"];
        if (seedAdminPassword is not null && IsPlaceholder(seedAdminPassword))
        {
            findings.Add("SEED_ADMIN_PASSWORD still uses the published default/placeholder value (for example ChangeMe@123).");
        }

        if (IsPlaceholder(EffectivePostgresPassword(configuration)))
        {
            findings.Add("POSTGRES_PASSWORD (or the password in ConnectionStrings:DefaultConnection) is missing or still a default/placeholder value.");
        }

        if (IsPlaceholder(configuration["MINIO_SECRET_KEY"]))
        {
            findings.Add("MINIO_SECRET_KEY is missing or still a default/placeholder value.");
        }

        return findings;
    }

    public static IReadOnlyList<string> EnsureSafeForEnvironment(IConfiguration configuration, string environmentName)
    {
        var findings = FindInsecureSecrets(configuration);
        if (findings.Count > 0 && IsProductionLike(environmentName))
        {
            throw new InsecureProductionConfigurationException(environmentName, findings);
        }

        return findings;
    }

    private static string? EffectivePostgresPassword(IConfiguration configuration)
    {
        try
        {
            return new NpgsqlConnectionStringBuilder(DependencyInjection.BuildPostgresConnectionString(configuration)).Password;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"change[\W_]*me", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ChangeMePattern();
}
