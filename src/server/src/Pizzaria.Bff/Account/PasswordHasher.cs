using System.Security.Cryptography;
using System.Text;

namespace Pizzaria.Bff.Account;

/// <summary>
/// Hash de senha com PBKDF2 (Rfc2898DeriveBytes, SHA-512, 210.000 iterações,
/// salt de 32 bytes, hash de 32 bytes). Formato persistido:
/// "iterations.saltBase64.hashBase64". Nenhum pacote NuGet novo (sem Identity).
/// Verificação em tempo constante (FixedTimeEquals).
/// </summary>
public static class PasswordHasher
{
    public const int Iterations = 210_000;
    private const int SaltBytes = 32;
    private const int HashBytes = 32;

    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA512, HashBytes);
        return $"{Iterations}.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(hash)}";
    }

    public static bool Verify(string password, string stored)
    {
        try
        {
            var parts = stored.Split('.');
            if (parts.Length != 3 || !int.TryParse(parts[0], out var iterations) || iterations <= 0)
                return false;
            var salt = Convert.FromBase64String(parts[1]);
            var expected = Convert.FromBase64String(parts[2]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA512, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>Normalização de e-mail: minúsculas + trim (usada no cadastro e na busca).</summary>
    public static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();

    /// <summary>Normalização de telefone: só dígitos (aceita "(11) 98765-4321" na entrada).</summary>
    public static string NormalizePhone(string phone) =>
        new(phone.Where(char.IsDigit).ToArray());

    /// <summary>E-mail válido? MailAddress + igualdade com o texto normalizado.</summary>
    public static bool IsValidEmail(string email)
    {
        try
        {
            var addr = new System.Net.Mail.MailAddress(email.Trim());
            return addr.Address == email.Trim() && addr.Host.Contains('.');
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
