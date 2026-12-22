using System.Text.Json;
using NAudio.Wave;
using Xunit;

namespace RemotePlay.Tests.Funcionalidades;

public sealed class SonidoYDiagnosticoTests
{
    [Fact]
    public void Una_muestra_partida_entre_dos_paquetes_suena_completa()
    {
        var sonido = new PcmPlaybackBuffer(new WaveFormat(48000, 16, 2));
        sonido.AddSamples([1, 2, 3], 0, 3);
        Assert.Equal(0, sonido.BufferedBytes);
        sonido.AddSamples([4, 5, 6, 7, 8], 0, 5);

        var salida = new byte[12];
        sonido.Read(salida, 0, salida.Length);

        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 0, 0, 0, 0 }, salida);
    }

    [Fact]
    public void Tras_un_corte_de_red_se_oye_lo_mas_reciente_sin_acumular_retraso()
    {
        // 1000 muestras/s mono: 2 bytes por milisegundo.
        var sonido = new PcmPlaybackBuffer(new WaveFormat(1000, 16, 1), capacityMilliseconds: 10, recoveryMilliseconds: 2);
        byte[] rafaga = Enumerable.Range(0, 40).Select(x => (byte)x).ToArray();

        sonido.AddSamples(rafaga, 0, rafaga.Length);
        var salida = new byte[4];
        Assert.Equal(4, sonido.BufferedBytes);
        sonido.Read(salida, 0, 4);

        Assert.Equal(new byte[] { 36, 37, 38, 39 }, salida);
    }

    [Fact]
    public void El_diagnostico_exportado_solo_lleva_medidas_y_limita_el_historial()
    {
        var historial = new DiagnosticHistory();
        for (int i = 0; i < DiagnosticHistory.Capacity + 5; i++)
            historial.Add(new PerformanceMetrics.Sample(i, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, null, null, null));

        using JsonDocument informe = JsonDocument.Parse(historial.Export(new Version(1, 2, 3)));
        JsonElement muestras = informe.RootElement.GetProperty("Samples");

        Assert.Equal(["Schema", "AppVersion", "Samples"], informe.RootElement.EnumerateObject().Select(x => x.Name));
        Assert.Equal(DiagnosticHistory.Capacity, muestras.GetArrayLength());
        Assert.Equal(5, muestras[0].GetProperty("WindowMs").GetInt32());
        Assert.All(muestras[0].EnumerateObject(), x => Assert.NotEqual(JsonValueKind.String, x.Value.ValueKind));
    }
}
