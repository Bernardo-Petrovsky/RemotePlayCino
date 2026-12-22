using System.Text;
using Xunit;

namespace RemotePlay.Tests.Funcionalidades;

public sealed class InvitadosTests
{
    private const GuestDevices Todo = GuestDevices.Pad | GuestDevices.Desktop;

    private static GuestSession Invitado(CancellationTokenSource sesion, GuestDevices permisos = Todo) =>
        new("Ana", "127.0.0.1:50000", permisos, requestedInput: true, managed: true, sesion);

    [Fact]
    public void Quitar_un_permiso_suelta_solo_ese_dispositivo()
    {
        using var sesion = new CancellationTokenSource();
        GuestSession invitado = Invitado(sesion);
        var soltados = new List<GuestDevices>();
        invitado.Revoked = soltados.Add;

        invitado.SetPermission(GuestDevices.Keyboard, false);
        invitado.SetPermission(GuestDevices.Keyboard, false);

        Assert.Equal([GuestDevices.Keyboard], soltados);
        Assert.Equal(GuestDevices.Pad | GuestDevices.Mouse, invitado.Permissions);
    }

    [Fact]
    public async Task Expulsar_quita_todo_cierra_la_sesion_y_no_se_puede_deshacer()
    {
        using var sesion = new CancellationTokenSource();
        GuestSession invitado = Invitado(sesion);
        GuestDevices soltado = GuestDevices.None;
        invitado.Revoked = dispositivos => soltado = dispositivos;

        await invitado.KickAsync();
        invitado.SetPermission(Todo, true);

        Assert.True(invitado.WasKicked);
        Assert.True(sesion.IsCancellationRequested);
        Assert.Equal(Todo, soltado);
        Assert.Equal(GuestDevices.None, invitado.Permissions);
    }

    [Fact]
    public void El_mouse_del_anfitrion_tiene_prioridad_y_el_teclado_sigue()
    {
        using var sesion = new CancellationTokenSource();
        long ahora = 0;
        var prioridad = new HostMousePriority(() => ahora);
        var invitado = new GuestSession("Ana", "", Todo, true, true, sesion, mousePriority: prioridad);

        prioridad.PhysicalActivity(0);
        Assert.Equal(GuestDevices.Keyboard, invitado.EffectiveDesktopPermissions);

        ahora = HostMousePriority.GraceMilliseconds;
        Assert.Equal(GuestDevices.Desktop, invitado.EffectiveDesktopPermissions);
    }

    [Fact]
    public void Un_corte_permite_volver_una_vez_con_los_mismos_permisos()
    {
        using var sesion = new CancellationTokenSource();
        var reanudacion = new GuestResumption();
        byte[] pase = GuestResumption.Issue();
        reanudacion.Remember(pase, Invitado(sesion, GuestDevices.Pad));

        Assert.Null(reanudacion.Take(GuestResumption.Issue()));
        Assert.Equal(GuestDevices.Pad, reanudacion.Take(pase));
        Assert.Null(reanudacion.Take(pase));
    }

    [Fact]
    public async Task Un_invitado_expulsado_no_puede_reanudar()
    {
        using var sesion = new CancellationTokenSource();
        var reanudacion = new GuestResumption();
        GuestSession invitado = Invitado(sesion);
        byte[] pase = GuestResumption.Issue();
        await invitado.KickAsync();

        reanudacion.Remember(pase, invitado);

        Assert.Null(reanudacion.Take(pase));
    }

    [Theory]
    [InlineData("  Ana\r\n ", "Ana")]
    [InlineData("A\u202Ena", "Ana")]
    [InlineData(null, "")]
    public void El_nombre_no_puede_llevar_caracteres_ocultos(string? recibido, string esperado) =>
        Assert.Equal(esperado, GuestSession.CleanName(recibido));

    [Fact]
    public void Un_nombre_largo_se_corta_sin_partir_una_letra()
    {
        byte[] nombre = GuestSession.EncodeName("a" + new string('ñ', 100));

        Assert.Equal(95, nombre.Length);
        Assert.Equal("a" + new string('ñ', 47), Encoding.UTF8.GetString(nombre));
    }

    [Theory]
    [InlineData(59.9, 12.3)]
    [InlineData(120, null)]
    public void El_rendimiento_del_invitado_llega_igual_al_anfitrion(double fps, double? latencia)
    {
        GuestPerformance recibido = GuestPerformance.Decode(new GuestPerformance(fps, latencia, 0).Encode())!;

        Assert.Equal((fps, latencia), (recibido.Fps, recibido.RttMs));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1234)]
    [InlineData(long.MinValue)]
    public void Un_dato_de_rendimiento_invalido_se_ignora(long dato) => Assert.Null(GuestPerformance.Decode(dato));
}
