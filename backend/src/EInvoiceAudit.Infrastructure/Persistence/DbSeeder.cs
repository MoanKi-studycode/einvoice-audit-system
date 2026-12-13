using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EInvoiceAudit.Infrastructure.Persistence;

public sealed class DbSeeder
{
    public const string DevelopmentSeedAdminPassword = "ChangeMe@123";

    private readonly AppDbContext _dbContext;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IConfiguration _configuration;
    private readonly ILogger<DbSeeder> _logger;
    private readonly SecretsEnforcementOptions _secretsEnforcement;

    public DbSeeder(
        AppDbContext dbContext,
        IPasswordHasher passwordHasher,
        IConfiguration configuration,
        ILogger<DbSeeder> logger,
        IOptions<SecretsEnforcementOptions> secretsEnforcement)
    {
        _secretsEnforcement = secretsEnforcement.Value;
        _dbContext = dbContext;
        _passwordHasher = passwordHasher;
        _configuration = configuration;
        _logger = logger;
    }

    private string ResolveSeedAdminPassword()
    {
        var configured = _configuration["SEED_ADMIN_PASSWORD"];
        if (!_secretsEnforcement.EnforceProductionSecrets)
        {
            return string.IsNullOrWhiteSpace(configured) ? DevelopmentSeedAdminPassword : configured;
        }

        if (ProductionSecretsGuard.IsPlaceholder(configured))
        {
            throw new InsecureProductionConfigurationException(
                _secretsEnforcement.EnvironmentName,
                new[]
                {
                    "SEED_ADMIN_PASSWORD must be set to a strong, non-default value before the initial ADMIN account can be created."
                });
        }

        return configured!;
    }

    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        var company = await _dbContext.Companies.FirstOrDefaultAsync(cancellationToken);
        if (company is null)
        {
            company = new Company
            {
                Id = Guid.NewGuid(),
                Name = _configuration["SEED_COMPANY_NAME"] ?? "Default Enterprise",
                TaxCode = _configuration["SEED_COMPANY_TAX_CODE"] ?? "0000000000",
                Address = _configuration["SEED_COMPANY_ADDRESS"] ?? "Vietnam",
                SettingsJson = Company.DefaultSettingsJson
            };

            _dbContext.Companies.Add(company);
            await _dbContext.SaveChangesAsync(cancellationToken);
            _logger.LogInformation("Seeded default company '{CompanyName}' ({CompanyId}).", company.Name, company.Id);
        }

        var adminEmail = (_configuration["SEED_ADMIN_EMAIL"] ?? "admin@local.test").Trim().ToLowerInvariant();
        var adminExists = await _dbContext.Users
            .AnyAsync(u => u.Email.ToLower() == adminEmail, cancellationToken);

        if (!adminExists)
        {
            var adminPassword = ResolveSeedAdminPassword();
            var admin = new User
            {
                Id = Guid.NewGuid(),
                CompanyId = company.Id,
                Email = adminEmail,
                PasswordHash = _passwordHasher.Hash(adminPassword),
                FullName = "System Administrator",
                Role = UserRole.ADMIN,
                IsActive = true,
            };

            _dbContext.Users.Add(admin);
            await _dbContext.SaveChangesAsync(cancellationToken);
            _logger.LogInformation("Seeded initial ADMIN user '{AdminEmail}'.", adminEmail);
        }
    }
}
