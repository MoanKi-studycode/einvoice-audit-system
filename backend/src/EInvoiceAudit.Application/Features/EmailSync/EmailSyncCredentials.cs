using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Domain.Entities;

namespace EInvoiceAudit.Application.Features.EmailSync;

public static class EmailSyncCredentials
{
    public static string AssociatedData(Guid companyId, Guid configId) =>
        $"email_sync_configs:{companyId:N}:{configId:N}:password";

    public static bool TryReadPassword(ISecretProtector protector, EmailSyncConfig config, out string password)
    {
        password = string.Empty;
        if (protector.State != SecretProtectorState.READY
            || string.IsNullOrEmpty(config.PasswordCiphertext)
            || string.IsNullOrEmpty(config.PasswordKeyId))
        {
            return false;
        }

        return protector.TryUnprotect(
            new ProtectedSecret(config.PasswordCiphertext, config.PasswordKeyId),
            AssociatedData(config.CompanyId, config.Id),
            out password);
    }
}
