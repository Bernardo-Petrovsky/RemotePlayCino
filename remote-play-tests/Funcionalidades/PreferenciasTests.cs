using Xunit;

namespace RemotePlay.Tests.Funcionalidades;

public sealed class PreferenciasTests
{
    [Fact]
    public void Las_preferencias_guardadas_se_recuperan_iguales()
    {
        using var carpeta = new CarpetaTemporal();
        string ruta = Path.Combine(carpeta.Ruta, "Datos", "settings.json");
        var preferencias = new AppSettings { ClientName = "Ñandú", HostPort = 50123, ClientVolume = 35, ClientMuted = true, HostApprove = false };

        preferencias.Save(ruta);

        Assert.Equal(preferencias, AppSettings.Load(ruta));
        Assert.Equal([ruta], Directory.GetFiles(Path.GetDirectoryName(ruta)!));
    }

    [Fact]
    public void Un_archivo_ausente_o_danado_no_impide_abrir_la_aplicacion()
    {
        using var carpeta = new CarpetaTemporal();
        string danado = carpeta.Archivo("settings.json");
        File.WriteAllText(danado, "{\"ClientName\":");

        Assert.Null(AppSettings.Load(danado));
        Assert.Null(AppSettings.Load(carpeta.Archivo("no-existe.json")));
    }

    [Fact]
    public void Una_version_antigua_conserva_los_valores_seguros_por_defecto()
    {
        using var carpeta = new CarpetaTemporal();
        string antiguo = carpeta.Archivo("settings.json");
        File.WriteAllText(antiguo, "{\"ClientName\":\"Ana\"}");

        AppSettings leido = AppSettings.Load(antiguo)!;

        Assert.Equal("Ana", leido.ClientName);
        Assert.True(leido.HostApprove);
        Assert.False(leido.HostInput);
        Assert.Equal(100, leido.ClientVolume);
    }

    [Fact]
    public void El_perfil_antiguo_se_importa_una_sola_vez_sin_pisar_el_nuevo()
    {
        using var carpeta = new CarpetaTemporal();
        string antiguo = Directory.CreateDirectory(carpeta.Archivo("antiguo")).FullName;
        string datos = carpeta.Archivo("Datos");
        File.WriteAllText(Path.Combine(antiguo, "settings.json"), "antiguo");
        File.WriteAllText(Path.Combine(antiguo, "estilo.txt"), "Grafito");
        Directory.CreateDirectory(datos);
        File.WriteAllText(Path.Combine(datos, "settings.json"), "actual");

        AppStorage.ImportOnce(datos, antiguo);
        File.Delete(Path.Combine(datos, "estilo.txt"));
        AppStorage.ImportOnce(datos, antiguo);

        Assert.Equal("actual", File.ReadAllText(Path.Combine(datos, "settings.json")));
        Assert.False(File.Exists(Path.Combine(datos, "estilo.txt")));
        Assert.Equal("antiguo", File.ReadAllText(Path.Combine(antiguo, "settings.json")));
    }
}
