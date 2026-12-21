using System.Xml;
using System.Xml.Linq;

namespace EInvoiceAudit.TestFixtures;

public static class SampleData
{
    public const string DirectoryName = "sample-data";
    public const string CashRegisterXml = "2C*.xml";
    public const string CashRegisterPdf = "2C*.pdf";
    public const string VatXml = "k0*.xml";

    public static string? TryFindFile(string pattern) => FindFiles(pattern).FirstOrDefault();

    public static IReadOnlyList<string> FindFiles(string pattern)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var directory = Path.Combine(dir.FullName, DirectoryName);
            var matches = Directory.Exists(directory)
                ? Directory.GetFiles(directory, pattern).Order(StringComparer.Ordinal).ToArray()
                : Array.Empty<string>();
            if (matches.Length > 0)
            {
                return matches;
            }

            dir = dir.Parent;
        }

        return Array.Empty<string>();
    }

    public static string? XmlValue(byte[] xml, params string[] path)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersFromEntities = 1024,
            MaxCharactersInDocument = 10_000_000
        };
        using var reader = XmlReader.Create(new MemoryStream(xml), settings);
        IEnumerable<XElement> nodes = new[] { new XElement("root", XDocument.Load(reader).Root) };
        foreach (var name in path)
        {
            nodes = nodes.Descendants().Where(e => e.Name.LocalName == name);
        }

        return nodes.FirstOrDefault()?.Value.Trim();
    }

    public static byte[]? TryReadBytes(string fileName) =>
        TryFindFile(fileName) is { } path ? File.ReadAllBytes(path) : null;

    public static byte[] Read(string fileName) =>
        TryFindFile(fileName) is { } path
            ? File.ReadAllBytes(path)
            : throw new FileNotFoundException(
                $"Sample data file '{fileName}' was not found. Mark the test with [SampleDataFact(\"{fileName}\")] so it is skipped when '{DirectoryName}/' is absent.",
                fileName);

    public static string? MissingFilesReason(IEnumerable<string> fileNames)
    {
        var missing = fileNames.Where(f => TryFindFile(f) is null).ToList();
        return missing.Count == 0
            ? null
            : $"Real invoice samples are not in the repository; place {string.Join(", ", missing)} under '{DirectoryName}/' to run this test.";
    }
}

[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class SampleDataFactAttribute : FactAttribute
{
    public SampleDataFactAttribute(params string[] requiredFiles)
    {
        RequiredFiles = requiredFiles;
        Skip = SampleData.MissingFilesReason(requiredFiles);
    }

    public IReadOnlyList<string> RequiredFiles { get; }
}
