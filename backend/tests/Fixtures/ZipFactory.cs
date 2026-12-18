using System.IO.Compression;

namespace EInvoiceAudit.TestFixtures;

public static class ZipFactory
{
    public static byte[] Create(params (string Name, byte[] Data)[] entries)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in entries)
            {
                using var entry = archive.CreateEntry(name).Open();
                entry.Write(data);
            }
        }

        return buffer.ToArray();
    }
}
