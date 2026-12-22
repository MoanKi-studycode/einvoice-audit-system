using System.Security.Cryptography;
using System.Text;
using EInvoiceAudit.Application.Common.Interfaces;

namespace EInvoiceAudit.Infrastructure.Security;

public sealed class EmailCredentialOptions
{
    public string? Key { get; set; }
}

public sealed class AesGcmSecretProtector : ISecretProtector
{
    public const int KeySizeBytes = 32;
    private const int NonceSizeBytes = 12;
    private const int TagSizeBytes = 16;
    private const string FormatPrefix = "v1.";

    private readonly byte[]? _key;

    public AesGcmSecretProtector(EmailCredentialOptions options)
    {
        (State, _key) = ParseKey(options.Key);
        KeyId = _key is null ? null : "k1-" + Convert.ToHexString(SHA256.HashData(_key))[..16].ToLowerInvariant();
    }

    public SecretProtectorState State { get; }

    public string? KeyId { get; }

    public ProtectedSecret Protect(string plaintext, string associatedData)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        ArgumentNullException.ThrowIfNull(associatedData);
        if (_key is null)
        {
            throw new InvalidOperationException("EMAIL_CREDENTIAL_KEY is not configured.");
        }

        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        var payload = new byte[NonceSizeBytes + TagSizeBytes + plainBytes.Length];
        var nonce = payload.AsSpan(0, NonceSizeBytes);
        RandomNumberGenerator.Fill(nonce);
        using (var aes = new AesGcm(_key, TagSizeBytes))
        {
            aes.Encrypt(
                nonce,
                plainBytes,
                payload.AsSpan(NonceSizeBytes + TagSizeBytes),
                payload.AsSpan(NonceSizeBytes, TagSizeBytes),
                Encoding.UTF8.GetBytes(associatedData));
        }

        CryptographicOperations.ZeroMemory(plainBytes);
        return new ProtectedSecret(FormatPrefix + Convert.ToBase64String(payload), KeyId!);
    }

    public bool TryUnprotect(ProtectedSecret secret, string associatedData, out string plaintext)
    {
        plaintext = string.Empty;
        if (_key is null
            || !string.Equals(secret.KeyId, KeyId, StringComparison.Ordinal)
            || !secret.Ciphertext.StartsWith(FormatPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        byte[] payload;
        try
        {
            payload = Convert.FromBase64String(secret.Ciphertext[FormatPrefix.Length..]);
        }
        catch (FormatException)
        {
            return false;
        }

        if (payload.Length < NonceSizeBytes + TagSizeBytes)
        {
            return false;
        }

        var plainBytes = new byte[payload.Length - NonceSizeBytes - TagSizeBytes];
        try
        {
            using var aes = new AesGcm(_key, TagSizeBytes);
            aes.Decrypt(
                payload.AsSpan(0, NonceSizeBytes),
                payload.AsSpan(NonceSizeBytes + TagSizeBytes),
                payload.AsSpan(NonceSizeBytes, TagSizeBytes),
                plainBytes,
                Encoding.UTF8.GetBytes(associatedData));
            plaintext = Encoding.UTF8.GetString(plainBytes);
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBytes);
        }
    }

    private static (SecretProtectorState State, byte[]? Key) ParseKey(string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured))
        {
            return (SecretProtectorState.KEY_MISSING, null);
        }

        if (ProductionSecretsGuard.IsPlaceholder(configured))
        {
            return (SecretProtectorState.KEY_INVALID, null);
        }

        try
        {
            var key = Convert.FromBase64String(configured.Trim());
            if (key.Length != KeySizeBytes || key.All(b => b == key[0]))
            {
                return (SecretProtectorState.KEY_INVALID, null);
            }

            return (SecretProtectorState.READY, key);
        }
        catch (FormatException)
        {
            return (SecretProtectorState.KEY_INVALID, null);
        }
    }
}
