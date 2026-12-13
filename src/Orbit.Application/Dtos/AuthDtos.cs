using System.ComponentModel.DataAnnotations;
using Orbit.Domain;
using Orbit.Application.Common;

namespace Orbit.Application.Dtos;

public class LoginRequest
{
    [Required, StringLength(160)]
    public string UserNameOrEmail { get; set; } = string.Empty;

    /// <summary>
    /// Not checked while the server runs as a demo (<c>IS_DEMO=on</c>), where the form exists to let people
    /// look around. Everywhere else an empty or wrong value answers the same way an unknown account does, so
    /// it is not marked required: the demo has to be able to answer a form that only filled in a name.
    /// </summary>
    [StringLength(100)]
    public string Password { get; set; } = string.Empty;

    /// <summary>Client hint: "web" keeps the session longer than "mobile".</summary>
    [StringLength(20)]
    public string Client { get; set; } = "web";

    /// <summary>
    /// Which seat a demo visitor takes when the name they typed is not an account: administrator, manager or
    /// representative. Ignored unless the server is a demo, so no real deployment can be steered by it.
    /// </summary>
    [StringLength(20)]
    public string? DemoRole { get; set; }
}

/// <summary>
/// What a client may know before it has a session. Today it is only whether this deployment is a demo, but
/// that single flag changes the whole login screen, so it has to be readable by somebody who is not signed
/// in yet.
/// </summary>
public record AuthInfoDto(bool Demo, string? DemoNotice);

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
