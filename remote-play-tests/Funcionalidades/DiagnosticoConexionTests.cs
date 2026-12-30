using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using Xunit;

namespace RemotePlay.Tests.Funcionalidades;

public sealed class DiagnosticoConexionTests
{
    [Fact]
    public void Silencio_de_entrada_separa_las_pausas_anteriores_del_corte()
    {
        var stats = new InputGapStats();
        stats.Report(TimeSpan.FromMilliseconds(400));
        stats.Report(TimeSpan.FromMilliseconds(820));
        stats.Report(TimeSpan.FromMilliseconds(650));
        string summary = stats.Summary(3, TimeSpan.FromSeconds(25));
        Assert.Contains("paquetes=3", summary);
        Assert.Contains("pausas=2", summary);
        Assert.Contains("max_previo_ms=820", summary);
        Assert.Contains("silencio_ms=25000", summary);
    }

    [Fact]
    public void Cambio_dhcp_no_afirma_que_el_router_este_mal()
    {
        var current = IPAddress.Parse("192.168.1.24");
        Assert.Empty(NetworkCheck.AddressWarning(null, current, 48123, true));
        Assert.Empty(NetworkCheck.AddressWarning(current.ToString(), current, 48123, true));
        var warning = NetworkCheck.AddressWarning("192.168.1.15", current, 48123, true);
        Assert.Contains("48123", warning);
        Assert.Contains("192.168.1.24", warning);
        Assert.Contains("reinicia", NetworkCheck.AddressWarning(null, current, 48123, false));
        Assert.Contains("equipo", NetworkCheck.AddressWarning(null, IPAddress.Loopback, 48123, true));
    }

    [Theory]
    [InlineData("100.64.0.1", true)]
    [InlineData("100.127.255.254", true)]
    [InlineData("100.128.0.1", false)]
    [InlineData("10.1.2.3", true)]
    [InlineData("::ffff:192.168.1.2", true)]
    [InlineData("172.32.1.1", false)]
    public void Reconoce_red_privada_o_compartida(string ip, bool expected) =>
        Assert.Equal(expected, NetworkCheck.NonPublic(IPAddress.Parse(ip)));

    [Fact]
    public void Diagnostico_sin_datos_privados_y_sin_reintentar_rechazos()
    {
        const string secret = "texto-confidencial";
        var timeout = new TimeoutException(secret);
        Assert.DoesNotContain(secret, ConnectionHealth.Category(timeout));
        Assert.True(ConnectionHealth.RetryInitial(timeout, ConnectionStage.Connecting, 0));
        Assert.False(ConnectionHealth.RetryInitial(timeout, ConnectionStage.Connecting, 2));
        Assert.False(ConnectionHealth.RetryInitial(timeout, ConnectionStage.AwaitingApproval, 0));
        Assert.False(ConnectionHealth.RetryInitial(new AuthenticationException(secret), ConnectionStage.Connecting, 0));
        Assert.False(ConnectionHealth.RetryInitial(new GuestAccessRejectedException(secret), ConnectionStage.Connecting, 0));
        Assert.True(ConnectionHealth.RetryInitial(new SocketException((int)SocketError.NetworkUnreachable), ConnectionStage.Connecting, 0));
    }
}
