using System.ComponentModel.DataAnnotations;
using Orbit.Domain;
using Orbit.Application.Common;

namespace Orbit.Application.Dtos;

public class LoginRequest
{
    [Required, StringLength(160)]
    public string UserNameOrEmail { get; set; } = string.Empty;

    [Required, StringLength(100)]
    public string Password { get; set; } = string.Empty;

    /// <summary>Client hint: "web" keeps the session longer than "mobile".</summary>
    [StringLength(20)]
    public string Client { get; set; } = "web";
}

public record AuthUserDto(Guid Id, string UserName, string Email, string DisplayName, UserRole Role,
    string RoleLabel, string? JobTitle, string AvatarColor, string TimeZoneId, string Language,
    Guid? ManagerId, IReadOnlyList<string> Permissions, DataScope Scope);

public record LoginResponseDto(AuthUserDto User, string AccessToken, DateTime AccessTokenExpiresAtUtc,
    string RefreshToken, DateTime RefreshTokenExpiresAtUtc);

public class RefreshRequest
{
    [Required]
    public string RefreshToken { get; set; } = string.Empty;
}

public class ChangePasswordRequest
{
    [Required]
    public string CurrentPassword { get; set; } = string.Empty;

    [Required, StringLength(100, MinimumLength = 8)]
    public string NewPassword { get; set; } = string.Empty;
}

public record LoginAttemptDto(bool Success, string? UserName, string? IpAddress, DateTime AtUtc,
    string? FailureReason);
