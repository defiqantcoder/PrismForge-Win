using System.Security.Cryptography;
using System.Text;

namespace PrismForge.Core.Data;

/// <summary>
/// Encrypts optional Hugging Face access tokens at rest using Windows DPAPI (CurrentUser scope).
/// </summary>
public sealed class HfTokenStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("PrismForge.Win.HfToken.v1");
    private readonly string _tokenPath;

    public HfTokenStore(string baseDir)
    {
        _tokenPath = Path.Combine(baseDir, "hf_token.dpapi");
    }

    public void SaveToken(string token)
    {
        string trimmed = token.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            ClearToken();
            return;
        }

        string? dir = Path.GetDirectoryName(_tokenPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        byte[] plain = Encoding.UTF8.GetBytes(trimmed);
        byte[] protectedBytes = OperatingSystem.IsWindows()
            ? ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser)
            : plain;
        File.WriteAllBytes(_tokenPath, protectedBytes);
    }

    public string? LoadToken()
    {
        if (!File.Exists(_tokenPath)) return null;
        try
        {
            byte[] protectedBytes = File.ReadAllBytes(_tokenPath);
            byte[] plain = OperatingSystem.IsWindows()
                ? ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser)
                : protectedBytes;
            return Encoding.UTF8.GetString(plain);
        }
        catch
        {
            return null;
        }
    }

    public bool HasToken() => !string.IsNullOrWhiteSpace(LoadToken());

    public void ClearToken()
    {
        try { if (File.Exists(_tokenPath)) File.Delete(_tokenPath); } catch { }
    }
}
