using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Infrastructure.Persistence;
using EInvoiceAudit.Infrastructure.Security;

namespace EInvoiceAudit.Api.Services;

public sealed class StartupInitializationService : IHostedService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IFileStorage _fileStorage;
    private readonly IConfiguration _configuration;
    private readonly ILogger<StartupInitializationService> _logger;

    public StartupInitializationService(
        IServiceScopeFactory scopeFactory,
        IFileStorage fileStorage,
        IConfiguration configuration,
        ILogger<StartupInitializationService> logger)
    {
        _scopeFactory = scopeFactory;
        _fileStorage = fileStorage;
        _configuration = configuration;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (bool.TryParse(_configuration["SKIP_STARTUP_INIT"], out var skip) && skip)
        {
            return;
        }

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var initializer = scope.ServiceProvider.GetRequiredService<DatabaseInitializer>();
            await initializer.InitializeAsync(cancellationToken);
        }
        catch (InsecureProductionConfigurationException ex)
        {
            _logger.LogCritical("{Message}", ex.Message);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Database migration or seeding skipped/failed during startup initialization.");
        }

        try
        {
            await _fileStorage.EnsureBucketExistsAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "MinIO bucket initialization deferred (will retry automatically on first upload).");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
