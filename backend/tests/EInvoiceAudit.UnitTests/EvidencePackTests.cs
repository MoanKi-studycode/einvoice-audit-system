using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.Common.Text;
using EInvoiceAudit.Application.Features.Evidence;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Pdf;
using EInvoiceAudit.Infrastructure.Security;
using EInvoiceAudit.Infrastructure.XmlAudit;
using EInvoiceAudit.TestFixtures;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using UglyToad.PdfPig;

namespace EInvoiceAudit.UnitTests;

public class EvidencePackTests
{
    private const string LowerVowels = "aàảãáạăằẳẵắặâầẩẫấậeèẻẽéẹêềểễếệiìỉĩíịoòỏõóọôồổỗốộơờởỡớợuùủũúụưừửữứựyỳỷỹýỵđ";

    [Theory]
    [InlineData(NormalizationForm.FormC)]
    [InlineData(NormalizationForm.FormD)]
    public void Report_Should_Keep_Every_Vietnamese_Letter(NormalizationForm form)
    {
        var letters = LowerVowels + LowerVowels.ToUpperInvariant();

        var text = Render(letters.Normalize(form));

        text.Where(char.IsLetter).Should().Contain(letters);
        text.Should().NotContain(PdfEvidenceReportRenderer.UnsupportedCharacterNote[..20]);
    }

    [Fact]
    public void Report_Should_Embed_Its_Fonts()
    {
        using var document = PdfDocument.Open(new PdfEvidenceReportRenderer().Render(Report("Thử nghiệm")));

        document.GetPage(1).Letters.Select(l => l.FontName).Distinct()
            .Should().OnlyContain(name => name!.Contains("NotoSans"));
    }

    [Fact]
    public void Unsupported_Characters_Should_Be_Marked_And_Explained()
    {
        var text = Render("Hộ kinh doanh 日本 😀\u200B\t\u0007 Hoa");

        text.Should().Contain("Hộ kinh doanh ?? ? Hoa");
        text.Should().Contain("Ký tự ngoài bộ chữ");
    }

    [Fact]
    public void More_Characters_Than_One_Pdf_Font_Can_Hold_Should_Still_Render()
    {
        var characters = new string(Enumerable.Range(0x21, 0x22F).Select(c => (char)c).Where(char.IsLetterOrDigit).ToArray());

        var text = Render(characters);

        characters.Where(c => !text.Contains(c)).Count().Should().BeLessThan(characters.Length / 10);
        text.Should().Contain("ABCDEFGHIJ");
    }

    [Fact]
    public void Long_Content_Should_Flow_Over_Numbered_Pages()
    {
        var notes = Enumerable.Range(1, 200).Select(i => $"Dòng số {i} {new string('x', 300)}").ToList();
        var report = new EvidenceReport("Tiêu đề", "Phụ đề", "Chân trang", new[]
        {
            new EvidenceReportSection("Mục", Array.Empty<EvidenceReportField>(), null, notes)
        });

        using var document = PdfDocument.Open(new PdfEvidenceReportRenderer().Render(report));

        document.NumberOfPages.Should().BeGreaterThan(5);
        var all = string.Join(' ', document.GetPages().Select(PageText));
        all.Should().Contain("Dòng số 1 ").And.Contain("Dòng số 200 ").And.Contain($"Trang {document.NumberOfPages}/{document.NumberOfPages}");
        document.GetPages().SelectMany(p => p.Letters.Select(l => (p.Width, l)))
            .Should().OnlyContain(x => x.l.EndBaseLine.X <= x.Width - 40 && x.l.StartBaseLine.Y > 20);
    }

    [Fact]
    public void A_Section_Heading_Should_Stay_On_The_Page_Of_Its_Table_Header_And_First_Row()
    {
        var table = new EvidenceReportTable(
            new[] { "HEADERMARK", "Tên tệp", "SHA-256" },
            new[] { 0.2, 0.4, 0.4 },
            new IReadOnlyList<string>[]
            {
                new[] { "ROWMARK", "hoa-don-goc.xml", new string('a', 64) + " " + new string('b', 64) + " " + new string('c', 64) },
                new[] { "XML", "phu.xml", "d" }
            });

        for (var filler = 0; filler <= 60; filler++)
        {
            var report = new EvidenceReport("Tiêu đề", "Phụ đề", "Chân trang", new[]
            {
                new EvidenceReportSection("Mục 3", Array.Empty<EvidenceReportField>(), null,
                    Enumerable.Range(1, filler).Select(i => $"Dòng {i}").ToList()),
                new EvidenceReportSection("4. HEADINGMARK", Array.Empty<EvidenceReportField>(), table, Array.Empty<string>())
            });

            using var document = PdfDocument.Open(new PdfEvidenceReportRenderer().Render(report));

            var page = document.GetPages().Single(p => PageText(p).Contains("HEADINGMARK"));
            PageText(page).Should().Contain("HEADERMARK", $"filler {filler}").And.Contain("ROWMARK", $"filler {filler}");
        }
    }

