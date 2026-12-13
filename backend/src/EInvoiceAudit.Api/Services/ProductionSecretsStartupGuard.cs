using EInvoiceAudit.Infrastructure.Security;

namespace EInvoiceAudit.Api.Services;

public sealed class ProductionSecretsStartupGuard : IHostedService
{
    private readonly IConfiguration _configuration;
    private readonly IHostEnvironment _environment;
    private readonly ILogger<ProductionSecretsStartupGuard> _logger;

    public ProductionSecretsStartupGuard(
        IConfiguration configuration,
        IHostEnvironment environment,
        ILogger<ProductionSecretsStartupGuard> logger)
    {
        _configuration = configuration;
        _environment = environment;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            var findings = ProductionSecretsGuard.EnsureSafeForEnvironment(_configuration, _environment.EnvironmentName);
            foreach (var finding in findings)
            {
                _logger.LogWarning(
                    "SECURITY: {Finding} Allowed only because the environment is {Environment}; this would stop a Production start.",
                    finding,
                    _environment.EnvironmentName);
            }
        }
        catch (InsecureProductionConfigurationException ex)
        {
            _logger.LogCritical("{Message}", ex.Message);
            throw;
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
