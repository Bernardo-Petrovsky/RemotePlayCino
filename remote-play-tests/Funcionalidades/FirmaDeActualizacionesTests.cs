using System.Security.Cryptography;
using System.Text.Json;
using Xunit;

namespace RemotePlay.Tests.Funcionalidades;

public sealed class FirmaDeActualizacionesTests
{
    private const string Clave = "una contraseña larga";
    private const string Origen = "https://github.com/Bernardo-Petrovsky/RemotePlayCino/releases/download/v99.0.0/";
    private static readonly byte[] Huella = SHA256.HashData("programa"u8);

    private static string Publica(ECDsa clave) => Convert.ToBase64String(clave.ExportSubjectPublicKeyInfo());

    private static Task<Updater.Release?> Leer(string clavePublica, string? firma, string direccion = Origen)
    {
        var archivos = new List<object>
        {
            new { name = "RemotePlayCino.exe", browser_download_url = Origen + "RemotePlayCino.exe", size = 1000,
                digest = "sha256:" + Convert.ToHexStringLower(Huella) }
        };
        if (firma is not null)
            archivos.Add(new { name = "RemotePlayCino.exe.sig", browser_download_url = direccion + "RemotePlayCino.exe.sig", size = 96, digest = "" });
        using var documento = JsonDocument.Parse(JsonSerializer.Serialize(new { tag_name = "v99.0.0", assets = archivos }));
        return Updater.ReadReleaseAsync(documento.RootElement.Clone(), CancellationToken.None, clavePublica, (_, _) => Task.FromResult(firma!));
    }

    [Fact]
    public async Task Una_version_firmada_por_el_autor_se_acepta()
    {
        using var autor = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        Assert.NotNull(await Leer(Publica(autor), UpdateSignature.Sign(autor, Huella)));
    }

    [Fact]
    public async Task Sin_firma_se_rechaza()
    {
        using var autor = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Leer(Publica(autor), null));
    }

    [Fact]
    public async Task Una_firma_de_otra_persona_de_otro_archivo_o_danada_se_rechaza()
    {
        using var autor = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var otra = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string otroArchivo = UpdateSignature.Sign(autor, SHA256.HashData("otro"u8));

        foreach (string firma in new[] { UpdateSignature.Sign(otra, Huella), otroArchivo, "no es una firma", "" })
            await Assert.ThrowsAsync<InvalidOperationException>(() => Leer(Publica(autor), firma));
    }

    [Fact]
    public async Task Una_firma_alojada_fuera_de_GitHub_se_rechaza()
    {
        using var autor = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Leer(Publica(autor), UpdateSignature.Sign(autor, Huella), "https://ejemplo.test/"));
    }

    [Fact]
    public async Task Mientras_no_haya_clave_se_sigue_comprobando_solo_la_huella() =>
        Assert.NotNull(await Leer("", null));

    [Fact]
    public void La_clave_creada_firma_un_archivo_que_el_programa_acepta()
    {
        using var carpeta = new CarpetaTemporal();
        (string privada, string fuente, string proyecto) = Preparar(carpeta);
        string ejecutable = carpeta.Archivo("RemotePlayCino.exe");
        File.WriteAllText(ejecutable, "programa");

        ReleaseKey.Create(privada, fuente, proyecto, Clave);
        string publica = File.ReadAllText(fuente).Split('"')[1];
        string firma = File.ReadAllText(ReleaseKey.Sign(privada, ejecutable, Clave, publica));

        Assert.True(UpdateSignature.IsValid(publica, Huella, firma));
        Assert.StartsWith("-----BEGIN ENCRYPTED PRIVATE KEY-----", File.ReadAllText(privada));
        Assert.Throws<InvalidOperationException>(() => ReleaseKey.Sign(privada, ejecutable, "otra contraseña", publica));
    }

    [Fact]
    public void La_clave_no_se_guarda_dentro_del_proyecto_ni_se_reemplaza()
    {
        using var carpeta = new CarpetaTemporal();
        (string privada, string fuente, string proyecto) = Preparar(carpeta);

        Assert.Throws<InvalidOperationException>(() => ReleaseKey.Create(Path.Combine(proyecto, "clave.pem"), fuente, proyecto, Clave));
        Assert.Throws<InvalidOperationException>(() => ReleaseKey.Create(privada, fuente, proyecto, "corta"));
        ReleaseKey.Create(privada, fuente, proyecto, Clave);
        string guardada = File.ReadAllText(privada);
        Assert.Throws<InvalidOperationException>(() => ReleaseKey.Create(privada, fuente, proyecto, Clave));
        Assert.Throws<InvalidOperationException>(() => ReleaseKey.Create(privada + "2", fuente, proyecto, Clave));
        Assert.Equal(guardada, File.ReadAllText(privada));
    }

    private static (string Privada, string Fuente, string Proyecto) Preparar(CarpetaTemporal carpeta)
    {
        string proyecto = carpeta.Archivo("proyecto");
        Directory.CreateDirectory(proyecto);
        string fuente = Path.Combine(proyecto, "UpdateKey.cs");
        File.WriteAllText(fuente, "internal const string Public = \"\";");
        return (carpeta.Archivo("clave.pem"), fuente, proyecto);
    }
}
