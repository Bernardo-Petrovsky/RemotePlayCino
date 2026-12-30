using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Xunit;

namespace RemotePlay.Tests.Funcionalidades;

public sealed class ComprobarConexionTests
{
    private static readonly IPAddress Actual = IPAddress.Parse("192.168.1.24");
    private static readonly IPAddress Anterior = IPAddress.Parse("192.168.1.15");
    private static readonly IPAddress Publica = IPAddress.Parse("203.0.113.7");
    private static readonly Uri Router = new("http://192.168.1.1:5000/desc.xml");

    [Fact]
    public void El_contador_quic_no_prueba_que_el_router_o_el_cliente_sean_la_causa()
    {
        var empty = NetworkCheck.Evaluate(Correcto() with { Incoming = default });
        Assert.DoesNotContain("el corte está antes", empty.Single(x => x.Code == "no_llega_nadie").Text);
        var failed = NetworkCheck.Evaluate(Correcto() with { Incoming = new(1, 0, 1) });
        Assert.DoesNotContain("el camino hasta este PC funciona", failed.Single(x => x.Code == "llegan_de_internet").Text);
    }

    [Fact]
    public void Una_regla_para_otra_aplicacion_empaquetada_no_permite_el_portable()
    {
        var packaged = new FirewallProbe.Rule(true, null, null, 7, "*", null, "package-id");
        Assert.Equal(FirewallVerdict.NoRule, FirewallProbe.Judge([packaged], 4, "app.exe", 48123));
        var own = new FirewallProbe.Rule(true, "app.exe", "48123", 4, "*", null);
        Assert.Equal(FirewallVerdict.Allowed, FirewallProbe.Judge([packaged with { Allow = false }, own], 4, "app.exe", 48123));
    }

    private static NetworkFacts Correcto() => new(Actual, 48123, true, true, FirewallVerdict.Allowed,
        new(Publica, MappingState.Found, new(Actual, 48123, true)), Publica, new(2, 0, 0));

    private static string[] Codigos(NetworkFacts datos, CheckLevel minimo) =>
        [.. NetworkCheck.Evaluate(datos).Where(linea => linea.Level >= minimo).Select(linea => linea.Code)];

    [Fact]
    public void Con_todo_bien_no_hay_avisos() => Assert.Empty(Codigos(Correcto(), CheckLevel.Info));

    [Fact]
    public void Una_regla_del_router_hacia_la_ip_antigua_se_explica()
    {
        var datos = Correcto() with { Router = new(Publica, MappingState.Found, new(Anterior, 48123, true)), Incoming = default };
        CheckLine fallo = Assert.Single(NetworkCheck.Evaluate(datos), linea => linea.Level == CheckLevel.Error);
        Assert.Equal("router_otra_ip", fallo.Code);
        Assert.Contains(Anterior.ToString(), fallo.Text);
        Assert.Contains(Actual.ToString(), fallo.Text);
    }

    [Fact]
    public void Cada_fallo_tiene_su_aviso()
    {
        NetworkFacts bien = Correcto();
        Assert.Contains("cgnat_o_doble_nat", Codigos(bien with { Router = bien.Router! with { Wan = IPAddress.Parse("100.70.1.1") } }, CheckLevel.Error));
        Assert.Contains("ip_publica_distinta", Codigos(bien with { Public = IPAddress.Parse("198.51.100.9") }, CheckLevel.Warning));
        Assert.Contains("router_sin_regla", Codigos(bien with { Router = new(Publica, MappingState.None, null) }, CheckLevel.Warning));
        Assert.Contains("router_sin_respuesta", Codigos(bien with { Router = null }, CheckLevel.Info));
        Assert.Contains("router_regla_apagada", Codigos(bien with { Router = new(Publica, MappingState.Found, new(Actual, 48123, false)) }, CheckLevel.Error));
        Assert.Contains("router_otro_puerto", Codigos(bien with { Router = new(Publica, MappingState.Found, new(Actual, 48000, true)) }, CheckLevel.Error));
        // Hay routers que contestan puerto 0 aunque la regla funcione.
        Assert.Contains("router_correcto", Codigos(bien with { Router = new(Publica, MappingState.Found, new(Actual, 0, true)) }, CheckLevel.Ok));
        Assert.Contains("firewall_sin_regla", Codigos(bien with { Firewall = FirewallVerdict.NoRule }, CheckLevel.Error));
        Assert.Contains("puerto_ocupado", Codigos(bien with { Sharing = false }, CheckLevel.Error));
        Assert.Contains("puerto_cerrado", Codigos(bien with { PortOpen = false }, CheckLevel.Error));
        Assert.Contains("no_llega_nadie", Codigos(bien with { Incoming = default }, CheckLevel.Info));
        Assert.Contains("negociacion_fallida", Codigos(bien with { Incoming = new(1, 0, 1) }, CheckLevel.Warning));
        Assert.Contains("ip_solo_equipo", Codigos(bien with { Local = IPAddress.Loopback }, CheckLevel.Error));
    }

