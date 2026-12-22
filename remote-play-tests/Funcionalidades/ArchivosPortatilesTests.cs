using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace RemotePlay.Tests.Funcionalidades;

public sealed class ArchivosPortatilesTests
{
    private static readonly string[] Nombres =
        ["msquic.dll", "SDL3.dll", "SDL3-LICENSE.txt", "Wired-Pro2-LICENSE.txt", "ffmpeg/ffmpeg.exe", "ffmpeg/LICENSE", "ffmpeg/README.txt"];

    private static MemoryStream Paquete(string? alterado = null, string? renombrado = null, string? nombreNuevo = null)
    {
        var salida = new MemoryStream();
        using (var zip = new ZipArchive(salida, ZipArchiveMode.Create, leaveOpen: true))
        {
            var manifiesto = new List<object>();
            foreach (string original in Nombres)
            {
                string nombre = original == renombrado ? nombreNuevo! : original;
                byte[] contenido = Encoding.UTF8.GetBytes("contenido de " + original);
                manifiesto.Add(new { Name = nombre, Size = contenido.Length, Sha256 = Convert.ToHexString(SHA256.HashData(contenido)) });
                if (original == alterado) contenido[0] ^= 1;
                using Stream entrada = zip.CreateEntry(nombre).Open();
                entrada.Write(contenido);
            }
            using Stream datos = zip.CreateEntry("manifest.json").Open();
            JsonSerializer.Serialize(datos, manifiesto);
        }
        salida.Position = 0;
        return salida;
    }

    [Fact]
    public void La_primera_apertura_prepara_todos_los_archivos()
    {
        using var carpeta = new CarpetaTemporal();
        using MemoryStream paquete = Paquete();

        PortableFiles.Extract(paquete, carpeta.Ruta);

        foreach (string nombre in Nombres)
            Assert.Equal("contenido de " + nombre, File.ReadAllText(carpeta.Archivo(nombre)));
        Assert.Equal(Nombres.Length, Directory.GetFiles(carpeta.Ruta, "*", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public void Un_archivo_viejo_se_reemplaza_y_Datos_se_conserva()
    {
        using var carpeta = new CarpetaTemporal();
        Directory.CreateDirectory(carpeta.Archivo("Datos"));
        File.WriteAllText(carpeta.Archivo("Datos/settings.json"), "mis preferencias");
        File.WriteAllText(carpeta.Archivo("msquic.dll"), "versión vulnerable");
        using MemoryStream paquete = Paquete();

        PortableFiles.Extract(paquete, carpeta.Ruta);

        Assert.Equal("contenido de msquic.dll", File.ReadAllText(carpeta.Archivo("msquic.dll")));
        Assert.Equal("mis preferencias", File.ReadAllText(carpeta.Archivo("Datos/settings.json")));
    }

    [Fact]
    public void Un_archivo_alterado_no_llega_a_la_carpeta()
    {
        using var carpeta = new CarpetaTemporal();
        using MemoryStream paquete = Paquete(alterado: "msquic.dll");

        Assert.Throws<InvalidDataException>(() => PortableFiles.Extract(paquete, carpeta.Ruta));

        Assert.Empty(Directory.GetFiles(carpeta.Ruta, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("../fuera.dll")]
    [InlineData("desconocido.dll")]
    public void Un_archivo_que_no_esta_en_la_lista_se_rechaza(string nombre)
    {
        using var carpeta = new CarpetaTemporal();
        using MemoryStream paquete = Paquete(renombrado: "msquic.dll", nombreNuevo: nombre);

        Assert.Throws<InvalidDataException>(() => PortableFiles.Extract(paquete, carpeta.Ruta));
        Assert.False(File.Exists(carpeta.Archivo(nombre)));
    }
}
