using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;

namespace TrackNet.Api.Authentication;

/// <summary>Verify imported Keycloak hashes once; Identity rehashes successful logins to its native format.</summary>
public sealed class MigratedPasswordHasher(IOptions<PasswordHasherOptions> options) : PasswordHasher<LocalAccount>(options)
{
    public const string Prefix = "keycloak:";

    public override PasswordVerificationResult VerifyHashedPassword(LocalAccount user, string hashedPassword, string providedPassword)
    {
        if (!hashedPassword.StartsWith(Prefix, StringComparison.Ordinal))
            return base.VerifyHashedPassword(user, hashedPassword, providedPassword);
        try
        {
            var hash = JsonSerializer.Deserialize<ImportedPassword>(hashedPassword[Prefix.Length..])!;
            hash.Validate();
            var expected = Convert.FromBase64String(hash.Hash);
            var salt = Convert.FromBase64String(hash.Salt);
            byte[] actual;
            if (hash.Algorithm == "argon2")
            {
                var generator = new Argon2BytesGenerator();
                generator.Init(new Argon2Parameters.Builder(Argon2Parameters.Argon2id)
                    .WithVersion(Argon2Parameters.Version13).WithSalt(salt)
                    .WithMemoryAsKB(hash.Memory).WithParallelism(hash.Parallelism).WithIterations(hash.Iterations).Build());
                actual = new byte[expected.Length];
                generator.GenerateBytes(Encoding.UTF8.GetBytes(providedPassword), actual);
            }
            else
            {
                var algorithm = hash.Algorithm switch
                {
                    "pbkdf2-sha256" => HashAlgorithmName.SHA256,
                    "pbkdf2-sha512" => HashAlgorithmName.SHA512,
                    "pbkdf2" => HashAlgorithmName.SHA1,
                    _ => throw new InvalidDataException("Unsupported password algorithm.")
                };
                actual = Rfc2898DeriveBytes.Pbkdf2(providedPassword, salt, hash.Iterations, algorithm, expected.Length);
            }
            return CryptographicOperations.FixedTimeEquals(actual, expected)
                ? PasswordVerificationResult.SuccessRehashNeeded : PasswordVerificationResult.Failed;
        }
        catch (Exception error) when (error is JsonException or FormatException or InvalidDataException or ArgumentException)
        { return PasswordVerificationResult.Failed; }
    }
}

public sealed record ImportedPassword(string Algorithm, string Hash, string Salt, int Iterations, int Memory = 0, int Parallelism = 0)
{
    public void Validate()
    {
        if (Convert.FromBase64String(Hash).Length is < 16 or > 128 || Convert.FromBase64String(Salt).Length is < 8 or > 128)
            throw new InvalidDataException("Unsupported password hash or salt length.");
        if (Algorithm == "argon2")
        {
            // Bound memory/CPU for this small installation; reject, never silently weaken an imported credential.
            if (Iterations is < 1 or > 20 || Parallelism is < 1 or > 16 || Memory < 8 * Parallelism || Memory > 262144)
                throw new InvalidDataException("Unsupported Argon2 cost parameters.");
        }
        else if (Algorithm is not ("pbkdf2" or "pbkdf2-sha256" or "pbkdf2-sha512") || Iterations is < 1 or > 2000000)
            throw new InvalidDataException("Unsupported password algorithm or cost.");
    }

    public static ImportedPassword FromKeycloak(JsonElement credential)
    {
        using var metadata = JsonDocument.Parse(credential.GetProperty("credentialData").GetString()!);
        using var secret = JsonDocument.Parse(credential.GetProperty("secretData").GetString()!);
        var data = metadata.RootElement;
        var algorithm = data.GetProperty("algorithm").GetString()!;
        var memory = 0; var parallelism = 0;
        if (algorithm == "argon2")
        {
            var parameters = data.GetProperty("additionalParameters");
            if (parameters.GetProperty("type")[0].GetString() != "id" || parameters.GetProperty("version")[0].GetString() != "1.3")
                throw new InvalidDataException("Only Keycloak Argon2id 1.3 is supported.");
            memory = int.Parse(parameters.GetProperty("memory")[0].GetString()!, System.Globalization.CultureInfo.InvariantCulture);
            parallelism = int.Parse(parameters.GetProperty("parallelism")[0].GetString()!, System.Globalization.CultureInfo.InvariantCulture);
            if (int.Parse(parameters.GetProperty("hashLength")[0].GetString()!, System.Globalization.CultureInfo.InvariantCulture)
                != Convert.FromBase64String(secret.RootElement.GetProperty("value").GetString()!).Length)
                throw new InvalidDataException("Argon2 hash length does not match metadata.");
        }
        var result = new ImportedPassword(algorithm, secret.RootElement.GetProperty("value").GetString()!,
            secret.RootElement.GetProperty("salt").GetString()!, data.GetProperty("hashIterations").GetInt32(), memory, parallelism);
        result.Validate();
        return result;
    }
}
