using Xunit;

namespace RemotePlay.Tests.Funcionalidades;

public sealed class SubidaDelAnfitrionTests
{
    private static readonly TimeSpan Segundo = TimeSpan.FromSeconds(1);

    private static void Pasar(UploadMeter medidor, int segundos, double mbps, bool alcanza)
    {
        for (int i = 0; i < segundos; i++)
        {
            medidor.Sent((int)(mbps * 1_000_000 / 8));
            if (!alcanza) medidor.Skipped();
            medidor.Sample(Segundo);
        }
    }

    [Fact]
    public void Si_la_subida_alcanza_no_hay_aviso()
    {
        var medidor = new UploadMeter();
        Pasar(medidor, 30, 25, alcanza: true);
        Assert.Null(medidor.ShortfallMbps);
    }

    [Fact]
    public void Un_tropiezo_corto_no_avisa()
    {
        var medidor = new UploadMeter();
        Pasar(medidor, 5, 25, alcanza: true);
        Pasar(medidor, 2, 10, alcanza: false);
        Pasar(medidor, 5, 25, alcanza: true);
        Assert.Null(medidor.ShortfallMbps);
    }

    [Fact]
    public void Si_no_alcanza_dice_cuanto_pasa_de_verdad()
    {
        var medidor = new UploadMeter();
        Pasar(medidor, 5, 12, alcanza: false);
        Assert.Equal(12, medidor.ShortfallMbps!.Value, 1);
    }

    [Fact]
    public void El_aviso_no_parpadea_y_se_quita_tras_diez_segundos_buenos()
    {
        var medidor = new UploadMeter();
        Pasar(medidor, 3, 12, alcanza: false);
        Pasar(medidor, 9, 25, alcanza: true);
        Assert.NotNull(medidor.ShortfallMbps);
        Pasar(medidor, 1, 25, alcanza: true);
        Assert.Null(medidor.ShortfallMbps);
    }

    [Fact]
    public void Al_cambiar_la_calidad_se_vuelve_a_medir()
    {
        var medidor = new UploadMeter();
        Pasar(medidor, 5, 12, alcanza: false);
        medidor.Reset();
        Assert.Null(medidor.ShortfallMbps);
    }

    [Fact]
    public void El_consejo_deja_margen_y_usa_una_opcion_que_existe()
    {
        string texto = UploadMeter.Describe(40, 100, Qualities.BandwidthOptions);
        int sugerido = Qualities.BandwidthOptions.Where(opcion => opcion > 0 && opcion <= 32).Max();

        Assert.Contains("pasan 40 de 100 Mbps", texto);
        Assert.Contains($"en {sugerido} Mbps", texto);
        Assert.Contains("resolución menor", UploadMeter.Describe(1, 25, Qualities.BandwidthOptions));
    }

    [Fact]
    public async Task Un_invitado_con_poca_subida_se_detecta_y_el_otro_no()
    {
        var hub = new SharedVideoHub();
        using var fin = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var perfil = new SharedVideoHub.Profile(new Size(320, 180), 60, 5, 0, 1);
        UploadMeter bueno = new(), malo = new();
        Task Capturar(SharedVideoHub.Feed feed, CancellationToken token) =>
            feed.ReadAsync(new FakeFlvSource(), new byte[] { 70, 76, 86, 1, 1, 0, 0, 0, 9, 0, 0, 0, 0 }, "prueba", token);
        using var rapida = new Red(0);
        using var lenta = new Red(200);
        Task[] envios =
        [
            hub.TrySendAsync(perfil, rapida, _ => { }, Capturar, fin.Token, upload: bueno),
            hub.TrySendAsync(perfil, lenta, _ => { }, Capturar, fin.Token, upload: malo)
        ];
        try
        {
            while (malo.ShortfallMbps is null)
            {
                await Task.Delay(250, fin.Token);
                bueno.Sample(TimeSpan.FromMilliseconds(250));
                malo.Sample(TimeSpan.FromMilliseconds(250));
            }
            Assert.Null(bueno.ShortfallMbps);
        }
        finally
        {
            await fin.CancelAsync();
            await Task.WhenAll(envios).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        }
    }

    private sealed class Red(int esperaMs) : MemoryStream
    {
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> datos, CancellationToken fin = default)
        {
            if (esperaMs > 0) await Task.Delay(esperaMs, fin);
        }
    }
}
