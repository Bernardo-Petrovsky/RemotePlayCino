using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace RemotePlay;

/// <summary>Looks for a newer release on GitHub, downloads it, checks its SHA-256 and signature, and swaps the program folder after exit.</summary>
internal static class Updater
{
    internal const string Repository = "Bernardo-Petrovsky/RemotePlayCino";
    private const long MaxPackageBytes = 700L * 1024 * 1024;
    private static readonly string[] TrustedHosts =
        ["github.com", "api.github.com", "objects.githubusercontent.com", "release-assets.githubusercontent.com"];

    private static readonly HttpClient Http = CreateClient();

    internal sealed record Release(string Version, Uri Package, string Sha256, long Size, string? Signature = null)
    {
        internal bool IsExecutable => Package.AbsolutePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
    }

    internal static Version Current { get; } =
        Version.TryParse(Application.ProductVersion.Split('+')[0], out Version? parsed) ? parsed : new Version(0, 0);

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 5 })
            { Timeout = TimeSpan.FromMinutes(15) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("RemotePlayCino-Updater", "1"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    private static bool IsTrusted(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps && TrustedHosts.Any(host => uri.Host.Equals(host, StringComparison.OrdinalIgnoreCase));

    /// <summary>Returns the newest release when it is newer than this program, or null when this one is current.</summary>
    internal static async Task<Release?> CheckAsync(CancellationToken stop = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using HttpResponseMessage response = await Http.GetAsync(
            $"https://api.github.com/repos/{Repository}/releases/latest", timeout.Token);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            throw new InvalidOperationException("Todavía no hay versiones publicadas.");
        response.EnsureSuccessStatusCode();
        using JsonDocument json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(timeout.Token), cancellationToken: timeout.Token);
        return await ReadReleaseAsync(json.RootElement, timeout.Token);
    }

    internal static async Task<Release?> ReadReleaseAsync(JsonElement root, CancellationToken stop,
        string publicKey = UpdateKey.Public, Func<Uri, CancellationToken, Task<string>>? download = null)
    {
        download ??= DownloadTextAsync;
        string tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out Version? latest))
            throw new InvalidOperationException($"La versión «{tag}» no tiene un número válido.");
        if (latest <= Current)
            return null;

        JsonElement? executable = null, archive = null;
        foreach (JsonElement asset in root.GetProperty("assets").EnumerateArray())
        {
            string name = asset.GetProperty("name").GetString() ?? "";
            if (name.StartsWith("RemotePlayCino", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                archive = asset;
            else if (name.Equals("RemotePlayCino.exe", StringComparison.OrdinalIgnoreCase))
                executable = asset;
        }
        JsonElement? package = PortableFiles.IsBundled ? executable ?? archive : archive ?? executable;
        if (package is not { } zip)
            throw new InvalidOperationException("La versión publicada no incluye el EXE portátil ni el paquete ZIP.");
        var url = new Uri(zip.GetProperty("browser_download_url").GetString() ?? "");
        if (!IsTrusted(url))
            throw new InvalidOperationException("La descarga no viene de GitHub.");
        long size = zip.GetProperty("size").GetInt64();
        if (size is <= 0 or > MaxPackageBytes)
            throw new InvalidOperationException("El tamaño del paquete no es válido.");

        string? hash = null;
        if (zip.TryGetProperty("digest", out JsonElement digest) && digest.GetString() is { } text && text.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            hash = text[7..];
        else
        {
            if (FindAsset(root, zip.GetProperty("name").GetString() + ".sha256") is { } sumUrl)
                hash = (await download(sumUrl, stop)).Split(' ', '\t', '\r', '\n')[0];
        }
        if (hash is null || hash.Length != 64 || !hash.All(Uri.IsHexDigit))
            throw new InvalidOperationException("La versión no trae una huella SHA-256 válida; por seguridad no se instala.");
        string? signature = null;
        if (publicKey.Length > 0)
        {
            // Whoever controls the GitHub account can replace the package and its hash, but not sign them.
            if (FindAsset(root, zip.GetProperty("name").GetString() + ".sig") is { } signatureUrl)
                signature = await download(signatureUrl, stop);
            if (!UpdateSignature.IsValid(publicKey, Convert.FromHexString(hash), signature))
                throw new InvalidOperationException("La versión nueva no tiene una firma válida del autor; por seguridad no se instala.");
        }
        return new Release(latest.ToString(), url, hash.ToLowerInvariant(), size, signature);
    }

    private static Uri? FindAsset(JsonElement root, string name)
    {
        foreach (JsonElement asset in root.GetProperty("assets").EnumerateArray())
        {
            if (!string.Equals(asset.GetProperty("name").GetString(), name, StringComparison.OrdinalIgnoreCase)) continue;
            var url = new Uri(asset.GetProperty("browser_download_url").GetString() ?? "");
            return IsTrusted(url) ? url : null;
        }
        return null;
    }

    private static async Task<string> DownloadTextAsync(Uri url, CancellationToken stop)
    {
        using HttpResponseMessage response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, stop);
        response.EnsureSuccessStatusCode();
        if (response.RequestMessage?.RequestUri is { } finalUrl && !IsTrusted(finalUrl))
            throw new InvalidOperationException("La descarga se redirigió fuera de GitHub.");
        await using Stream source = await response.Content.ReadAsStreamAsync(stop);
        var buffer = new byte[4096];
        int length = await source.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, stop);
        return System.Text.Encoding.ASCII.GetString(buffer, 0, length);
    }

    internal sealed record UpdatePlan(string StageDirectory, string ManifestHash);

    internal static async Task<UpdatePlan> PrepareAsync(Release release, Action<string> status, CancellationToken stop = default)
    {
        string target = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        string work = Directory.CreateTempSubdirectory("RemotePlayCino-update-").FullName;
        try
        {
            return await DownloadAsync(release, status, stop, target, work);
        }
        finally { Cleanup(work); }
    }

    private static async Task<UpdatePlan> DownloadAsync(Release release, Action<string> status,
        CancellationToken stop, string target, string work)
    {
        string zipPath = Path.Combine(work, release.IsExecutable ? "paquete.exe" : "paquete.zip");

        status("Descargando… 0 %");
        using (HttpResponseMessage response = await Http.GetAsync(release.Package, HttpCompletionOption.ResponseHeadersRead, stop))
        {
            response.EnsureSuccessStatusCode();
            if (response.RequestMessage?.RequestUri is { } finalUrl && !IsTrusted(finalUrl))
                throw new InvalidOperationException("La descarga se redirigió fuera de GitHub.");
            await using Stream source = await response.Content.ReadAsStreamAsync(stop);
            await using FileStream file = File.Create(zipPath);
            var buffer = new byte[128 * 1024];
            long total = 0;
            int read, lastPercent = -1;
            while ((read = await source.ReadAsync(buffer, stop)) > 0)
            {
                total += read;
                if (total > MaxPackageBytes)
                    throw new InvalidOperationException("El paquete es más grande de lo esperado.");
                await file.WriteAsync(buffer.AsMemory(0, read), stop);
                int percent = (int)(total * 100 / release.Size);
                if (percent != lastPercent)
                {
                    lastPercent = percent;
                    status($"Descargando… {Math.Min(percent, 100)} %");
                }
            }
        }

        if (new FileInfo(zipPath).Length != release.Size)
            throw new InvalidDataException("El tamaño descargado no coincide con el anunciado.");
        status("Comprobando la huella…");
        string actual;
        await using (FileStream check = File.OpenRead(zipPath))
            actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(check, stop));
        if (!actual.Equals(release.Sha256, StringComparison.Ordinal))
            throw new InvalidOperationException("La huella del paquete no coincide; se descartó la descarga.");

        VerifySignature(release, actual, UpdateKey.Public);
        status("Descomprimiendo…");
        string unpacked = Path.Combine(work, "nuevo");
        if (release.IsExecutable)
        {
            Directory.CreateDirectory(unpacked);
            File.Move(zipPath, Path.Combine(unpacked, "RemotePlayCino.exe"));
        }
        else ZipFile.ExtractToDirectory(zipPath, unpacked);
        string source2 = unpacked;
        if (!File.Exists(Path.Combine(source2, "RemotePlayCino.exe")))
        {
            string[] inner = Directory.GetDirectories(unpacked);
            if (inner.Length == 1 && File.Exists(Path.Combine(inner[0], "RemotePlayCino.exe")))
                source2 = inner[0];
            else
                throw new InvalidOperationException("El paquete no contiene RemotePlayCino.exe.");
        }

        ValidateExecutable(Path.Combine(source2, "RemotePlayCino.exe"), release.Version);
        stop.ThrowIfCancellationRequested();
        return Stage(source2, target, release.IsExecutable ? actual : null);
    }

    internal static void VerifySignature(Release release, string actual, string key)
    {
        if (key.Length > 0 && !UpdateSignature.IsValid(key, Convert.FromHexString(actual), release.Signature))
            throw new InvalidDataException("La firma del paquete descargado no es válida.");
    }

    private static string Digest(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    internal static UpdatePlan Stage(string source, string target, string? executableHash = null)
    {
        string stage = Path.Combine(target, ".rpc-update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            var files = new List<object>();
            foreach (string path in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(source, path);
                if (relative.Split(Path.DirectorySeparatorChar).Any(part =>
                    part.Equals("Datos", StringComparison.OrdinalIgnoreCase) || part.EndsWith(' ') || part.EndsWith('.') ||
                    part.Contains(':') || part.StartsWith(".rpc-update-", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("Ruta reservada en el paquete.");
                string id = $"{files.Count}.new";
                string staged = Path.Combine(stage, id);
                File.Copy(path, staged);
                string hash = Digest(staged);
                if (executableHash is not null && (!relative.Equals("RemotePlayCino.exe", StringComparison.OrdinalIgnoreCase)
                    || !hash.Equals(executableHash, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("El archivo preparado no coincide con el ejecutable firmado.");
                files.Add(new { Path = relative, Id = id, Hash = hash });
            }
            if (files.Count == 0) throw new InvalidDataException("El paquete está vacío.");
            string manifest = Path.Combine(stage, "manifest.json");
            File.WriteAllText(manifest, JsonSerializer.Serialize(files));
            return new(stage, Digest(manifest));
        }
        catch
        {
            Cleanup(stage);
            throw;
        }
    }

    internal static ProcessStartInfo Worker(UpdatePlan plan, int parentId, bool simulateLaunchFailure = false)
    {
        using var reader = new StreamReader(typeof(Updater).Assembly.GetManifestResourceStream("RemotePlay.ApplyUpdate.ps1")!);
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory,
            ArgumentList = { "-NoProfile", "-NonInteractive", "-Command", reader.ReadToEnd() }
        };
        start.Environment["PSModulePath"] = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\Modules");
        start.Environment["RPC_UPDATE_STAGE"] = plan.StageDirectory;
        start.Environment["RPC_UPDATE_HASH"] = plan.ManifestHash;
        start.Environment["RPC_UPDATE_PARENT"] = parentId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        start.Environment["RPC_UPDATE_TEST_FAILURE"] = simulateLaunchFailure ? "1" : "0";
        return start;
    }

    internal static void Launch(UpdatePlan plan)
    {
        try
        {
            using var worker = Process.Start(Worker(plan, Environment.ProcessId))
                ?? throw new InvalidOperationException("No se pudo iniciar la actualización.");
        }
        catch
        {
            Cleanup(plan.StageDirectory);
            throw;
        }
    }

    internal static void ValidateExecutable(string path, string expectedVersion)
    {
        string actual = FileVersionInfo.GetVersionInfo(path).ProductVersion?.Split('+')[0] ?? "";
        if (!Version.TryParse(actual, out Version? parsed) || !Version.TryParse(expectedVersion, out Version? expected) || parsed != expected)
            throw new InvalidDataException("El ejecutable descargado no corresponde a la versión publicada. No se instaló.");
    }

    private static void Cleanup(string path)
    {
        try { Directory.Delete(path, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.Note($"No se pudo limpiar la carpeta temporal de actualización: {ex.Message}");
        }
    }
}
