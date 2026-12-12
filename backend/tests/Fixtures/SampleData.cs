namespace EInvoiceAudit.TestFixtures;

public static class SampleData
{
    public const string DirectoryName = "sample-data";

    public static string? TryFindFile(string fileName)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, DirectoryName, fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        return null;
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