    [Fact]
    public void Los_intentos_se_cuentan_por_origen()
    {
        var intentos = new IncomingAttempts();
        Assert.True(intentos.Arrived(Publica));
        Assert.False(intentos.Arrived(Publica));
        Assert.True(intentos.Arrived(IPAddress.Parse("::ffff:192.168.1.9")));
        intentos.HandshakeFailed();
        Assert.Equal(new IncomingAttempts.Summary(2, 1, 1), intentos.Current);
    }

    [Theory]
    [InlineData(true, "C:\\app.exe", "48123", 7, "*", FirewallVerdict.Allowed)]
    [InlineData(true, "c:\\APP.exe", "48000-49000", 7, "*", FirewallVerdict.Allowed)]
    [InlineData(true, null, "5353, 48123", 2147483647, null, FirewallVerdict.Allowed)]
    [InlineData(true, "C:\\otra.exe", "*", 7, "*", FirewallVerdict.NoRule)]
    [InlineData(true, "C:\\app.exe", "48124", 7, "*", FirewallVerdict.NoRule)]
    [InlineData(true, "C:\\app.exe", null, 2, "*", FirewallVerdict.NoRule)]
    [InlineData(true, "C:\\app.exe", null, 7, "LocalSubnet", FirewallVerdict.NoRule)]
    [InlineData(false, "C:\\app.exe", null, 7, "*", FirewallVerdict.Blocked)]
    public void Se_entiende_cada_regla_del_firewall(bool permite, string? programa, string? puertos, int perfiles, string? origen, object esperado)
    {
        const int Publico = 4;
        var regla = new FirewallProbe.Rule(permite, programa, puertos, perfiles, origen, null);
        Assert.Equal((FirewallVerdict)esperado, FirewallProbe.Judge([regla], Publico, "C:\\app.exe", 48123));
    }

    [Fact]
    public void Un_bloqueo_manda_sobre_un_permiso_y_un_servicio_ajeno_no_cuenta()
    {
        var permiso = new FirewallProbe.Rule(true, null, null, 7, "*", null);
        Assert.Equal(FirewallVerdict.Blocked, FirewallProbe.Judge([permiso, permiso with { Allow = false }], 4, "C:\\app.exe", 48123));
        Assert.Equal(FirewallVerdict.NoRule, FirewallProbe.Judge([permiso with { Service = "Dhcp" }], 4, "C:\\app.exe", 48123));
    }

    [Theory]
    [InlineData("HTTP/1.1 200 OK\r\nLocation: http://192.168.1.1:5000/desc.xml\r\n\r\n", true)]
    [InlineData("HTTP/1.1 200 OK\r\nLOCATION: http://192.168.1.77/desc.xml\r\n\r\n", false)]
    [InlineData("HTTP/1.1 200 OK\r\nLOCATION: https://192.168.1.1/desc.xml\r\n\r\n", false)]
    [InlineData("HTTP/1.1 200 OK\r\nLOCATION: http://ejemplo.test/desc.xml\r\n\r\n", false)]
    [InlineData("HTTP/1.1 200 OK\r\n\r\n", false)]
    public void Solo_se_sigue_la_direccion_del_propio_router(string respuesta, bool valida) =>
        Assert.Equal(valida ? Router : null, RouterProbe.Location(respuesta, IPAddress.Parse("192.168.1.1")));

