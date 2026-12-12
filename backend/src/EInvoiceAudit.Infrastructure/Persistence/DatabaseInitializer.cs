using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace EInvoiceAudit.Infrastructure.Persistence;

public sealed class DatabaseInitializer
{
    public const long InitializationLockKey = 0x45_49_4E_56_49_4E_49_54;

    private const string DuplicateDatabaseSqlState = "42P04";

    private readonly AppDbContext _dbContext;
    private readonly DbSeeder _seeder;
    private readonly ILogger<DatabaseInitializer> _logger;

    public DatabaseInitializer(AppDbContext dbContext, DbSeeder seeder, ILogger<DatabaseInitializer> logger)
    {
        _dbContext = dbContext;
        _seeder = seeder;
        _logger = logger;
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await EnsureDatabaseExistsAsync(cancellationToken);

        var database = _dbContext.Database;
        await database.OpenConnectionAsync(cancellationToken);
        try
        {
            await database.ExecuteSqlRawAsync("SELECT pg_advisory_lock({0})", new object[] { InitializationLockKey }, cancellationToken);
            try
            {
                await database.MigrateAsync(cancellationToken);
                await _seeder.SeedAsync(cancellationToken);
            }
            finally
            {
                await database.ExecuteSqlRawAsync("SELECT pg_advisory_unlock({0})", new object[] { InitializationLockKey }, CancellationToken.None);
            }
        }
        finally
        {
            await database.CloseConnectionAsync();
        }
    }

    private async Task EnsureDatabaseExistsAsync(CancellationToken cancellationToken)
    {
        var creator = _dbContext.GetService<IRelationalDatabaseCreator>();
        if (await creator.ExistsAsync(cancellationToken))
        {
            return;
        }

        try
        {
            await creator.CreateAsync(cancellationToken);
            _logger.LogInformation("Created database for first start.");
        }
        catch (PostgresException ex) when (ex.SqlState == DuplicateDatabaseSqlState)
        {
            _logger.LogInformation("Database was created concurrently by another instance.");
        }
    }
}
