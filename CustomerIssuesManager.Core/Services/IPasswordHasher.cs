namespace CustomerIssuesManager.Core.Services;

public sealed class PasswordValidationResult
{
    public bool IsValid { get; init; }
    public string? ErrorMessage { get; init; }

    public static PasswordValidationResult Valid() => new() { IsValid = true };

    public static PasswordValidationResult Invalid(string errorMessage) => new()
    {
        IsValid = false,
        ErrorMessage = errorMessage
    };
}

public interface IPasswordHasher
{
    PasswordValidationResult ValidatePasswordPolicy(string? password);
    string HashPassword(string password);
    bool VerifyPassword(string? password, string? storedHash);
    bool NeedsRehash(string? storedHash);
}
