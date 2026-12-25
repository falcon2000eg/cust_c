using System;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// تشفير والتحقق من كلمات المرور باستخدام PBKDF2-SHA256 المدمج في .NET 8
/// الصيغة: v1$PBKDF2-SHA256$100000$&lt;saltBase64&gt;$&lt;hashBase64&gt;
/// </summary>
public sealed class Pbkdf2PasswordHasher : IPasswordHasher
{
    public const string FormatVersion = "v1";
    public const string AlgorithmName = "PBKDF2-SHA256";
    public const int DefaultIterations = 100_000;
    public const int SaltSizeBytes = 16;
    public const int HashSizeBytes = 32;
    public const int MinimumNonWhitespaceLength = 6;
    private const int MaxAllowedIterations = 5_000_000;

    public PasswordValidationResult ValidatePasswordPolicy(string? password)
    {
        if (string.IsNullOrEmpty(password))
        {
            return PasswordValidationResult.Invalid("يرجى إدخال كلمة المرور.");
        }

        var nonWhitespaceCount = password.Count(c => !char.IsWhiteSpace(c));
        if (nonWhitespaceCount == 0)
        {
            return PasswordValidationResult.Invalid("يرجى إدخال كلمة مرور صالحة (لا يمكن أن تتكون من مسافات فقط).");
        }

        if (nonWhitespaceCount < MinimumNonWhitespaceLength)
        {
            return PasswordValidationResult.Invalid(
                $"كلمة المرور يجب أن تحتوي على {MinimumNonWhitespaceLength} أحرف أو أرقام على الأقل (بدون احتساب المسافات).");
        }

        return PasswordValidationResult.Valid();
    }

    public string HashPassword(string password)
    {
        var validation = ValidatePasswordPolicy(password);
        if (!validation.IsValid)
        {
            throw new ArgumentException(validation.ErrorMessage ?? "كلمة المرور غير صالحة.", nameof(password));
        }

        var salt = RandomNumberGenerator.GetBytes(SaltSizeBytes);
        var derivedKey = Rfc2898DeriveBytes.Pbkdf2(
            password,
            salt,
            DefaultIterations,
            HashAlgorithmName.SHA256,
            HashSizeBytes);

        return string.Join(
            "$",
            FormatVersion,
            AlgorithmName,
            DefaultIterations.ToString(CultureInfo.InvariantCulture),
            Convert.ToBase64String(salt),
            Convert.ToBase64String(derivedKey));
    }

    public bool VerifyPassword(string? password, string? storedHash)
    {
        if (string.IsNullOrEmpty(password) || string.IsNullOrWhiteSpace(storedHash))
        {
            return false;
        }

        var parts = storedHash.Split('$');
        if (parts.Length != 5)
        {
            return false;
        }

        if (!string.Equals(parts[0], FormatVersion, StringComparison.Ordinal) ||
            !string.Equals(parts[1], AlgorithmName, StringComparison.Ordinal))
        {
            return false;
        }

        if (!int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var iterations) ||
            iterations <= 0 ||
            iterations > MaxAllowedIterations)
        {
            return false;
        }

        byte[] salt;
        byte[] expectedHash;
        try
        {
            salt = Convert.FromBase64String(parts[3]);
            expectedHash = Convert.FromBase64String(parts[4]);
        }
        catch (FormatException)
        {
            return false;
        }

        if (salt.Length < 8 || expectedHash.Length < 16)
        {
            return false;
        }

        var actualHash = Rfc2898DeriveBytes.Pbkdf2(
            password,
            salt,
            iterations,
            HashAlgorithmName.SHA256,
            expectedHash.Length);

        return CryptographicOperations.FixedTimeEquals(actualHash, expectedHash);
    }
}
