using System;
using System.Security.Cryptography;

namespace LocalCrypt;

public sealed record TpmWrappedKey(string KeyName, string WrappedKey);

public static class TpmKeyService
{
    private static readonly CngProvider Provider = CngProvider.MicrosoftPlatformCryptoProvider;

    public static TpmWrappedKey CreateWrapper(ReadOnlySpan<byte> masterKey)
    {
        var keyName = $"LocalCrypt-{Guid.NewGuid():N}";
        var parameters = new CngKeyCreationParameters
        {
            Provider = Provider,
            KeyUsage = CngKeyUsages.Decryption,
            ExportPolicy = CngExportPolicies.None,
            UIPolicy = new CngUIPolicy(
                CngUIProtectionLevels.ForceHighProtection,
                "LocalCrypt",
                "Conferma l'accesso al vault con la sicurezza di Windows",
                "Windows Hello / TPM",
                "LocalCrypt")
        };
        parameters.Parameters.Add(new CngProperty("Length", BitConverter.GetBytes(2048), CngPropertyOptions.Persist));

        using var key = CngKey.Create(CngAlgorithm.Rsa, keyName, parameters);
        try
        {
            using var rsa = new RSACng(key);
            var wrapped = rsa.Encrypt(masterKey, RSAEncryptionPadding.OaepSHA256);
            return new TpmWrappedKey(keyName, Convert.ToBase64String(wrapped));
        }
        catch
        {
            key.Delete();
            throw;
        }
    }

    public static byte[] Unwrap(string keyName, string wrappedKey)
    {
        using var key = CngKey.Open(keyName, Provider, CngKeyOpenOptions.None);
        using var rsa = new RSACng(key);
        return rsa.Decrypt(Convert.FromBase64String(wrappedKey), RSAEncryptionPadding.OaepSHA256);
    }

    public static bool IsAvailable()
    {
        try
        {
            using var key = CngKey.Open("LocalCrypt-ProviderProbe", Provider, CngKeyOpenOptions.None);
            return true;
        }
        catch (CryptographicException)
        {
            try
            {
                using var rsa = new RSACng();
                return true;
            }
            catch (CryptographicException)
            {
                return false;
            }
        }
    }
}
