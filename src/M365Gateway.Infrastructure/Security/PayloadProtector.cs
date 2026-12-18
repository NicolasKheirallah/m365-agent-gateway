using Microsoft.AspNetCore.DataProtection;

namespace M365Gateway.Infrastructure.Security;

public interface IPayloadProtector
{
    string Protect(string plaintext, string purpose);
    string Unprotect(string ciphertext, string purpose);
}

/// <summary>
/// ASP.NET Core Data Protection wrapper used for approval arguments and cached credentials.
/// Key-ring persistence and HSM/KMS backing are deployment responsibilities, never DB-stored.
/// </summary>
public sealed class DataProtectionPayloadProtector(IDataProtectionProvider provider) : IPayloadProtector
{
    private const string ApplicationName = "M365Gateway";

    public string Protect(string plaintext, string purpose)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        return provider.CreateProtector(ApplicationName, purpose).Protect(plaintext);
    }

    public string Unprotect(string ciphertext, string purpose)
    {
        ArgumentNullException.ThrowIfNull(ciphertext);
        return provider.CreateProtector(ApplicationName, purpose).Unprotect(ciphertext);
    }
}
