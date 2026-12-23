using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace RemotePlay;

/// <summary>Crea la clave del autor y firma con ella. La clave privada se guarda cifrada y fuera del repositorio.</summary>
internal static partial class ReleaseKey
{
    internal const int MinimumPassword = 12;

    internal static void Create(string privatePath, string publicSource, string repository, string password)
    {
        privatePath = Path.GetFullPath(privatePath);
        string inside = Path.GetRelativePath(Path.GetFullPath(repository), privatePath);
        if (!Path.IsPathRooted(inside) && inside != ".." && !inside.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidOperationException("Guarda la clave privada fuera de la carpeta del proyecto: ahí podría acabar en GitHub.");
        if (File.Exists(privatePath))
            throw new InvalidOperationException($"Ya hay una clave en {privatePath}. No se cambió nada.");
        if (password.Length < MinimumPassword)
            throw new InvalidOperationException($"La contraseña necesita al menos {MinimumPassword} caracteres.");
        string source = File.ReadAllText(publicSource);
        if (!EmptyKey().IsMatch(source))
            throw new InvalidOperationException("El programa ya tiene una clave pública. Cambiarla impediría actualizar a quienes ya la usan.");

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string encrypted = key.ExportEncryptedPkcs8PrivateKeyPem(password,
            new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 600_000));
        Directory.CreateDirectory(Path.GetDirectoryName(privatePath)!);
        using (var file = new StreamWriter(new FileStream(privatePath, FileMode.CreateNew, FileAccess.Write)))
            file.Write(encrypted);
        string publicKey = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        File.WriteAllText(publicSource, EmptyKey().Replace(source, _ => $"Public = \"{publicKey}\";"));
    }

    /// <summary>Escribe la firma junto al archivo, solo si el programa publicado la va a aceptar.</summary>
    internal static string Sign(string privatePath, string package, string password, string publicKey)
    {
        using var key = ECDsa.Create();
        try { key.ImportFromEncryptedPem(File.ReadAllText(privatePath), password); }
        catch (CryptographicException) { throw new InvalidOperationException("La contraseña no abre esa clave."); }
        byte[] hash;
        using (FileStream file = File.OpenRead(package))
            hash = SHA256.HashData(file);
        string signature = UpdateSignature.Sign(key, hash);
        if (!UpdateSignature.IsValid(publicKey, hash, signature))
            throw new InvalidOperationException("Esta clave no es la que espera el programa (remote-play/UpdateKey.cs). No se firmó.");
        string target = package + ".sig";
        File.WriteAllText(target, signature);
        return target;
    }

    [GeneratedRegex("Public = \"\";")]
    private static partial Regex EmptyKey();
}
