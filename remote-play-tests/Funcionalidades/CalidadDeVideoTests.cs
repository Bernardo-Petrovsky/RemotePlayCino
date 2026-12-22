using Xunit;

namespace RemotePlay.Tests.Funcionalidades;

public sealed class CalidadDeVideoTests
{
    [Fact]
    public void Cada_calidad_del_menu_llega_igual_al_anfitrion()
    {
        for (int resolucion = 0; resolucion < Qualities.Resolutions.Length; resolucion++)
            for (int fps = 0; fps < Qualities.FpsOptions.Length; fps++)
            {
                VideoQuality calidad = Qualities.Decode(Qualities.Encode(resolucion, fps));
                Assert.Equal((Qualities.Resolutions[resolucion].Width, Qualities.Resolutions[resolucion].Height, Qualities.FpsOptions[fps]),
                    (calidad.Width, calidad.Height, calidad.Fps));
            }
    }

    [Theory]
    [InlineData(255)]
    [InlineData(15)]
    public void Una_calidad_desconocida_usa_720p_a_60(int codigo)
    {
        VideoQuality calidad = Qualities.Decode(codigo);

        Assert.Equal((1280, 720, 60), (calidad.Width, calidad.Height, calidad.Fps));
    }

    [Fact]
    public void El_anfitrion_puede_bajar_fps_y_ancho_de_banda_pero_no_subirlos()
    {
        VideoQuality pedida = Qualities.Decode(Qualities.Encode(1, 1));

        VideoQuality limitada = Qualities.Limit(pedida, bandwidthMbps: 10, maxFps: 30);
        VideoQuality holgada = Qualities.Limit(pedida, bandwidthMbps: 100, maxFps: 120);

        Assert.Equal((30, 10), (limitada.Fps, limitada.Mbps));
        Assert.Equal(pedida, holgada);
    }

    [Fact]
    public void El_limite_de_1440p_se_activa_con_cuatro_invitados()
    {
        var limite = new LocalVideoLimit();
        for (int i = 0; i < 3; i++) limite.Join();
        (bool limitado, Task cambio) = limite.Snapshot();
        Assert.False(limitado);

        limite.Join();
        Assert.True(cambio.IsCompleted);
        Assert.True(limite.Snapshot().Limited);

        limite.Leave();
        Assert.False(limite.Snapshot().Limited);
    }

    [Fact]
    public void Tras_tres_fallos_seguidos_se_deja_de_reintentar_y_un_minuto_estable_lo_restablece()
    {
        var intentos = new VideoRecoveryBudget();
        for (int i = 0; i < 3; i++) Assert.True(intentos.TryRecover(TimeSpan.FromSeconds(5)));

        Assert.False(intentos.TryRecover(TimeSpan.FromSeconds(5)));
        Assert.True(intentos.TryRecover(TimeSpan.FromMinutes(1)));
    }
}
