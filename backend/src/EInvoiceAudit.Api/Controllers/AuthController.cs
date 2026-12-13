using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Security;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Application.Features.Auth;
using EInvoiceAudit.Api.Extensions;
using EInvoiceAudit.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace EInvoiceAudit.Api.Controllers;

[ApiController]
[Route("api/v1/auth")]
public sealed class AuthController : ControllerBase
{
    public const string RefreshTokenCookieName = "refreshToken";

    private readonly IAuthService _authService;
    private readonly ICurrentUser _currentUser;
    private readonly AuthCookieOptions _cookieOptions;

    public AuthController(IAuthService authService, ICurrentUser currentUser, IOptions<AuthCookieOptions> cookieOptions)
    {
        _authService = authService;
        _currentUser = currentUser;
        _cookieOptions = cookieOptions.Value;
    }

    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting(AuthProtectionExtensions.LoginRateLimitPolicy)]
    [ProducesResponseType(typeof(LoginResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<LoginResponse>> Login(
        [FromBody] LoginRequest request,
        CancellationToken cancellationToken)
    {
        var ipAddress = HttpContext.Connection.RemoteIpAddress?.ToString();
        var result = await _authService.LoginAsync(request, ipAddress, cancellationToken);

        SetRefreshTokenCookie(result.RefreshToken, result.RefreshExpiresAtUtc);
        return Ok(result.Response);
    }

    [HttpPost("refresh")]
    [AllowAnonymous]
    [EnableRateLimiting(AuthProtectionExtensions.RefreshRateLimitPolicy)]
    [ProducesResponseType(typeof(RefreshResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<RefreshResponse>> Refresh(CancellationToken cancellationToken)
    {
        var refreshToken = Request.Cookies[RefreshTokenCookieName];
        var ipAddress = HttpContext.Connection.RemoteIpAddress?.ToString();
        var userAgent = Request.Headers.UserAgent.ToString();
        var result = await _authService.RefreshAsync(refreshToken, ipAddress, userAgent, cancellationToken);

        SetRefreshTokenCookie(result.RefreshToken, result.RefreshExpiresAtUtc);
        return Ok(result.Response);
    }

    [HttpPost("logout")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout(CancellationToken cancellationToken)
    {
        var refreshToken = Request.Cookies[RefreshTokenCookieName];
        await _authService.LogoutAsync(refreshToken, cancellationToken);

        Response.Cookies.Delete(RefreshTokenCookieName, BuildCookieOptions(DateTimeOffset.UtcNow.AddDays(-1)));
        return NoContent();
    }

    [HttpGet("me")]
    [Authorize(Policy = AuthPolicies.RequireAnyRole)]
    [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public IActionResult Me()
    {
        return Ok(new
        {
            userId = _currentUser.UserId,
            companyId = _currentUser.CompanyId,
            email = _currentUser.Email,
            role = _currentUser.Role?.ToString()
        });
    }

    private void SetRefreshTokenCookie(string token, DateTimeOffset expiresAtUtc)
    {
        Response.Cookies.Append(RefreshTokenCookieName, token, BuildCookieOptions(expiresAtUtc));
    }

    private CookieOptions BuildCookieOptions(DateTimeOffset expiresAtUtc) => new()
    {
        HttpOnly = true,
        Secure = _cookieOptions.Secure,
        SameSite = SameSiteMode.Strict,
        Path = "/api/v1/auth",
        Expires = expiresAtUtc
    };
}
