using System.Globalization;
using System.Text;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Models;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Writer;

namespace EInvoiceAudit.Infrastructure.Pdf;

public sealed class PdfEvidenceReportRenderer : IEvidenceReportRenderer
{
    public const string UnsupportedCharacterNote = "Ký tự ngoài bộ chữ của biên bản được thay bằng dấu \"?\". Xem nội dung đầy đủ trong tệp XML gốc.";

    private static readonly Lazy<byte[]> RegularFont = new(() => LoadFont("NotoSans-Regular.ttf"));
    private static readonly Lazy<byte[]> BoldFont = new(() => LoadFont("NotoSans-Bold.ttf"));

    public byte[] Render(EvidenceReport report)
    {
        using var builder = new PdfDocumentBuilder();
        builder.DocumentInformation.Title = report.Title;
        var layout = new Layout(builder);
        layout.Centered(report.Title, 16, bold: true);
        layout.Centered(report.Subtitle, 10, bold: false);
        foreach (var section in report.Sections)
        {
            layout.Heading(section.Heading, FirstBlockHeight(layout, section));
            foreach (var field in section.Fields)
            {
                layout.Columns(new[] { field.Label, field.Value }, FieldWeights, boldFirst: false, rule: false);
            }

            if (section.Table is { Rows.Count: > 0 } table)
            {
                layout.Space(4);
                layout.Columns(table.Headers, table.ColumnWeights, boldFirst: true, rule: true);
                foreach (var row in table.Rows)
                {
                    layout.Columns(row, table.ColumnWeights, boldFirst: false, rule: true);
                }

                layout.Space(4);
            }

            foreach (var note in section.Notes)
            {
                layout.Columns(new[] { note }, NoteWeights, boldFirst: false, rule: false);
            }
        }

        if (layout.ReplacedCharacters)
        {
            layout.Columns(new[] { UnsupportedCharacterNote }, NoteWeights, boldFirst: false, rule: false);
        }

        layout.Footers(report.Footer);
        return builder.Build();
    }

    private static double FirstBlockHeight(Layout layout, EvidenceReportSection section)
    {
        if (section.Fields.Count > 0)
        {
            var field = section.Fields[0];
            return layout.Height(new[] { field.Label, field.Value }, FieldWeights, boldFirst: false, rule: false);
        }

        if (section.Table is { Rows.Count: > 0 } table)
        {
            return 4 +
                layout.Height(table.Headers, table.ColumnWeights, boldFirst: true, rule: true) +
                layout.Height(table.Rows[0], table.ColumnWeights, boldFirst: false, rule: true);
        }

        return section.Notes.Count > 0
            ? layout.Height(new[] { section.Notes[0] }, NoteWeights, boldFirst: false, rule: false)
            : 0;
    }

    private static readonly double[] FieldWeights = { 0.3, 0.7 };
    private static readonly double[] NoteWeights = { 1 };

