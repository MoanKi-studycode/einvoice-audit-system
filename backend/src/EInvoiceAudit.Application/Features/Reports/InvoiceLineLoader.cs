using System.Collections.Concurrent;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Features.Invoices;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace EInvoiceAudit.Application.Features.Reports;

public sealed record InvoiceLineSet(InvoiceLineSource Source, IReadOnlyList<ExportInvoiceLine> Lines);

public sealed class InvoiceLineLoader
{
    public const int MaxParallelXmlReads = 4;

    private readonly IAppDbContext _dbContext;
    private readonly IFileStorage _fileStorage;
    private readonly IXmlInvoiceParser _xmlInvoiceParser;

    public InvoiceLineLoader(IAppDbContext dbContext, IFileStorage fileStorage, IXmlInvoiceParser xmlInvoiceParser)
    {
        _dbContext = dbContext;
        _fileStorage = fileStorage;
        _xmlInvoiceParser = xmlInvoiceParser;
    }

    public async Task<IReadOnlyDictionary<Guid, InvoiceLineSet>> LoadAsync(
        IReadOnlyCollection<Guid> invoiceIds,
        CancellationToken cancellationToken = default)
    {
        var items = await _dbContext.InvoiceItems
            .AsNoTracking()
            .Where(item => invoiceIds.Contains(item.InvoiceId))
            .OrderBy(item => item.LineNo)
            .ToListAsync(cancellationToken);
        var itemsByInvoice = items
            .GroupBy(item => item.InvoiceId)
            .ToDictionary(group => group.Key, group => group.ToList());

        var legacyIds = itemsByInvoice
            .Where(pair => pair.Value.Any(item => item.Nature is null))
            .Select(pair => pair.Key)
            .ToList();
        var xmlFiles = legacyIds.Count == 0
            ? new List<(Guid InvoiceId, string ObjectKey)>()
            : (await _dbContext.InvoiceFiles
                    .AsNoTracking()
                    .Where(file => legacyIds.Contains(file.InvoiceId) && file.FileType == InvoiceFileType.XML)
                    .OrderByDescending(file => file.UploadedAt)
                    .Select(file => new { file.InvoiceId, file.ObjectKey })
                    .ToListAsync(cancellationToken))
                .GroupBy(file => file.InvoiceId)
                .Select(group => (InvoiceId: group.Key, group.First().ObjectKey))
                .ToList();

        var parsed = new ConcurrentDictionary<Guid, IReadOnlyList<ExportInvoiceLine>>();
        await Parallel.ForEachAsync(
            xmlFiles,
            new ParallelOptions { MaxDegreeOfParallelism = MaxParallelXmlReads, CancellationToken = cancellationToken },
            async (file, token) =>
            {
                if (await TryReadOriginalAsync(file.ObjectKey, token) is { } lines)
                {
                    parsed[file.InvoiceId] = lines;
                }
            });

        var result = new Dictionary<Guid, InvoiceLineSet>();
        foreach (var invoiceId in invoiceIds)
        {
            if (!itemsByInvoice.TryGetValue(invoiceId, out var invoiceItems))
            {
                result[invoiceId] = new InvoiceLineSet(InvoiceLineSource.NONE, Array.Empty<ExportInvoiceLine>());
            }
            else if (invoiceItems.All(item => item.Nature is not null))
            {
                result[invoiceId] = new InvoiceLineSet(InvoiceLineSource.DATABASE, invoiceItems.Select(ToLine).ToList());
            }
            else if (parsed.TryGetValue(invoiceId, out var originalLines))
            {
                result[invoiceId] = new InvoiceLineSet(InvoiceLineSource.ORIGINAL_XML, originalLines);
            }
            else
            {
                result[invoiceId] = new InvoiceLineSet(InvoiceLineSource.UNREADABLE, invoiceItems.Select(ToLine).ToList());
            }
        }

        return result;
    }

    private async Task<IReadOnlyList<ExportInvoiceLine>?> TryReadOriginalAsync(string objectKey, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = await _fileStorage.DownloadAsync(objectKey, cancellationToken);
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, cancellationToken);
            var invoice = _xmlInvoiceParser.Parse(buffer.ToArray());
            return InvoiceAuditPersistenceHelper.BuildInvoiceItems(Guid.Empty, invoice).Select(ToLine).ToList();
        }
        catch (DomainException)
        {
            return null;
        }
    }

    private static ExportInvoiceLine ToLine(InvoiceItem item) => new(
        item.LineNo,
        item.Nature,
        item.ItemCode,
        item.ItemName,
        item.Unit,
        item.Quantity,
        item.UnitPrice,
        item.DiscountAmount,
        item.LineTotal,
        item.VatRate,
        item.VatAmount);
}