    [Theory]
    [InlineData(null, "file")]
    [InlineData("", "file")]
    [InlineData("..", "file")]
    [InlineData("a/..", "file")]
    [InlineData(@"..\..\windows\x.xml", "x.xml")]
    [InlineData("../../etc/passwd", "passwd")]
    [InlineData("a:b?.xml", "a_b_.xml")]
    [InlineData("Hóa đơn 01.xml", "Hóa đơn 01.xml")]
    public void File_Names_Should_Never_Leave_The_Folder(string? input, string expected) =>
        SafeFileName.From(input).Should().Be(expected);

    [Fact]
    public void Every_Audit_Code_Shown_In_The_Web_App_Should_Have_A_Vietnamese_Reason_In_The_Report()
    {
        var source = RepositoryFiles.Read("frontend/src/utils/auditMessageTranslator.ts");
        var start = source.IndexOf("function translateSignatureCheck", StringComparison.Ordinal);
        var end = source.IndexOf("export function translateAuditCheckMessage", StringComparison.Ordinal);
        var notErrorCodes = new[] { "CERT_TAX_CODE_ABSENT_CN_MATCHED", "CHAIN_BUILD_ERROR", "MST_12_TO_10_MAPPED", "NO_CQT_TRUST_ANCHORS", "NOT_PRESENT", "NOT_REQUIRED_CASH_REGISTER", "NO_TRUST_ANCHORS", "MANUAL_REVIEW", "PENDING_XML", "SIGNER_BRANCH_TAX_CODE_MATCHED", "UNVERIFIED_EXTERNAL" };

        var codes = Regex.Matches(source[start..end], "'([A-Z0-9]+(?:_[A-Z0-9]+)+)'").Select(m => m.Groups[1].Value).Distinct().Except(notErrorCodes).ToList();

        codes.Should().HaveCountGreaterThan(40);
        codes.Where(code => !EvidenceText.ReasonsByCode.ContainsKey(code)).Should().BeEmpty();
    }

    [Fact]
    public void Unknown_Code_Should_Fall_Back_To_The_Stored_Message()
    {
        var check = new AuditCheck { CheckCode = AuditCheckCode.MATH, Status = AuditCheckStatus.WARNING, Message = "Stored message." };

        EvidenceText.Reason(check, new Dictionary<string, string> { ["errorCode"] = "NEW_CODE" }).Should().Be("Stored message. Mã: NEW_CODE.");
    }

    [Fact]
    public void Snapshots_Should_Follow_The_Issuer_Chain_And_Ignore_Other_Cas()
    {
        using var root = TestPki.CreateRoot("CN=Evidence Root, C=VN");
        using var intermediate = TestPki.IssueIntermediate(root, "CN=Evidence Issuing CA, C=VN");
        using var other = TestPki.CreateRoot("CN=Other Root, C=VN");
        var directory = Directory.CreateTempSubdirectory("evidence-crl-");
        try
        {
            var archive = new FileSystemCrlArchive(
                Options.Create(new SignatureVerifierOptions { PinnedCrlsPath = string.Empty, CrlArchivePath = directory.FullName }),
                NullLogger<FileSystemCrlArchive>.Instance);
            archive.Store(root.SubjectName, 5, Crl(root, 5));
            archive.Store(other.SubjectName, 6, Crl(other, 6));
            var provider = new CrlSnapshotProvider(archive, new Store(root, intermediate));
            var xml = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
                sellerTaxCode: "0107777777", sellerName: "Người bán giả lập", certTaxCode: "0107777777", certCommonName: "Người bán giả lập", issuer: intermediate).XmlBytes;

            var snapshot = provider.FindForSellerSignature(xml).Should().ContainSingle().Subject;

            snapshot.CrlNumber.Should().Be("5");
            snapshot.Issuer.Should().Contain("Evidence Root");
            provider.FindForSellerSignature(Encoding.UTF8.GetBytes("<HDon><DLHDon/></HDon>")).Should().BeEmpty();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Default_Timestamp_Provider_Should_Return_No_Token() =>
        (await new NoEvidenceTimestampProvider().RequestTokenAsync(new byte[32])).Should().BeNull();

    private static byte[] Crl(X509Certificate2 issuer, int number) =>
        new CertificateRevocationListBuilder().Build(
            issuer, number, TestPki.ValidTo, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1, TestPki.ValidFrom);

    private static EvidenceReport Report(string value) => new("Tiêu đề", "Phụ đề", "Chân trang", new[]
    {
        new EvidenceReportSection("Mục", new[] { new EvidenceReportField("Giá trị", value) }, null, Array.Empty<string>())
    });

    private static string Render(string value)
    {
        using var document = PdfDocument.Open(new PdfEvidenceReportRenderer().Render(Report(value)));
        return string.Join(' ', document.GetPages().Select(PageText));
    }

    private static string PageText(UglyToad.PdfPig.Content.Page page) => string.Join(' ', page.GetWords().Select(w => w.Text));

    private sealed class Store : ITrustedCaStore
    {
        private readonly X509Certificate2 _root;
        private readonly X509Certificate2 _intermediate;

        public Store(X509Certificate2 root, X509Certificate2 intermediate)
        {
            _root = root;
            _intermediate = intermediate;
        }

        public string SourcePath => "in-memory";

        public IReadOnlyList<X509Certificate2> GetRoots() => new[] { _root };

        public IReadOnlyList<X509Certificate2> GetIntermediates() => new[] { _intermediate };
    }
}
