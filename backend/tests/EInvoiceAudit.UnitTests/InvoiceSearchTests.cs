using System.Text;
using EInvoiceAudit.Application.Common.Text;
using EInvoiceAudit.Application.Features.Invoices;
using EInvoiceAudit.Infrastructure.Persistence.Configurations;
using FluentAssertions;

namespace EInvoiceAudit.UnitTests;

public class InvoiceSearchTests
{
    private const string VietnameseVowels = "aăâeêioôơuưy";
    private static readonly string[] ToneMarks = { "̀", "́", "̉", "̃", "̣" };

    [Theory]
    [InlineData("Ngọc Lan", "ngoc lan")]
    [InlineData("NGỌC LAN", "ngoc lan")]
    [InlineData("  ngoc   lan  ", "ngoc lan")]
    [InlineData("Điện lực", "dien luc")]
    [InlineData("ĐIỆN LỰC", "dien luc")]
    [InlineData("đông á", "dong a")]
    [InlineData("Nguyễn Văn Đức", "nguyen van duc")]
    [InlineData("0100101114", "0100101114")]
    [InlineData("C26TAA", "c26taa")]
    public void NormalizeTerm_Should_Remove_Diacritics_Lowercase_And_Collapse_Whitespace(string search, string expected)
    {
        InvoiceSearch.NormalizeTerm(search).Should().Be(expected);
    }

    [Fact]
    public void NormalizeTerm_Should_Treat_Decomposed_Input_Like_Composed_Input()
    {
        var decomposed = "HỘ KINH DOANH LẠI THỊ NGỌC LAN".Normalize(NormalizationForm.FormD);

        InvoiceSearch.NormalizeTerm(decomposed).Should().Be("ho kinh doanh lai thi ngoc lan");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void NormalizeTerm_Should_Return_Empty_For_Blank_Search(string? search)
    {
        InvoiceSearch.NormalizeTerm(search).Should().BeEmpty();
    }

    [Theory]
    [InlineData("dien luc", "%dien luc%")]
    [InlineData("abc_123%", "%abc\\_123\\%%")]
    [InlineData("a\\b", "%a\\\\b%")]
    public void ToContainsPattern_Should_Escape_Like_Wildcards(string term, string expected)
    {
        InvoiceSearch.ToContainsPattern(term).Should().Be(expected);
    }

    [Fact]
    public void Sql_Translation_Table_Should_Pair_Each_Accented_Character_With_Its_Plain_Form()
    {
        var accented = InvoiceSearchTextSql.AccentedCharacters;
        var plain = InvoiceSearchTextSql.PlainCharacters;

        plain.Length.Should().Be(accented.Length);
        accented.Distinct().Should().HaveCount(accented.Length);
        for (var i = 0; i < accented.Length; i++)
        {
            VietnameseTextNormalizer.RemoveDiacritics(accented[i].ToString())
                .Should().Be(plain[i].ToString(), $"'{accented[i]}' must map to its plain letter");
        }
    }

    [Fact]
    public void Sql_Translation_Table_Should_Cover_Every_Vietnamese_Accented_Letter_In_Both_Cases()
    {
        var expected = new HashSet<char> { 'đ', 'Đ' };
        foreach (var vowel in VietnameseVowels)
        {
            var forms = ToneMarks
                .Select(mark => (vowel + mark).Normalize(NormalizationForm.FormC))
                .Append(vowel.ToString())
                .Where(form => form.Length == 1 && !"aeiouy".Contains(form[0]));
            foreach (var form in forms)
            {
                expected.Add(form[0]);
                expected.Add(char.ToUpperInvariant(form[0]));
            }
        }

        InvoiceSearchTextSql.AccentedCharacters.ToHashSet().Should().BeEquivalentTo(expected);
    }

    [Fact]
    public void Computed_Expression_Should_Cover_All_Searchable_Columns_And_Normalize_To_Nfc()
    {
        var expression = InvoiceSearchTextSql.ComputedExpression;

        expression.Should().StartWith("lower(translate(normalize(");
        expression.Should().Contain(", NFC)");
        foreach (var column in new[]
                 {
                     "seller_tax_code", "seller_name", "buyer_tax_code", "buyer_name",
                     "invoice_number", "serial_code", "mccqt", "lookup_code"
                 })
        {
            expression.Should().Contain(column);
        }
    }
}
