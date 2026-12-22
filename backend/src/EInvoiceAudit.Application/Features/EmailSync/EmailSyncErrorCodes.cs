using EInvoiceAudit.Application.Common.Interfaces;

namespace EInvoiceAudit.Application.Features.EmailSync;

public static class EmailSyncErrorCodes
{
    public const string CredentialKeyNotConfiguredErrorCode = "EMAIL_CREDENTIAL_KEY_NOT_CONFIGURED";
    public const string PasswordRequiredErrorCode = "EMAIL_SYNC_PASSWORD_REQUIRED";
    public const string PasswordReentryRequiredErrorCode = "EMAIL_SYNC_PASSWORD_REENTRY_REQUIRED";
    public const string NotConfiguredErrorCode = "EMAIL_SYNC_NOT_CONFIGURED";
    public const string ImapAuthFailedErrorCode = "EMAIL_IMAP_AUTH_FAILED";
    public const string ImapConnectFailedErrorCode = "EMAIL_IMAP_CONNECT_FAILED";
    public const string ImapCertificateInvalidErrorCode = "EMAIL_IMAP_CERTIFICATE_INVALID";
    public const string ImapFolderNotFoundErrorCode = "EMAIL_IMAP_FOLDER_NOT_FOUND";
    public const string ImapHostNotAllowedErrorCode = "EMAIL_IMAP_HOST_NOT_ALLOWED";

    public static string? From(ImapFailure failure) => failure switch
    {
        ImapFailure.NONE => null,
        ImapFailure.AUTHENTICATION_FAILED => ImapAuthFailedErrorCode,
        ImapFailure.CERTIFICATE_INVALID => ImapCertificateInvalidErrorCode,
        ImapFailure.FOLDER_NOT_FOUND => ImapFolderNotFoundErrorCode,
        ImapFailure.HOST_NOT_ALLOWED => ImapHostNotAllowedErrorCode,
        _ => ImapConnectFailedErrorCode
    };
}
