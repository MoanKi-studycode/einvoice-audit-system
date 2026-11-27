using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace EInvoiceAudit.Infrastructure.Persistence;

public sealed class DbSeeder
{
    private readonly AppDbContext _dbContext;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IConfiguration _configuration;
    private readonly ILogger<DbSeeder> _logger;

    public DbSeeder(
        AppDbContext dbContext,
        IPasswordHasher passwordHasher,
        IConfiguration configuration,
        ILogger<DbSeeder> logger)
    {
        _dbContext = dbContext;
        _passwordHasher = passwordHasher;
        _configuration = configuration;
        _logger = logger;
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
                SettingsJson = Company.DefaultSettingsJson,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            };

            _dbContext.Companies.Add(company);
            await _dbContext.SaveChangesAsync(cancellationToken);
            _logger.LogInformation("Seeded default company '{CompanyName}' ({CompanyId}).", company.Name, company.Id);
        }

        var adminEmail = (_configuration["SEED_ADMIN_EMAIL"] ?? "admin@local.test").Trim().ToLowerInvariant();
        var adminPassword = _configuration["SEED_ADMIN_PASSWORD"] ?? "ChangeMe@123";

        var adminExists = await _dbContext.Users
            .AnyAsync(u => u.Email.ToLower() == adminEmail, cancellationToken);

        if (!adminExists)
        {
            var admin = new User
            {
                Id = Guid.NewGuid(),
                CompanyId = company.Id,
                Email = adminEmail,
                PasswordHash = _passwordHasher.Hash(adminPassword),
                FullName = "System Administrator",
                Role = UserRole.ADMIN,
                IsActive = true,
                CreatedAt = DateTimeOffset.UtcNow
            };

            _dbContext.Users.Add(admin);
            await _dbContext.SaveChangesAsync(cancellationToken);
            _logger.LogInformation("Seeded initial ADMIN user '{AdminEmail}'.", adminEmail);
        }
    }
}
