using System.Security.Cryptography;
using System.Text;

namespace RemotePlay;

/// <summary>ECDSA P-256 signature of a release package. Shared by the updater and the maintainer's signing tool.</summary>
internal static class UpdateSignature
{
    // Keeps a signature made for anything else from being accepted as an update.
    private const string Purpose = "RemotePlayCino update v1\n";
    internal const int MaxTextLength = 200;

    private static byte[] Message(ReadOnlySpan<byte> sha256) =>
        Encoding.ASCII.GetBytes(Purpose + Convert.ToHexStringLower(sha256));

    internal static string Sign(ECDsa key, ReadOnlySpan<byte> sha256) =>
        Convert.ToBase64String(key.SignData(Message(sha256), HashAlgorithmName.SHA256));

    internal static bool IsValid(string publicKey, ReadOnlySpan<byte> sha256, string? signature)
    {
        if (string.IsNullOrWhiteSpace(signature) || signature.Length > MaxTextLength)
            return false;
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
            return key.VerifyData(Message(sha256), Convert.FromBase64String(signature.Trim()), HashAlgorithmName.SHA256);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return false;
        }
    }
}
