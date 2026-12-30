using System.ComponentModel.DataAnnotations;

namespace BankApp.Api.Contracts;

public record RegisterRequest(
    [StringLength(100, MinimumLength = 1)] string FirstName,
    [StringLength(100, MinimumLength = 1)] string LastName,
    [EmailAddress, StringLength(254)] string Email,
    [StringLength(128, MinimumLength = 10)] string Password);

public record LoginRequest(
    [StringLength(254)] string Email,
    [StringLength(128)] string Password);

public record RefreshRequest([StringLength(200)] string RefreshToken);

public record ChangePasswordRequest(
    [StringLength(128)] string CurrentPassword,
    [StringLength(128, MinimumLength = 10)] string NewPassword);

public record CreatePinRequest([StringLength(6)] string Pin, [StringLength(128)] string Password);

public record ChangePinRequest([StringLength(6)] string CurrentPin, [StringLength(6)] string NewPin);

public record ResetPinRequest([StringLength(6)] string NewPin, [StringLength(128)] string Password);

public record TokenResponse(string AccessToken, string TokenType, int ExpiresIn, string RefreshToken);

public record UserResponse(Guid Id, string FirstName, string LastName, string Email, IReadOnlyList<string> Roles, bool HasPin);
