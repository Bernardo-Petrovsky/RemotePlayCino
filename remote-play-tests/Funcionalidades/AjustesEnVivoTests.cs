using Xunit;

namespace RemotePlay.Tests.Funcionalidades;

public sealed class AjustesEnVivoTests
{
    [Fact]
    public void Cambiar_el_video_no_reinicia_el_audio()
    {
        var ajustes = new LiveHostSettings(new HostOptions(Audio: true, Input: false, MaxFps: 60));
        LiveHostSettings.State antes = ajustes.Current;

        ajustes.Apply(new HostOptions(Audio: true, Input: false, MaxFps: 30));

        Assert.True(antes.VideoChanged.IsCompleted);
        Assert.False(antes.AudioChanged.IsCompleted);
        Assert.False(ajustes.Current.VideoChanged.IsCompleted);
        Assert.Equal(30, ajustes.Current.Options.MaxFps);
    }

    [Fact]
    public void Silenciar_no_reinicia_el_video()
    {
        var ajustes = new LiveHostSettings(new HostOptions(Audio: true, Input: false));
        LiveHostSettings.State antes = ajustes.Current;

        ajustes.Apply(new HostOptions(Audio: false, Input: false));

        Assert.True(antes.AudioChanged.IsCompleted);
        Assert.False(antes.VideoChanged.IsCompleted);
    }

    [Fact]
    public void Desactivar_el_control_quita_teclado_y_mouse_pero_no_el_mando()
    {
        using var sesion = new CancellationTokenSource();
        var ajustes = new LiveHostSettings(new HostOptions(Audio: false, Input: true));
        var conectado = new GuestSession("Ana", "", GuestDevices.Pad, true, true, sesion);
        var retirado = new GuestSession("Luis", "", GuestDevices.Pad, true, true, sesion);
        ajustes.Register(conectado);
        ajustes.Register(retirado);
        Assert.Equal(GuestDevices.Pad | GuestDevices.Desktop, conectado.Permissions);
        ajustes.Unregister(retirado);

        ajustes.Apply(new HostOptions(Audio: false, Input: false));

        Assert.Equal(GuestDevices.Pad, conectado.Permissions);
        Assert.Equal(GuestDevices.Pad | GuestDevices.Desktop, retirado.Permissions);
    }

    [Fact]
    public void Quien_reanuda_no_recupera_un_control_que_el_anfitrion_desactivo()
    {
        using var sesion = new CancellationTokenSource();
        var ajustes = new LiveHostSettings(new HostOptions(Audio: false, Input: false));
        var invitado = new GuestSession("Ana", "", GuestDevices.Pad | GuestDevices.Desktop, true, true, sesion);

        ajustes.Register(invitado, preservePermissions: true);

        Assert.Equal(GuestDevices.Pad, invitado.Permissions);
    }
}
