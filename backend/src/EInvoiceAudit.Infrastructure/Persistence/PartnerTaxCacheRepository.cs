using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace EInvoiceAudit.Infrastructure.Persistence;

public sealed class PartnerTaxCacheRepository : IPartnerTaxCacheRepository
{
    private readonly AppDbContext _dbContext;

    public PartnerTaxCacheRepository(AppDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<PartnerTaxCacheEntry?> GetAsync(string taxCode, CancellationToken cancellationToken = default)
    {
        var cached = await _dbContext.PartnerTaxCaches
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TaxCode == taxCode, cancellationToken);

        return cached is null
            ? null
            : new PartnerTaxCacheEntry(
                cached.TaxCode,
                cached.LegalName,
                cached.Address,
                cached.RawResponseJson,
                cached.FetchedAt);
    }

    public async Task UpsertAsync(PartnerTaxCacheEntry entry, CancellationToken cancellationToken = default)
    {
        var existing = await _dbContext.PartnerTaxCaches
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(x => x.TaxCode == entry.TaxCode, cancellationToken);

        if (existing is null)
        {
            _dbContext.PartnerTaxCaches.Add(new PartnerTaxCache
            {
                TaxCode = entry.TaxCode,
                LegalName = entry.LegalName,
                Address = entry.Address,
                RawResponseJson = entry.RawResponseJson,
                FetchedAt = entry.FetchedAtUtc
            });
        }
        else
        {
            existing.Deleted = false;
            existing.LegalName = entry.LegalName;
            existing.Address = entry.Address;
            existing.RawResponseJson = entry.RawResponseJson;
            existing.FetchedAt = entry.FetchedAtUtc;
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
