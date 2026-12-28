using Xunit;

namespace RemotePlay.Tests.Funcionalidades;

public sealed class RecuperacionEstableTests
{
    [Fact]
    public void El_exe_preparado_debe_coincidir_con_el_paquete_verificado()
    {
        using var folder = new CarpetaTemporal();
        string target = Directory.CreateDirectory(folder.Archivo("actual")).FullName;
        string source = Directory.CreateDirectory(folder.Archivo("nuevo")).FullName;
        File.WriteAllText(Path.Combine(source, "RemotePlayCino.exe"), "sustituido");
        Assert.Throws<InvalidDataException>(() => Updater.Stage(source, target, new string('f', 64)));
        Assert.Empty(Directory.GetFileSystemEntries(target));
    }

    [Fact]
    public void La_firma_debe_corresponder_a_los_bytes_descargados()
    {
        using var signer = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        string key = Convert.ToBase64String(signer.ExportSubjectPublicKeyInfo());
        string digest = new('a', 64);
        var release = new Updater.Release("1.0", new Uri("https://example.invalid/app.exe"), digest, 1,
            UpdateSignature.Sign(signer, Convert.FromHexString(digest)));
        Updater.VerifySignature(release, digest, key);
        Assert.Throws<InvalidDataException>(() => Updater.VerifySignature(release, new string('b', 64), key));
        Assert.Throws<InvalidDataException>(() => Updater.VerifySignature(release with { Signature = null }, digest, key));
    }

    [Theory]
    [InlineData("0.new")]
    [InlineData("manifest.json")]
    public void Una_alteracion_tras_descargar_no_se_instala(string name)
    {
        using var folder = new CarpetaTemporal();
        string target = Directory.CreateDirectory(folder.Archivo("actual")).FullName;
        string source = Directory.CreateDirectory(folder.Archivo("nuevo")).FullName;
        string exe = Path.Combine(target, "RemotePlayCino.exe");
        File.WriteAllText(exe, "anterior");
        File.WriteAllText(Path.Combine(source, "RemotePlayCino.exe"), "nuevo");
        var plan = Updater.Stage(source, target);
        File.AppendAllText(Path.Combine(plan.StageDirectory, name), "alterado");
        using var worker = System.Diagnostics.Process.Start(Updater.Worker(plan, 0))!;
        Assert.True(worker.WaitForExit(15000));
        Assert.Equal(1, worker.ExitCode);
        Assert.Equal("anterior", File.ReadAllText(exe));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Al_instalar_o_revertir_se_conservan_los_datos(bool failure)
    {
        using var folder = new CarpetaTemporal();
        string target = Directory.CreateDirectory(folder.Archivo("actual & prueba")).FullName;
        string source = Directory.CreateDirectory(folder.Archivo("nuevo")).FullName;
        string exe = Path.Combine(target, "RemotePlayCino.exe");
        string data = Path.Combine(Directory.CreateDirectory(Path.Combine(target, "Datos")).FullName, "perfil");
        File.WriteAllText(data, "perfil original");
        File.WriteAllText(exe, "anterior");
        File.WriteAllText(Path.Combine(source, "RemotePlayCino.exe"), "nuevo");
        File.WriteAllText(Path.Combine(source, "extra.dll"), "prueba");
        var plan = Updater.Stage(source, target);
        var start = Updater.Worker(plan, 0, simulateLaunchFailure: failure);
        start.RedirectStandardError = true;
        using var worker = System.Diagnostics.Process.Start(start)!;
        Assert.True(worker.WaitForExit(15000));
        string diagnostic = worker.StandardError.ReadToEnd();
        Assert.True(worker.ExitCode == (failure ? 1 : 0), diagnostic);
        if (failure) Assert.Contains("Simulated failure", diagnostic);
        Assert.Equal(failure ? "anterior" : "nuevo", File.ReadAllText(exe));
        Assert.Equal("perfil original", File.ReadAllText(data));
        Assert.Equal(!failure, File.Exists(Path.Combine(target, "extra.dll")));
        Assert.False(Directory.Exists(plan.StageDirectory));
    }

    [Fact]
    public void El_paquete_no_puede_sobrescribir_datos()
    {
        using var folder = new CarpetaTemporal();
        string target = Directory.CreateDirectory(folder.Archivo("actual")).FullName;
        string source = Directory.CreateDirectory(folder.Archivo("nuevo")).FullName;
        File.WriteAllText(Path.Combine(source, "RemotePlayCino.exe"), "nuevo");
        Directory.CreateDirectory(Path.Combine(source, "Datos"));
        File.WriteAllText(Path.Combine(source, "Datos", "perfil"), "no instalar");
        Assert.Throws<InvalidDataException>(() => Updater.Stage(source, target));
    }

    [Fact]
    public void Una_caida_de_treinta_segundos_deja_margen_para_reconectar()
    {
        double total = Enumerable.Range(1, RecoveryPolicy.Limit).Sum(n => RecoveryPolicy.Delay(n).TotalSeconds);
        Assert.InRange(total, 35, 60);
        Assert.Throws<ArgumentOutOfRangeException>(() => RecoveryPolicy.Delay(0));
        Assert.True(RecoveryPolicy.CanRetry(true, false, false, 0));
        Assert.False(RecoveryPolicy.CanRetry(false, false, false, 1));
        Assert.False(RecoveryPolicy.CanRetry(true, true, false, 1));
        Assert.False(RecoveryPolicy.CanRetry(true, false, true, 1));
        Assert.False(RecoveryPolicy.CanRetry(true, false, false, RecoveryPolicy.Limit));
    }

    [Fact]
    public void El_diagnostico_no_copia_datos_del_invitado()
    {
        var description = RecoveryPolicy.Describe(new IOException("clave privada"), 1250);
        Assert.Contains("IOException", description);
        Assert.Contains("1250", description);
        Assert.DoesNotContain("privada", description);
    }

    [Fact]
    public void Un_fotograma_congelado_no_restablece_los_intentos()
    {
        var video = new RecoveryPolicy();
        video.Frame(100);
        Assert.False(video.Stable);
        video.Frame(6100);
        Assert.False(video.Stable);
        for (int ms = 6200; ms <= 11100; ms += 100) video.Frame(ms);
        Assert.True(video.Stable);
    }
}