    [Fact]
    public async Task Lee_del_router_el_destino_del_puerto_sin_modificar_nada()
    {
        var router = new RouterFalso("<NewInternalPort>48123</NewInternalPort><NewInternalClient>192.168.1.15</NewInternalClient><NewEnabled>1</NewEnabled>");
        RouterReading leido = (await RouterProbe.QueryAsync(Router, 48123, router, default))!;
        Assert.Equal(Publica, leido.Wan);
        Assert.Equal(new RouterMapping(Anterior, 48123, true), leido.Mapping);
        Assert.All(router.Acciones, accion => Assert.Contains("#Get", accion));
    }

    [Fact]
    public async Task Distingue_sin_regla_de_respuesta_ilegible()
    {
        Assert.Equal(MappingState.None, (await RouterProbe.QueryAsync(Router, 48123, new RouterFalso("<errorCode>714</errorCode>", HttpStatusCode.InternalServerError), default))!.State);
        Assert.Equal(MappingState.Unknown, (await RouterProbe.QueryAsync(Router, 48123, new RouterFalso("<errorCode>501</errorCode>", HttpStatusCode.InternalServerError), default))!.State);
        await Assert.ThrowsAsync<System.Xml.XmlException>(() =>
            RouterProbe.QueryAsync(Router, 48123, new RouterFalso("", descripcion: "<!DOCTYPE a [<!ENTITY b \"c\">]><a>&b;</a>"), default));
        Assert.Null(await RouterProbe.QueryAsync(Router, 48123, new RouterFalso("", control: "http://192.168.1.99/ctl"), default));
    }

    [Fact]
    public void El_informe_no_lleva_direcciones_ni_textos_de_error()
    {
        var historial = new ConnectionHistory { Incoming = new(1, 2, 3), LastCheck = NetworkCheck.Evaluate(
            Correcto() with { Router = new(Publica, MappingState.Found, new(Anterior, 48123, true)) }) };
        for (int i = 0; i < ConnectionHistory.Capacity + 3; i++)
            historial.Add(DateTime.UnixEpoch, false, ConnectionStage.Connecting, "sin_respuesta", i, new TimeoutException("clave en 192.168.1.24"));

        string texto = new DiagnosticHistory().Export(new Version(1, 2, 3), historial.Build());

        Assert.DoesNotContain("192.168", texto);
        Assert.DoesNotContain(Publica.ToString(), texto);
        Assert.DoesNotContain("clave", texto);
        JsonElement conexion = JsonDocument.Parse(texto).RootElement.GetProperty("Connection");
        Assert.Equal(ConnectionHistory.Capacity, conexion.GetProperty("Attempts").GetArrayLength());
        Assert.Contains(conexion.GetProperty("Check").EnumerateArray(), x => x.GetProperty("Code").GetString() == "router_otra_ip");
    }

    private sealed class RouterFalso(string entrada, HttpStatusCode estado = HttpStatusCode.OK, string control = "/ctl", string? descripcion = null) : HttpMessageHandler
    {
        internal List<string> Acciones { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Get)
                return Responder(descripcion ?? "<root xmlns=\"urn:schemas-upnp-org:device-1-0\"><service>" +
                    $"<serviceType>urn:schemas-upnp-org:service:WANIPConnection:1</serviceType><controlURL>{control}</controlURL></service></root>");
            string accion = request.Headers.GetValues("SOAPAction").Single();
            Acciones.Add(accion);
            return accion.Contains("GetExternalIPAddress") ? Responder($"<e><NewExternalIPAddress>{Publica}</NewExternalIPAddress></e>")
                : Responder($"<e>{entrada}</e>", estado);
        }

        private static Task<HttpResponseMessage> Responder(string texto, HttpStatusCode estado = HttpStatusCode.OK) =>
            Task.FromResult(new HttpResponseMessage(estado) { Content = new StringContent(texto, Encoding.UTF8, "text/xml") });
    }
}
