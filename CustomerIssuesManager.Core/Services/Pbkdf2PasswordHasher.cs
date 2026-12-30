using System;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// تشفير والتحقق من كلمات المرور باستخدام PBKDF2-SHA256 المدمج في .NET 8 (وفق توصية OWASP بـ 600,000 تكرار)
/// الصيغة: v1$PBKDF2-SHA256$600000$&lt;saltBase64&gt;$&lt;hashBase64&gt;
/// </summary>
public sealed class Pbkdf2PasswordHasher : IPasswordHasher
{
    public const string FormatVersion = "v1";
    public const string AlgorithmName = "PBKDF2-SHA256";
    public const int DefaultIterations = 600_000;
    public const int SaltSizeBytes = 16;
    public const int HashSizeBytes = 32;
    public const int MinimumNonWhitespaceLength = 6;
    private const int MaxAllowedIterations = 5_000_000;

    private readonly int _iterations;

    public Pbkdf2PasswordHasher(int iterations = DefaultIterations)
    {
        if (iterations <= 0 || iterations > MaxAllowedIterations)
        {
            throw new ArgumentOutOfRangeException(
                nameof(iterations),
                $"عدد تكرارات التشفير يجب أن يكون بين 1 و {MaxAllowedIterations}.");
        }

        _iterations = iterations;
    }

    public int Iterations => _iterations;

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
            _iterations,
            HashAlgorithmName.SHA256,
            HashSizeBytes);

        return string.Join(
            "$",
            FormatVersion,
            AlgorithmName,
            _iterations.ToString(CultureInfo.InvariantCulture),
            Convert.ToBase64String(salt),
            Convert.ToBase64String(derivedKey));
    }

    public bool NeedsRehash(string? storedHash)
    {
        if (!TryParseStoredHash(storedHash, out var iterations, out _, out _))
        {
            return false;
        }

        return iterations < _iterations;
    }

    public bool VerifyPassword(string? password, string? storedHash)
    {
        if (string.IsNullOrEmpty(password))
        {
            return false;
        }

        if (!TryParseStoredHash(storedHash, out var iterations, out var salt, out var expectedHash))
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

    private static bool TryParseStoredHash(
        string? storedHash,
        out int iterations,
        out byte[] salt,
        out byte[] expectedHash)
    {
        iterations = 0;
        salt = Array.Empty<byte>();
        expectedHash = Array.Empty<byte>();

        if (string.IsNullOrWhiteSpace(storedHash))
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

        if (!int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out iterations) ||
            iterations <= 0 ||
            iterations > MaxAllowedIterations)
        {
            return false;
        }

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

        return true;
    }
}
