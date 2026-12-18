using System.Text.RegularExpressions;
using FluentAssertions;

namespace EInvoiceAudit.UnitTests;

public class ApiErrorTranslationCoverageTests
{
    private const string CodePattern = "(?=[A-Z0-9_]{4,})[A-Z][A-Z0-9]*(?:_[A-Z0-9]+)*";
    private const string SnakeCodePattern = "[A-Z][A-Z0-9]*(?:_[A-Z0-9]+)+";

    private static readonly string[] AuditCheckCodePrefixes = { "CA_", "CQT_", "SIGNING_TIME_", "SIGNATURE_MISSING_", "SIGNATURE_MULTIPLE_" };

    private static readonly Lazy<IReadOnlySet<string>> BackendCodes = new(CollectBackendErrorCodes);

    [Fact]
    public void Scanner_Should_Find_The_Error_Codes_Raised_In_Every_Layer()
    {
        BackendCodes.Value.Should().Contain(new[]
        {
            "PAYLOAD_TOO_LARGE",
            "INVALID_REQUEST_FORMAT",
            "VALIDATION_ERROR",
            "DUPLICATE_INVOICE_FILE",
            "ZIP_BOMB_DETECTED",
            "UPLOAD_BATCH_TOO_LARGE",
            "REFERENCED_RECORD_NOT_FOUND",
            "FORBIDDEN",
            "RATE_LIMITED",
            "INVALID_GDT_EXCEL_HEADERS",
        });
    }

    [Fact]
    public void Every_Request_Level_Error_Code_Should_Have_A_Vietnamese_Api_Translation()
    {
        var translated = ApiTranslationKeys();

        var missing = BackendCodes.Value
            .Where(code => !IsAuditCheckCode(code))
            .Where(code => !translated.Contains(code))
            .OrderBy(code => code)
            .ToList();

        missing.Should().BeEmpty("every errorCode the API can return must be translated in apiErrorTranslator.ts");
    }

    [Fact]
    public void Every_Audit_Check_Error_Code_Should_Have_A_Vietnamese_Audit_Translation()
    {
        var auditTranslator = RepositoryFiles.Read("frontend/src/utils/auditMessageTranslator.ts");

        var missing = BackendCodes.Value
            .Where(IsAuditCheckCode)
            .Where(code => !auditTranslator.Contains(code, StringComparison.Ordinal))
            .ToList();

        missing.Should().BeEmpty();
    }

    [Fact]
    public void Api_Translations_Should_Not_Reference_Unknown_Error_Codes()
    {
        var known = BackendCodes.Value;

        ApiTranslationKeys().Where(key => !known.Contains(key)).Should().BeEmpty();
    }

    [Fact]
    public void Api_Translations_Should_Be_Vietnamese()
    {
        var translator = RepositoryFiles.Read("frontend/src/utils/apiErrorTranslator.ts");
        var block = TranslationBlock(translator);

        var englishEntries = Regex.Matches(block, $@"^  ({CodePattern}):\s*\n?\s*'([^']*)'", RegexOptions.Multiline)
            .Where(m => !Regex.IsMatch(m.Groups[2].Value, "[ăâđêôơưáàảãạéèẻẽẹíìỉĩịóòỏõọúùủũụýỳỷỹỵ]", RegexOptions.IgnoreCase))
            .Select(m => m.Groups[1].Value)
            .ToList();

        englishEntries.Should().BeEmpty();
    }

    [Fact]
    public void Notifications_Should_Not_Show_The_English_Title_With_The_Error_Code()
    {
        var client = RepositoryFiles.Read("frontend/src/api/client.ts");

        client.Should().NotContain("problem.title");
        client.Should().NotContain("${problem.errorCode})");
        client.Should().Contain("Mã lỗi: ${failure.errorCode}");
    }

    private static bool IsAuditCheckCode(string code) =>
        AuditCheckCodePrefixes.Any(prefix => code.StartsWith(prefix, StringComparison.Ordinal));

    private static HashSet<string> ApiTranslationKeys()
    {
        var block = TranslationBlock(RepositoryFiles.Read("frontend/src/utils/apiErrorTranslator.ts"));
        return Regex.Matches(block, $@"^  ({CodePattern}):", RegexOptions.Multiline)
            .Select(m => m.Groups[1].Value)
            .ToHashSet(StringComparer.Ordinal);
    }

    private static string TranslationBlock(string translator)
    {
        var match = Regex.Match(
            translator,
            @"export const problemDetailTranslations[^{]*\{\n(.*?)\n\};",
            RegexOptions.Singleline);
        match.Success.Should().BeTrue();
        return match.Groups[1].Value;
    }

    private static IReadOnlySet<string> CollectBackendErrorCodes()
    {
        var sourceRoot = Path.Combine(RepositoryFiles.Root, "backend", "src");
        var files = Directory.EnumerateFiles(sourceRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                        && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                        && !path.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}"))
            .ToList();

        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            var source = File.ReadAllText(file);
            var everyLiteralIsACode =
                file.EndsWith("GlobalExceptionMiddleware.cs", StringComparison.Ordinal) ||
                file.Contains($"Domain{Path.DirectorySeparatorChar}Exceptions", StringComparison.Ordinal);

            var patterns = everyLiteralIsACode
                ? new[] { $"\"({SnakeCodePattern}|[A-Z]{{4,}})\"" }
                : new[]
                {
                    $@"const string \w*ErrorCode = ""({CodePattern})""",
                    $@"new\s+\w*Exception\s*\(\s*""({CodePattern})""",
                    $@"new\s+\w*Exception\s*\((?:\s*\$?""(?:[^""\\]|\\.)*""\s*,)+\s*""({CodePattern})""",
                    $@"new\s*\(\s*""({SnakeCodePattern})""",
                    $@"errorCode\s*[:=]\s*""({CodePattern})""",
                    $@"errorCode\s*=\s*\w+\s*\?\s*""({CodePattern})""\s*:\s*""({CodePattern})""",
                };

            foreach (var pattern in patterns)
            {
                foreach (Match match in Regex.Matches(source, pattern))
                {
                    foreach (var group in match.Groups.Values.Skip(1).Where(g => g.Success))
                    {
                        codes.Add(group.Value);
                    }
                }
            }
        }

        return codes;
    }
}
