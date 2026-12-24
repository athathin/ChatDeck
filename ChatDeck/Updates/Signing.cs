using System.Security.Cryptography;
using System.Text;

namespace DeckUpdates;

/// <summary>
/// The signature every release file has next to it on GitHub ("&lt;file&gt;.sig"). It's made on the developer's own PC with a key that is
/// on no server, so a file somebody else puts in a release is never installed, not even from the project's own page. It names the
/// repo, the version, the file and its SHA-256: a signature can't be moved to another app, version or file.
/// </summary>
public static class Signing
{
    /// <summary>The public halves of the signing keys (they only check). A new key is added here one release before it's first used.</summary>
    private static readonly string[] PublicKeys =
    [
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEcxnX/BV9XaWeNaAcsgyqjR3Y8BT5dAL3U7YKNZ8GRFUdZBI1QgTNLtayEn/aldHRALq3ksd6wyOyjTOw8T8FHQ=="
    ];

    public const string Extension = ".sig";

    /// <summary>What is signed. <paramref name="version"/> is the release's tag, with or without its "v".</summary>
    public static byte[] Message(string repo, string version, string file, string sha256) =>
        Encoding.UTF8.GetBytes($"Deck release\n{repo}\n{version.TrimStart('v', 'V')}\n{file}\n{sha256.ToLowerInvariant()}\n");

    /// <summary>Whether <paramref name="signature"/> (the .sig file's text) was made for exactly this file with one of the keys.</summary>
    public static bool IsValid(string repo, string version, string file, string sha256, string? signature) =>
        IsValid(repo, version, file, sha256, signature, PublicKeys);

    internal static bool IsValid(string repo, string version, string file, string sha256, string? signature, IEnumerable<string> keys)
    {
        if (string.IsNullOrWhiteSpace(signature)) return false;
        try
        {
            var bytes = Convert.FromBase64String(signature.Trim());
            var message = Message(repo, version, file, sha256);
            foreach (var key in keys)
            {
                using var ec = ECDsa.Create();
                ec.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key), out _);
                if (ec.VerifyData(message, bytes, HashAlgorithmName.SHA256)) return true;
            }
        }
        catch (Exception e) when (e is FormatException or CryptographicException) { /* not a signature */ }
        return false;
    }
}
