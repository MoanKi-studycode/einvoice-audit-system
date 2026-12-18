using System.Globalization;
using System.Text;

namespace EInvoiceAudit.TestFixtures;

public static class InvoicePdfFactory
{
    private const byte FirstGlyphCode = 33;
    private const byte LastGlyphCode = 255;
    private const byte SpaceCode = 32;

    public static byte[] CreateTextPdf(IReadOnlyList<string> lines)
    {
        var glyphCodes = new Dictionary<int, byte>();
        var nextCode = FirstGlyphCode;

        string EncodeLine(string line)
        {
            var encoded = new StringBuilder();
            foreach (var rune in line.EnumerateRunes())
            {
                if (rune.Value == ' ')
                {
                    encoded.Append(OctalEscape(SpaceCode));
                    continue;
                }

                if (!glyphCodes.TryGetValue(rune.Value, out var code))
                {
                    if (nextCode == LastGlyphCode)
                    {
                        throw new InvalidOperationException("Text PDF fixture supports at most 222 distinct characters.");
                    }

                    code = nextCode++;
                    glyphCodes[rune.Value] = code;
                }

                encoded.Append(OctalEscape(code));
            }

            return encoded.ToString();
        }

        var content = new StringBuilder("BT /F1 11 Tf 14 TL 50 780 Td\n");
        foreach (var line in lines)
        {
            content.Append('(').Append(EncodeLine(line)).Append(") Tj T*\n");
        }

        content.Append("ET");

        var lastUsedCode = nextCode - 1;
        var widths = string.Join(' ', Enumerable.Range(SpaceCode, lastUsedCode - SpaceCode + 1).Select(c => c == SpaceCode ? "278" : "600"));

        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
            $"<< /Type /Font /Subtype /TrueType /BaseFont /EInvoiceFixtureSans /FirstChar {SpaceCode} /LastChar {lastUsedCode} /Widths [{widths}] /FontDescriptor 7 0 R /ToUnicode 6 0 R >>",
            StreamObject(content.ToString()),
            StreamObject(BuildToUnicodeCMap(glyphCodes)),
            "<< /Type /FontDescriptor /FontName /EInvoiceFixtureSans /Flags 32 /FontBBox [0 -200 1000 900] /ItalicAngle 0 /Ascent 900 /Descent -200 /CapHeight 700 /StemV 80 >>"
        };

        return AssemblePdf(objects);
    }

    public static byte[] CreateCashRegisterInvoicePdf(SyntheticCashRegisterInvoice invoice) =>
        CreateTextPdf(new[]
        {
            invoice.SellerName,
            $"Mã số thuế: {invoice.SellerTaxCode}",
            $"Tên đơn vị: {invoice.BuyerName}",
            "Họ và tên người mua hàng:",
            $"Mã số thuế: {invoice.BuyerTaxCode}",
            $"Ngày {invoice.IssueDate.Day} tháng {invoice.IssueDate.Month} năm {invoice.IssueDate.Year}",
            $"Mã CQT: {invoice.Mccqt}",
            $"Ký hiệu: {invoice.TemplateCode}{invoice.SerialCode}",
            $"Số: {invoice.InvoiceNumber}",
            "STT Tên hàng hóa, dịch vụ Đơn vị tính Số lượng Đơn giá Thành tiền",
            $"1 Hoa tươi Bó 1,00 {FormatVietnameseAmount(invoice.TotalAmount)} {FormatVietnameseAmount(invoice.TotalAmount)}",
            $"Cộng tiền bán hàng hóa, dịch vụ: {FormatVietnameseAmount(invoice.TotalAmount)}",
            $"Mã tra cứu: {invoice.LookupCode}"
        });

    public static byte[] CreateBlankScannedPdf() =>
        AssemblePdf(new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R >>",
            "<< /Length 0 >>\nstream\n\nendstream"
        });

    private static string BuildToUnicodeCMap(IReadOnlyDictionary<int, byte> glyphCodes)
    {
        var mappings = glyphCodes.Select(kv => (Code: kv.Value, Unicode: kv.Key)).Append((Code: SpaceCode, Unicode: (int)' ')).ToList();
        var cmap = new StringBuilder();
        cmap.Append("/CIDInit /ProcSet findresource begin 12 dict begin begincmap ");
        cmap.Append("/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def ");
        cmap.Append("/CMapName /EInvoiceFixture-UCS def /CMapType 2 def ");
        cmap.Append("1 begincodespacerange <00> <FF> endcodespacerange\n");
        cmap.Append(mappings.Count.ToString(CultureInfo.InvariantCulture)).Append(" beginbfchar\n");
        foreach (var (code, unicode) in mappings)
        {
            cmap.Append('<').Append(code.ToString("X2", CultureInfo.InvariantCulture)).Append("> <")
                .Append(Utf16Hex(unicode)).Append(">\n");
        }

        cmap.Append("endbfchar endcmap CMapName currentdict /CMap defineresource pop end end");
        return cmap.ToString();
    }

    private static string FormatVietnameseAmount(decimal amount) =>
        amount.ToString("#,##0", CultureInfo.InvariantCulture).Replace(',', '.');

    private static string Utf16Hex(int codePoint) =>
        string.Concat(char.ConvertFromUtf32(codePoint).Select(c => ((int)c).ToString("X4", CultureInfo.InvariantCulture)));

    private static string OctalEscape(byte code) =>
        "\\" + Convert.ToString(code, 8).PadLeft(3, '0');

    private static string StreamObject(string body) =>
        $"<< /Length {Encoding.ASCII.GetByteCount(body)} >>\nstream\n{body}\nendstream";

    private static byte[] AssemblePdf(IReadOnlyList<string> objects)
    {
        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>(objects.Count);
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(pdf.ToString()));
            pdf.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }

        var xrefOffset = Encoding.ASCII.GetByteCount(pdf.ToString());
        pdf.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Count + 1}\n");
        pdf.Append("0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            pdf.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        }

        pdf.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xrefOffset}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }
}
