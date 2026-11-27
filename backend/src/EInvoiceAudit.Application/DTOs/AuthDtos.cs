namespace EInvoiceAudit.Application.DTOs;

public sealed record LoginRequest(string Email, string Password);

public sealed record AuthenticatedUserDto(Guid Id, string FullName, string Role);

public sealed record LoginResponse(
    string AccessToken,
    int ExpiresIn,
    AuthenticatedUserDto User);

public sealed record RefreshResponse(
    string AccessToken,
    int ExpiresIn);
