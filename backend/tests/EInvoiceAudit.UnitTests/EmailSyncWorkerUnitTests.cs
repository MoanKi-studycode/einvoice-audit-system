using System.Text;
using EInvoiceAudit.Application.Features.EmailSync;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Email;
using FluentAssertions;
using MimeKit;
using Xunit;

namespace EInvoiceAudit.UnitTests;

public class EmailSyncWorkerUnitTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 3, 0, 0, TimeSpan.Zero);

    private readonly MimeKitAttachmentExtractor _extractor = new(new EmailSyncOptions { MaxMimeDepth = 4, MaxAttachmentsPerMessage = 3 });

    [Fact]
    public void Extractor_Should_Return_Xml_Pdf_And_Zip_Attachments_And_Count_Unsupported_Ones()
    {
        var raw = Raw(Message(
            ("hoa-don.xml", "application/xml", Bytes("<HDon/>")),
            ("hoa-don.pdf", "application/pdf", Bytes("%PDF-1.4")),
            ("goi.ZIP", "application/zip", Bytes("PK")),
            ("ghi-chu.docx", "application/octet-stream", Bytes("x"))));

        var result = _extractor.Extract(raw);

        result.RejectionCode.Should().BeNull();
        result.Files.Select(f => f.FileName).Should().Equal("hoa-don.xml", "hoa-don.pdf", "goi.ZIP");
        result.Files[0].Content.Should().Equal(Bytes("<HDon/>"));
        result.IgnoredCount.Should().Be(1);
    }

    [Fact]
    public void Extractor_Should_Strip_Paths_And_Control_Characters_From_Attachment_Names()
    {
        var raw = Raw(Message(
            ("../../etc/thoat.xml", "application/xml", Bytes("<HDon/>")),
            ("C:\\Windows\\hoa\u0001don.pdf", "application/pdf", Bytes("%PDF-"))));

        var result = _extractor.Extract(raw);

        result.Files.Select(f => f.FileName).Should().Equal("thoat.xml", "hoadon.pdf");
    }

    [Fact]
    public void Extractor_Should_Name_Unnamed_Parts_From_Their_Content_Type_And_Make_Duplicate_Names_Unique()
    {
        var message = new MimeMessage();
        var mixed = new Multipart("mixed")
        {
            new TextPart("plain") { Text = "Nội dung" },
            new MimePart("application", "pdf") { Content = new MimeContent(new MemoryStream(Bytes("%PDF-"))) },
            Attachment("hoa-don.xml", "application/xml", Bytes("<a/>")),
            Attachment("HOA-DON.xml", "application/xml", Bytes("<b/>"))
        };
        message.Body = mixed;

        var result = _extractor.Extract(Raw(message));

        result.Files.Select(f => f.FileName).Should().Equal("dinh-kem-1.pdf", "hoa-don.xml", "HOA-DON (2).xml");
    }

    [Fact]
    public void Extractor_Should_Read_Attachments_Inside_Forwarded_Messages()
    {
        var inner = Message(("chuyen-tiep.xml", "application/xml", Bytes("<HDon/>")));
        var outer = new MimeMessage { Body = new Multipart("mixed") { new TextPart("plain") { Text = "Chuyển tiếp" }, new MessagePart { Message = inner } } };

        var result = _extractor.Extract(Raw(outer));

        result.Files.Should().ContainSingle(f => f.FileName == "chuyen-tiep.xml");
    }

    [Fact]
    public void Extractor_Should_Reject_Messages_Nested_Too_Deeply()
    {
        MimeEntity body = Attachment("sau.xml", "application/xml", Bytes("<HDon/>"));
        for (var i = 0; i < 6; i++)
        {
            body = new Multipart("mixed") { body };
        }

        var result = _extractor.Extract(Raw(new MimeMessage { Body = body }));

        result.RejectionCode.Should().Be(EmailSyncErrorCodes.MessageTooComplexErrorCode);
        result.Files.Should().BeEmpty();
    }

    [Fact]
    public void Extractor_Should_Reject_Messages_With_Too_Many_Invoice_Attachments()
    {
        var raw = Raw(Message(Enumerable.Range(1, 4).Select(i => ($"{i}.xml", "application/xml", Bytes("<HDon/>"))).ToArray()));

        var result = _extractor.Extract(raw);

        result.RejectionCode.Should().Be(EmailSyncErrorCodes.TooManyAttachmentsErrorCode);
        result.Files.Should().BeEmpty();
    }

    [Fact]
    public void Extractor_Should_Return_No_Files_For_A_Plain_Message()
    {
        var result = _extractor.Extract(Raw(new MimeMessage { Body = new TextPart("plain") { Text = "Xin chào" } }));

        result.Files.Should().BeEmpty();
        result.RejectionCode.Should().BeNull();
        result.IgnoredCount.Should().Be(0);
    }

    [Fact]
    public void Schedule_Should_Run_A_New_Enabled_Config_Immediately_And_Then_Every_Interval()
    {
        var config = Config();

        EmailSyncSchedule.IsDue(config, Array.Empty<EmailSyncLog>(), Now).Should().BeTrue();
        var last = Log(EmailSyncRunStatus.SUCCEEDED, Now.AddMinutes(-29));
        EmailSyncSchedule.IsDue(config, new[] { last }, Now).Should().BeFalse();
        EmailSyncSchedule.IsDue(config, new[] { last }, Now.AddMinutes(1)).Should().BeTrue();
    }

    [Fact]
    public void Schedule_Should_Back_Off_Exponentially_After_Consecutive_Failures()
    {
        var config = Config();
        var logs = new[]
        {
            Log(EmailSyncRunStatus.FAILED, Now.AddMinutes(-100), EmailSyncErrorCodes.ImapConnectFailedErrorCode),
            Log(EmailSyncRunStatus.FAILED, Now.AddMinutes(-200), EmailSyncErrorCodes.ImapConnectFailedErrorCode),
            Log(EmailSyncRunStatus.SUCCEEDED, Now.AddMinutes(-300))
        };

        EmailSyncSchedule.NextRunAt(config, logs).Should().Be(Now.AddMinutes(-100 + 120));
        var many = Enumerable.Range(1, 8).Select(i => Log(EmailSyncRunStatus.INTERRUPTED, Now.AddMinutes(-i))).ToList();
        EmailSyncSchedule.NextRunAt(config, many).Should().Be(Now.AddMinutes(-1 + (30 * 16)));
    }

    [Fact]
    public void Schedule_Should_Pause_After_Auth_Failure_Until_The_Config_Is_Updated()
    {
        var config = Config();
        config.UpdatedDate = Now.AddHours(-2);
        var logs = new[] { Log(EmailSyncRunStatus.FAILED, Now.AddHours(-1), EmailSyncErrorCodes.ImapAuthFailedErrorCode) };

        EmailSyncSchedule.IsPausedAfterAuthFailure(config, logs).Should().BeTrue();
        EmailSyncSchedule.IsDue(config, logs, Now.AddDays(3)).Should().BeFalse();

        config.UpdatedDate = Now.AddMinutes(-5);
        EmailSyncSchedule.IsPausedAfterAuthFailure(config, logs).Should().BeFalse();
        EmailSyncSchedule.IsDue(config, logs, Now.AddDays(3)).Should().BeTrue();
    }

    [Fact]
    public void Schedule_Should_Skip_Disabled_Configs_Configs_Without_Password_And_Open_Runs()
    {
        var disabled = Config();
        disabled.IsEnabled = false;
        var noPassword = Config();
        noPassword.PasswordCiphertext = null;

        EmailSyncSchedule.IsDue(disabled, Array.Empty<EmailSyncLog>(), Now).Should().BeFalse();
        EmailSyncSchedule.IsDue(noPassword, Array.Empty<EmailSyncLog>(), Now).Should().BeFalse();
        EmailSyncSchedule.IsDue(Config(), new[] { Log(EmailSyncRunStatus.RUNNING, Now.AddDays(-1)) }, Now).Should().BeFalse();
        EmailSyncSchedule.IsDue(Config(), new[] { Log(EmailSyncRunStatus.QUEUED, Now.AddDays(-1)) }, Now).Should().BeFalse();
    }

    [Theory]
    [InlineData(null, 10, null)]
    [InlineData("   ", 10, null)]
    [InlineData("Hóa\r\nđơn\t01", 20, "Hóa  đơn 01")]
    [InlineData("abcdef", 3, "abc")]
    public void EmailText_Should_Remove_Control_Characters_And_Truncate(string? input, int maxLength, string? expected)
    {
        EmailText.Clean(input, maxLength).Should().Be(expected);
    }

    [Fact]
    public void System_Account_Email_Should_Use_A_Reserved_Domain()
    {
        var companyId = Guid.NewGuid();

        EmailSyncSystemAccount.EmailFor(companyId).Should().Be($"email-sync.{companyId:N}@system.invalid");
        EmailSyncSystemAccount.LockedPasswordHash.Should().NotStartWith("PBKDF2$");
    }

    private static EmailSyncConfig Config() => new()
    {
        Id = Guid.NewGuid(),
        CompanyId = Guid.NewGuid(),
        Host = "imap.vi-du.test",
        Username = "hoadon@vi-du.test",
        PasswordCiphertext = "v1.abc",
        PasswordKeyId = "k1-0000",
        IntervalMinutes = 30,
        IsEnabled = true,
        CreatedDate = Now.AddDays(-1)
    };

    private static EmailSyncLog Log(EmailSyncRunStatus status, DateTimeOffset startedAt, string? errorCode = null) => new()
    {
        Status = status,
        StartedAt = startedAt,
        ErrorCode = errorCode
    };

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    private static MimePart Attachment(string name, string contentType, byte[] data) =>
        new(ContentType.Parse(contentType))
        {
            Content = new MimeContent(new MemoryStream(data)),
            ContentDisposition = new ContentDisposition(ContentDisposition.Attachment),
            ContentTransferEncoding = ContentEncoding.Base64,
            FileName = name
        };

    private static MimeMessage Message(params (string Name, string ContentType, byte[] Data)[] attachments)
    {
        var body = new Multipart("mixed") { new TextPart("plain") { Text = "Kính gửi" } };
        foreach (var (name, contentType, data) in attachments)
        {
            body.Add(Attachment(name, contentType, data));
        }

        return new MimeMessage { Body = body };
    }

    private static byte[] Raw(MimeMessage message)
    {
        using var buffer = new MemoryStream();
        message.WriteTo(buffer);
        return buffer.ToArray();
    }
}
