using EInvoiceAudit.Infrastructure.Security;
using FluentAssertions;

namespace EInvoiceAudit.UnitTests;

public class PasswordHasherTests
{
    private readonly PasswordHasher _hasher = new();

    [Fact]
    public void Hash_And_Verify_Should_Succeed_With_Unique_Salt_Per_Call()
    {
        var hash1 = _hasher.Hash("ChangeMe@123");
        var hash2 = _hasher.Hash("ChangeMe@123");

        hash1.Should().NotBe(hash2);
        _hasher.Verify("ChangeMe@123", hash1).Should().BeTrue();
        _hasher.Verify("ChangeMe@123", hash2).Should().BeTrue();
    }

    [Fact]
    public void Verify_Should_Return_False_For_Wrong_Password_Or_Malformed_Hash()
    {
        var hash = _hasher.Hash("ChangeMe@123");

        _hasher.Verify("WrongPassword", hash).Should().BeFalse();
        _hasher.Verify("ChangeMe@123", "not-a-valid-hash").Should().BeFalse();
        _hasher.Verify("", hash).Should().BeFalse();
    }
}
