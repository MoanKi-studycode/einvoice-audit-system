using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using EInvoiceAudit.Infrastructure.XmlAudit;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace EInvoiceAudit.UnitTests;

public class RepositoryTrustStoreTests
{
    private static readonly Regex KebabCaseCertificateName = new("^[a-z0-9]+(?:-[a-z0-9]+)*\\.cer$");

    private static readonly IReadOnlyDictionary<string, string> VnCaFiles = new Dictionary<string, string>
    {
        ["vn-root-ca.cer"] = "BAC8BF609AB420A8EE1780D74F4DE5C7F7184959D2A7375B0A75E4C29F0908E7",
        ["vn-root-ca-rs.cer"] = "12AFEBA2545F6FC0F31EC130F31BF2D16184A2B5B7CEBCB43CFD1BA35DD4EA46",
        ["bkav-ca-rs.cer"] = "28EB55727B391958AB7060FEF404D283D7EC444534E5E0F818345710D284A145",
        ["bkav-ca-sha256.cer"] = "B30C57C89FADDEE48B3614AF59645BD6871CCA2DC6506243CAFAAFF44154A919",
        ["fpt-ca-rs.cer"] = "CB60732F9C58044304B53AC90941C188CFB733EC5A507E5A2F057EC7F511D972",
        ["fpt-ca-sha256-2025.cer"] = "D36F1110D4BBF11BC80A312830FF4078509F55D9099A4E913D4743BE5B903B06",
        ["misa-ca-rs.cer"] = "6F471D7820E7608AA7E83525617DC7C65932D9CC3D6E550383C8056764451B2C",
        ["misa-ca-rs-2026.cer"] = "626BC107F65EB15BB1E456A1DB71853E0BB36CA754A3273E84276F1987AEB010",
        ["misa-ca-sha256-2024.cer"] = "8D37501361C79A128D43976114289D3493D99F0FA344382598560AA99A89FB9C",
        ["vnpt-ca-sha2.cer"] = "7D6BA5245317F9ED5D8BC765A4634D26AC6340D36B9F584DF3B52D9C4A81A306",
        ["vnpt-smartca-rs.cer"] = "95CF8F36C986E0C0F7E03761B17D7804072CB644B235A8F1C62107F8804A4889",
        ["vnpt-smartca-rs-2026.cer"] = "6987DCEAD87FEB48E18CC332D0C8D0855179AA5976F4A5AEADBA479F9252B5FB",
        ["viettel-ca-rs.cer"] = "860BCBE22FDC6757FE03B4597F7C61CA7F36E13CEB74A78CBEFC9C5B267B8662",
        ["viettel-ca-rs-2026.cer"] = "2D729CB257CC1F61B79C8FEEF7DA5063766DDEA6E5AF16ED7480BBB15342A6FF",
        ["viettel-ca-sha2-2024.cer"] = "DCC79CACD7C7D639ED7E253E1EE780C90CCACD4CFC8CA57954D54C624A7F72E4",
    };

    private static readonly IReadOnlyDictionary<string, string> CqtCaFiles = new Dictionary<string, string>
    {
        ["vgca-root-ca.cer"] = "F7BC89054CEC7F12730D7B8CD3EB7955B163835087E5EB873EDFB584763B3F90",
        ["vgca-root-ca-g2.cer"] = "F04BA4B459A7C9A1B971AD9B1CB833E695A80C79AEA63B174B66A70EDFE2FDB8",
        ["vgca-bo-tai-chinh-ca.cer"] = "A262CFA489DBBE666F8B89FAB832547809874D5A06FA9F7A38FC227EBDF40514",
        ["vgca-chinh-phu-ca.cer"] = "75E969C07BA35C29C72BBC1BFB880F20F3891A619B00B77EB02CA6160736A1FE",
        ["vgca-dang-cong-san-ca.cer"] = "6E218B3EBC2F31B0D03205C64FD7E8920FB47187D37AFCDB4CB2BB4178BF4635",
        ["vgca-co-quan-nha-nuoc-ca-g2.cer"] = "D8CAB7A4AEF92E6BB2509D7C61CEE7B44F3731B2D21074963530277B366FAE4B",
        ["vgca-co-quan-dang-ca-g2.cer"] = "E4B402E3CB4CACC0A20D21FA49BCE76BEB4EB47BA7FFB7A8F71C554DBE561A81",
        ["vgca-dich-vu-phan-mem-ca-g2.cer"] = "40F3072893F35607E48F868DE76556905EC9784C3F1C9467DE767372556DF208",
    };

    public static TheoryData<string> StoreNames => new() { "vn-ca", "cqt-ca" };

