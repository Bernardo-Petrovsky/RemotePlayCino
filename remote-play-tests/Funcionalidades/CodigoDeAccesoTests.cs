using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Xunit;

namespace RemotePlay.Tests.Funcionalidades;

public sealed class CodigoDeAccesoTests
{
    [Fact]
    public void El_invitado_lee_el_mismo_codigo_que_genera_el_anfitrion()
    {
        using X509Certificate2 certificado = RemoteSession.CreateCertificate();
        AccessCode codigo = AccessCode.Create(certificado);

        AccessCode leido = AccessCode.Parse(codigo.ToString());

        Assert.Equal(codigo.Fingerprint, leido.Fingerprint);
        Assert.Equal(codigo.Secret, leido.Secret);
        Assert.Equal(certificado.GetCertHash(HashAlgorithmName.SHA256), leido.Fingerprint);
    }

    [Fact]
    public void Cada_codigo_lleva_un_secreto_distinto()
    {
        using X509Certificate2 certificado = RemoteSession.CreateCertificate();

        Assert.NotEqual(AccessCode.Create(certificado).Secret, AccessCode.Create(certificado).Secret);
    }

    [Theory]
    [InlineData("")]
    [InlineData("esto no es un código")]
    [InlineData("AAAA")]
    public void Un_codigo_incompleto_o_mal_escrito_se_rechaza(string texto) =>
        Assert.Throws<FormatException>(() => AccessCode.Parse(texto));

    [Theory]
    [InlineData(22, true)]
    [InlineData(663, true)]
    [InlineData(443, false)]
    [InlineData(50000, false)]
    public void Los_puertos_reservados_no_se_usan(int puerto, bool reservado) =>
        Assert.Equal(reservado, RemoteSession.IsReservedPort(puerto));
}
