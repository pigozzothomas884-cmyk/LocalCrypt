using System.Security.Cryptography;
using Windows.Security.Credentials;
using Windows.Security.Cryptography;

namespace LocalCrypt;

public static class WindowsHelloService
{
    public static Task<bool> IsSupportedAsync() => KeyCredentialManager.IsSupportedAsync().AsTask();

    public static async Task<string> CreateCredentialAsync()
    {
        var name = $"LocalCrypt-{Guid.NewGuid():N}";
        var result = await KeyCredentialManager.RequestCreateAsync(
            name,
            KeyCredentialCreationOption.ReplaceExisting);

        if (result.Status != KeyCredentialStatus.Success)
            throw new InvalidOperationException($"Windows Hello non ha creato la credenziale: {result.Status}.");

        return name;
    }

    public static async Task<bool> ConfirmUserAsync(string credentialName)
    {
        var retrieval = await KeyCredentialManager.OpenAsync(credentialName);
        if (retrieval.Status != KeyCredentialStatus.Success || retrieval.Credential is null)
            return false;

        byte[] challenge = RandomNumberGenerator.GetBytes(32);
        try
        {
            var result = await retrieval.Credential.RequestSignAsync(
                CryptographicBuffer.CreateFromByteArray(challenge));
            return result.Status == KeyCredentialStatus.Success;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(challenge);
        }
    }

    public static async Task DeleteCredentialAsync(string credentialName)
    {
        await KeyCredentialManager.DeleteAsync(credentialName);
    }
}