    private static byte[] LoadFont(string name)
    {
        using var stream = typeof(PdfEvidenceReportRenderer).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Embedded font '{name}' was not found.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private sealed class Layout
    {
        private const double Margin = 48;
        private const double Bottom = 60;
        private const double BodySize = 9.5;
        private const double LineHeight = 14;
        private const double ColumnGap = 10;
        private const double HeadingHeight = 18;
        private const double RuleGap = 5;

        private readonly PdfDocumentBuilder _builder;
        private readonly List<PdfPageBuilder> _pages = new();
        private readonly Typeface _regular;
        private readonly Typeface _bold;
        private PdfPageBuilder _page;
        private double _y;

        public Layout(PdfDocumentBuilder builder)
        {
            _builder = builder;
            _page = AddPage();
            _regular = new Typeface(builder, RegularFont.Value, _page);
            _bold = new Typeface(builder, BoldFont.Value, _page);
        }

        public bool ReplacedCharacters => _regular.ReplacedCharacters || _bold.ReplacedCharacters;

        private double Width => _page.PageSize.Width - (2 * Margin);

        public void Centered(string text, double size, bool bold)
        {
            var font = bold ? _bold : _regular;
            foreach (var line in font.Wrap(text, size, Width))
            {
                EnsureSpace(size * 1.5);
                font.Draw(_page, line, size, Margin + ((Width - font.Measure(line, size)) / 2), _y);
                _y -= size * 1.5;
            }
        }

        public void Heading(string text, double keepWithNext)
        {
            Space(10);
            EnsureSpace(HeadingHeight + Math.Min(Math.Max(keepWithNext, LineHeight), _page.PageSize.Height / 3));
            _bold.Draw(_page, _bold.Clean(text), 11.5, Margin, _y);
            _y -= HeadingHeight;
        }

        public double Height(IReadOnlyList<string> cells, IReadOnlyList<double> weights, bool boldFirst, bool rule)
        {
            var font = boldFirst ? _bold : _regular;
            var lines = cells
                .Select((cell, i) => font.Wrap(cell, BodySize, (Width * weights[i]) - ColumnGap).Count)
                .Max();
            return (lines * LineHeight) + (rule ? RuleGap : 0);
        }

        public void Space(double height) => _y -= height;

        public void Columns(IReadOnlyList<string> cells, IReadOnlyList<double> weights, bool boldFirst, bool rule)
        {
            var font = boldFirst ? _bold : _regular;
            var columns = cells
                .Select((cell, i) => font.Wrap(cell, BodySize, (Width * weights[i]) - ColumnGap))
                .ToList();
            var lines = columns.Max(c => c.Count);
            if (lines * LineHeight < _page.PageSize.Height / 3)
            {
                EnsureSpace(lines * LineHeight);
            }

            for (var line = 0; line < lines; line++)
            {
                EnsureSpace(LineHeight);
                var x = Margin;
                for (var i = 0; i < columns.Count; i++)
                {
                    if (line < columns[i].Count)
                    {
                        font.Draw(_page, columns[i][line], BodySize, x, _y);
                    }

                    x += Width * weights[i];
                }

                _y -= LineHeight;
            }

            if (rule)
            {
                _page.SetStrokeColor(190, 190, 190);
                _page.DrawLine(new PdfPoint(Margin, _y + 9), new PdfPoint(Margin + Width, _y + 9), 0.5);
                _y -= RuleGap;
            }
        }

        public void Footers(string text)
        {
            for (var i = 0; i < _pages.Count; i++)
            {
                var number = string.Create(CultureInfo.InvariantCulture, $"Trang {i + 1}/{_pages.Count}");
                var y = 40d;
                var left = _regular.Wrap(text, 8, Width - 70);
                foreach (var line in left.Take(2))
                {
                    _regular.Draw(_pages[i], line, 8, Margin, y);
                    y -= 11;
                }

                _regular.Draw(_pages[i], number, 8, Margin + Width - _regular.Measure(number, 8), 40);
            }
        }

        private void EnsureSpace(double height)
        {
            if (_y - height < Bottom)
            {
                _page = AddPage();
            }
        }

        private PdfPageBuilder AddPage()
        {
            var page = _builder.AddPage(PageSize.A4);
            _pages.Add(page);
            _y = page.PageSize.Height - 60;
            return page;
        }
    }

    private sealed class Typeface
    {
        private const int MaxCharactersPerFont = 250;

        private readonly PdfDocumentBuilder _builder;
        private readonly byte[] _data;
        private readonly PdfPageBuilder _measurePage;
        private readonly List<PdfDocumentBuilder.AddedFont> _fonts = new();
        private readonly Dictionary<char, int> _fontIndexes = new();
        private readonly Dictionary<char, double?> _unitWidths = new();

        public Typeface(PdfDocumentBuilder builder, byte[] data, PdfPageBuilder measurePage)
        {
            _builder = builder;
            _data = data;
            _measurePage = measurePage;
            _fonts.Add(builder.AddTrueTypeFont(data));
        }

        public bool ReplacedCharacters { get; private set; }

        public string Clean(string text)
        {
            var cleaned = new StringBuilder(text.Length);
            foreach (var rune in text.Normalize(NormalizationForm.FormC).EnumerateRunes())
            {
                if (Rune.IsControl(rune) || Rune.IsWhiteSpace(rune))
                {
                    cleaned.Append(' ');
                }
                else if (Rune.GetUnicodeCategory(rune) == UnicodeCategory.Format)
                {
                    continue;
                }
                else if (rune.IsBmp && UnitWidth((char)rune.Value) is not null)
                {
                    cleaned.Append((char)rune.Value);
                }
                else
                {
                    cleaned.Append('?');
                    ReplacedCharacters = true;
                }
            }

            return cleaned.ToString();
        }

        public double Measure(string text, double size) => text.Sum(c => UnitWidth(c) ?? 0) * size;

        public List<string> Wrap(string text, double size, double width)
        {
            var lines = new List<string>();
            var line = string.Empty;
            foreach (var word in Clean(text).Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var candidate = line.Length == 0 ? word : $"{line} {word}";
                if (Measure(candidate, size) <= width)
                {
                    line = candidate;
                    continue;
                }

                if (line.Length > 0)
                {
                    lines.Add(line);
                }

                line = word;
                while (Measure(line, size) > width)
                {
                    var fit = 1;
                    while (fit < line.Length && Measure(line[..(fit + 1)], size) <= width)
                    {
                        fit++;
                    }

                    lines.Add(line[..fit]);
                    line = line[fit..];
                }
            }

            if (line.Length > 0 || lines.Count == 0)
            {
                lines.Add(line);
            }

            return lines;
        }

        public void Draw(PdfPageBuilder page, string text, double size, double x, double y)
        {
            var start = 0;
            while (start < text.Length)
            {
                var font = FontIndex(text[start]);
                var end = start + 1;
                while (end < text.Length && FontIndex(text[end]) == font)
                {
                    end++;
                }

                var run = text[start..end];
                page.AddText(run, size, new PdfPoint(x, y), _fonts[font]);
                x += Measure(run, size);
                start = end;
            }
        }

        private int FontIndex(char c)
        {
            if (_fontIndexes.TryGetValue(c, out var index))
            {
                return index;
            }

            index = _fontIndexes.Count / MaxCharactersPerFont;
            if (index == _fonts.Count)
            {
                _fonts.Add(_builder.AddTrueTypeFont(_data));
            }

            _fontIndexes[c] = index;
            return index;
        }

        private double? UnitWidth(char c)
        {
            if (_unitWidths.TryGetValue(c, out var width))
            {
                return width;
            }

            try
            {
                var letter = _measurePage.MeasureText(c.ToString(), 100, new PdfPoint(0, 0), _fonts[0])[0];
                width = letter.EndBaseLine.X / 100;
            }
            catch (InvalidOperationException)
            {
                width = null;
            }

            _unitWidths[c] = width;
            return width;
        }
    }
}
