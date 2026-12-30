using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using Xunit;

namespace RemotePlay.Tests.Funcionalidades;

public sealed class ErroresYReconexionTests
{
    [Fact]
    public void Cada_fallo_dice_su_causa_al_invitado()
    {
        static string Mensaje(Exception error, object etapa) => ConnectionHealth.Message(error, (ConnectionStage)etapa, 48123);

        Assert.Contains("no responde", Mensaje(new TimeoutException(), ConnectionStage.Connecting));
        Assert.Contains("El código no es la causa", Mensaje(new TimeoutException(), ConnectionStage.Connecting));
        Assert.Contains("código no coincide", Mensaje(new AuthenticationException(), ConnectionStage.Connecting));
        Assert.Contains("misma versión", Mensaje(new SecureHandshakeException("", new AuthenticationException()), ConnectionStage.Connecting));
        Assert.Contains("nadie comparte", Mensaje(new SocketException((int)SocketError.ConnectionRefused), ConnectionStage.Connecting));
        Assert.Equal("motivo", Mensaje(new GuestAccessRejectedException("motivo"), ConnectionStage.AwaitingApproval));
        Assert.Equal("video", Mensaje(new TimeoutException("video"), ConnectionStage.StartingVideo));
        string local = ConnectionHealth.Message(new TimeoutException(), ConnectionStage.Connecting, 48123, IPAddress.Parse("192.168.1.20"));
        Assert.Contains("IP para Internet", local);
        Assert.DoesNotContain("IP para Internet", ConnectionHealth.Message(new TimeoutException(), ConnectionStage.Connecting, 48123, IPAddress.Parse("203.0.113.5")));
    }

    [Fact]
    public void Las_causas_no_se_confunden_entre_si()
    {
        Assert.Equal("rechazada", ConnectionHealth.Category(new GuestAccessRejectedException("")));
        Assert.Equal("expulsada", ConnectionHealth.Category(new GuestAccessRejectedException("", kicked: true)));
        Assert.Equal("sesion_llena", ConnectionHealth.Category(new HostFullException("")));
        Assert.Equal("codigo_incorrecto", ConnectionHealth.Category(new AuthenticationException()));
        Assert.Equal("negociacion_segura", ConnectionHealth.Category(new SecureHandshakeException("", new AuthenticationException())));
        Assert.Equal("nombre_no_encontrado", ConnectionHealth.Category(new SocketException((int)SocketError.HostNotFound)));
    }

    [Fact]
    public async Task Volver_con_el_pase_cierra_la_conexion_muerta_y_conserva_los_permisos()
    {
        using var sesion = new CancellationTokenSource();
        var reanudacion = new GuestResumption();
        var antigua = new GuestSession("Ana", "", GuestDevices.Pad, true, true, sesion);
        byte[] pase = GuestResumption.Issue();
        reanudacion.Track(pase, antigua);
        using var alCerrar = sesion.Token.Register(() =>
        {
            reanudacion.Remember(pase, antigua);
            reanudacion.Ended(pase);
        });

        Assert.Equal(GuestDevices.Pad, await reanudacion.ReclaimAsync(pase, default));
        Assert.True(sesion.IsCancellationRequested);
        Assert.False(antigua.WasKicked);
        Assert.Null(await reanudacion.ReclaimAsync(pase, default));
    }

    [Fact]
    public async Task Un_pase_desconocido_no_cierra_a_nadie()
    {
        using var sesion = new CancellationTokenSource();
        var reanudacion = new GuestResumption();
        reanudacion.Track(GuestResumption.Issue(), new GuestSession("Ana", "", GuestDevices.Pad, true, true, sesion));

        Assert.Null(await reanudacion.ReclaimAsync(GuestResumption.Issue(), default));
        Assert.Null(await reanudacion.ReclaimAsync(new byte[GuestResumption.TicketSize], default));
        Assert.False(sesion.IsCancellationRequested);
    }
}
