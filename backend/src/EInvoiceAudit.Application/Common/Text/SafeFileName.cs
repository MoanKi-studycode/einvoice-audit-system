namespace EInvoiceAudit.Application.Common.Text;

public static class SafeFileName
{
    private const string Fallback = "file";
    private const string ReservedCharacters = "<>:\"|?*";

    public static string From(string? fileName)
    {
        var name = Path.GetFileName((fileName ?? string.Empty).Replace('\\', '/'));
        var cleaned = new string(name
            .Select(c => char.IsControl(c) || ReservedCharacters.Contains(c) ? '_' : c)
            .ToArray());
        return cleaned.All(c => c == '.' || char.IsWhiteSpace(c)) ? Fallback : cleaned;
    }
}
