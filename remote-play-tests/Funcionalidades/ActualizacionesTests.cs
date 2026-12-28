using System.Text.Json;
using Xunit;

namespace RemotePlay.Tests.Funcionalidades;

public sealed class ActualizacionesTests
{
    private static readonly string Huella = new('a', 64);
    private const string Descarga = "https://github.com/Bernardo-Petrovsky/RemotePlayCino/releases/download/v99.0.0/RemotePlayCino.exe";

    [Fact]
    public async Task Una_actualizacion_sin_firma_respeta_la_clave_configurada()
    {
        if (string.IsNullOrEmpty(UpdateKey.Public))
            Assert.NotNull(await Leer("v99.0.0"));
        else
            await Assert.ThrowsAsync<InvalidOperationException>(() => Leer("v99.0.0"));
    }

    private static Task<Updater.Release?> Leer(string version, string url = Descarga, string? huella = null,
        long bytes = 1000, string archivo = "RemotePlayCino.exe")
    {
        string json = JsonSerializer.Serialize(new
        {
            tag_name = version,
            assets = new[] { new { name = archivo, browser_download_url = url, size = bytes, digest = "sha256:" + (huella ?? Huella) } }
        });
        using var documento = JsonDocument.Parse(json);
        return Updater.ReadReleaseAsync(documento.RootElement.Clone(), CancellationToken.None);
    }

    [Fact]
    public async Task Una_version_nueva_se_ofrece_con_su_huella()
    {
        using var autor = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        var firma = UpdateSignature.Sign(autor, Convert.FromHexString(Huella));
        using var respuesta = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            tag_name = "v99.0.0",
            assets = new object[]
            {
                new { name = "RemotePlayCino.exe", browser_download_url = Descarga, size = 1000, digest = "sha256:" + Huella },
                new { name = "RemotePlayCino.exe.sig", browser_download_url = Descarga + ".sig" }
            }
        }));
        Updater.Release? version = await Updater.ReadReleaseAsync(respuesta.RootElement, CancellationToken.None,
            Convert.ToBase64String(autor.ExportSubjectPublicKeyInfo()), (_, _) => Task.FromResult(firma));

        Assert.NotNull(version);
        Assert.Equal(("99.0.0", Huella, 1000L), (version.Version, version.Sha256, version.Size));
        Assert.True(version.IsExecutable);
    }

    [Fact]
    public async Task La_misma_version_o_una_anterior_no_se_ofrece()
    {
        Assert.Null(await Leer("v" + Updater.Current));
        Assert.Null(await Leer("v0.0.1"));
    }

    [Theory]
    [InlineData("http://github.com/RemotePlayCino.exe")]
    [InlineData("https://github.com.ejemplo.test/RemotePlayCino.exe")]
    [InlineData("https://ejemplo.test/RemotePlayCino.exe")]
    public async Task Una_descarga_fuera_de_GitHub_se_rechaza(string url) =>
        await Assert.ThrowsAsync<InvalidOperationException>(() => Leer("v99.0.0", url));

    [Theory]
    [InlineData("")]
    [InlineData("1234")]
    [InlineData("zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")]
    public async Task Sin_una_huella_valida_no_se_instala(string huella) =>
        await Assert.ThrowsAsync<InvalidOperationException>(() => Leer("v99.0.0", huella: huella));

    [Theory]
    [InlineData(0)]
    [InlineData(800L * 1024 * 1024)]
    public async Task Un_tamano_imposible_se_rechaza(long bytes) =>
        await Assert.ThrowsAsync<InvalidOperationException>(() => Leer("v99.0.0", bytes: bytes));

    [Fact]
    public async Task Una_version_sin_ejecutable_o_sin_numero_se_rechaza()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Leer("v99.0.0", archivo: "notas.txt"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Leer("ultima"));
    }

    [Fact]
    public void Un_ejecutable_de_otra_version_no_se_instala()
    {
        using var carpeta = new CarpetaTemporal();
        string falso = carpeta.Archivo("RemotePlayCino.exe");
        File.WriteAllText(falso, "no es un ejecutable");

        Assert.Throws<InvalidDataException>(() => Updater.ValidateExecutable(falso, "99.0.0"));
    }
}
