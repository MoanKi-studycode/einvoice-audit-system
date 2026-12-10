namespace EInvoiceAudit.Domain.Exceptions;

public sealed class ReferentialIntegrityException : DomainException
{
    public const string Code = "REFERENCED_RECORD_NOT_FOUND";

    public ReferentialIntegrityException(string dependentEntity, string principalEntity, object principalKey)
        : base(
            errorCode: Code,
            message: $"Cannot save {dependentEntity} because the referenced {principalEntity} '{principalKey}' does not exist or has been deleted.",
            statusCode: 409)
    {
        DependentEntity = dependentEntity;
        PrincipalEntity = principalEntity;
    }

    public string DependentEntity { get; }
    public string PrincipalEntity { get; }
}