    public static TheoryData<string, int, int> Stores => new()
    {
        { "vn-ca", 2, 13 },
        { "cqt-ca", 2, 6 },
    };

    [Theory]
    [MemberData(nameof(StoreNames))]
    public void Store_Should_Be_Flat_With_Only_Kebab_Case_Cer_Files_And_A_Readme(string store)
    {
        var directory = StorePath(store);

        Directory.EnumerateDirectories(directory).Should().BeEmpty();
        var names = Directory.EnumerateFiles(directory).Select(Path.GetFileName).ToList();
        names.Should().Contain("README.md");
        names.Where(n => n != "README.md").Should().OnlyContain(n => KebabCaseCertificateName.IsMatch(n!));
        names.Where(n => n != "README.md").Should().BeEquivalentTo(ExpectedFiles(store).Keys);
    }

    [Theory]
    [MemberData(nameof(StoreNames))]
    public void Every_File_Should_Hold_Exactly_The_Expected_Ca_Certificate(string store)
    {
        foreach (var (file, thumbprint) in ExpectedFiles(store))
        {
            var certificates = FileSystemTrustedCaStore.ReadCertificates(File.ReadAllBytes(Path.Combine(StorePath(store), file)));

            certificates.Should().ContainSingle(file);
            var certificate = certificates[0];
            certificate.GetCertHashString(HashAlgorithmName.SHA256).Should().Be(thumbprint, file);
            FileSystemTrustedCaStore.IsCertificateAuthority(certificate).Should().BeTrue(file);
        }
    }

    [Theory]
    [MemberData(nameof(Stores))]
    public void Loader_Should_Classify_Roots_And_Intermediates_Without_Losing_Any_Certificate(string store, int roots, int intermediates)
    {
        var trustStore = Load(store);

        trustStore.GetRoots().Should().HaveCount(roots);
        trustStore.GetIntermediates().Should().HaveCount(intermediates);
        trustStore.GetRoots().Concat(trustStore.GetIntermediates())
            .Select(c => c.GetCertHashString(HashAlgorithmName.SHA256))
            .Should().BeEquivalentTo(ExpectedFiles(store).Values);
        trustStore.GetRoots().Should().OnlyContain(c => FileSystemTrustedCaStore.IsSelfSigned(c));
        trustStore.GetIntermediates().Should().OnlyContain(c => !FileSystemTrustedCaStore.IsSelfSigned(c));
    }

    [Theory]
    [MemberData(nameof(StoreNames))]
    public void Every_Intermediate_Should_Chain_To_A_Root_Of_The_Same_Store(string store)
    {
        var trustStore = Load(store);

        foreach (var intermediate in trustStore.GetIntermediates())
        {
            using var chain = new X509Chain();
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.AddRange(trustStore.GetRoots().ToArray());
            chain.ChainPolicy.ExtraStore.AddRange(trustStore.GetIntermediates().ToArray());
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            chain.ChainPolicy.VerificationTime = intermediate.NotBefore.AddDays(1);

            chain.Build(intermediate).Should().BeTrue(
                $"{intermediate.Subject} must chain to a root in certs/{store}: {string.Join(", ", chain.ChainStatus.Select(s => s.Status))}");
        }
    }

    [Fact]
    public void Commercial_And_Government_Stores_Should_Not_Share_Any_Certificate()
    {
        VnCaFiles.Values.Intersect(CqtCaFiles.Values).Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(StoreNames))]
    public void Readme_Should_List_Every_Certificate_File(string store)
    {
        var readme = RepositoryFiles.Read($"certs/{store}/README.md");

        foreach (var (file, thumbprint) in ExpectedFiles(store))
        {
            readme.Should().Contain($"`{file}`");
            readme.Should().Contain($"`{thumbprint[..8]}`");
        }
        readme.Should().NotContain("certificate-ca/");
    }

    [Fact]
    public void Development_Settings_Should_Point_Both_Stores_At_The_Repository()
    {
        var settings = RepositoryFiles.Read("backend/src/EInvoiceAudit.Api/appsettings.Development.json");

        settings.Should().Contain("\"VN_CA_CERTS_PATH\": \"../../certs/vn-ca\"");
        settings.Should().Contain("\"CQT_CA_CERTS_PATH\": \"../../certs/cqt-ca\"");
    }

    private static IReadOnlyDictionary<string, string> ExpectedFiles(string store) =>
        store == "vn-ca" ? VnCaFiles : CqtCaFiles;

    private static string StorePath(string store) => Path.Combine(RepositoryFiles.Root, "certs", store);

    private static FileSystemTrustedCaStore Load(string store) =>
        new(StorePath(store), store, NullLogger<FileSystemTrustedCaStore>.Instance);
}
