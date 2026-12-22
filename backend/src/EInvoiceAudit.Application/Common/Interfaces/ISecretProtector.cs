namespace EInvoiceAudit.Application.Common.Interfaces;

public enum SecretProtectorState
{
    READY,
    KEY_MISSING,
    KEY_INVALID
}

public sealed record ProtectedSecret(string Ciphertext, string KeyId);

public interface ISecretProtector
{
    SecretProtectorState State { get; }

    string? KeyId { get; }

    ProtectedSecret Protect(string plaintext, string associatedData);

    bool TryUnprotect(ProtectedSecret secret, string associatedData, out string plaintext);
}
