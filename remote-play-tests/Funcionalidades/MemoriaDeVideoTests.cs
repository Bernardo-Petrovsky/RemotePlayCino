using Xunit;
using Xunit.Abstractions;

namespace RemotePlay.Tests.Funcionalidades;

/// <summary>Mide la memoria de todo el proceso, así que no puede coincidir con otras pruebas.</summary>
[CollectionDefinition(nameof(MemoriaDeVideoTests), DisableParallelization = true)]
[Collection(nameof(MemoriaDeVideoTests))]
public sealed class MemoriaDeVideoTests(ITestOutputHelper salida)
{
    private const int Cuadros = 600, Bytes = 60_000;
    private static readonly SharedVideoHub.Profile Perfil = new(new Size(1920, 1080), 60, 25, 0, 1);

    [Fact]
    public async Task El_video_reutiliza_la_memoria_y_ningun_invitado_recibe_un_cuadro_alterado()
    {
        var hub = new SharedVideoHub();
        using var rapido = new Invitado(TimeSpan.Zero);
        using var lento = new Invitado(TimeSpan.FromMilliseconds(6));
        long antes = 0;
        Task Capturar(SharedVideoHub.Feed feed, CancellationToken fin) => feed.ReadAsync(new Camara(), Cabecera, "prueba", fin);

        antes = GC.GetTotalAllocatedBytes(precise: true);
        // La cámara termina sola y cada envío avisa de que la captura se acabó.
        await Task.WhenAll(new[] { rapido, lento }.Select(invitado => Assert.ThrowsAsync<VideoCaptureInterruptedException>(() =>
            hub.TrySendAsync(Perfil, invitado, _ => { }, Capturar, CancellationToken.None))));
        long porCuadro = (GC.GetTotalAllocatedBytes(precise: true) - antes) / Cuadros;

        salida.WriteLine($"Memoria nueva por cuadro de {Bytes} bytes: {porCuadro} bytes. " +
            $"Cuadros: rápido {rapido.Correctos}, lento {lento.Correctos}.");
        Assert.Equal((0, 0), (rapido.Alterados, lento.Alterados));
        Assert.True(rapido.Correctos > Cuadros / 2, $"Solo llegaron {rapido.Correctos} cuadros.");
        Assert.True(lento.Correctos > 0);
        Assert.InRange(porCuadro, 0, Bytes / 4);
    }

    [Fact]
    public void Un_paquete_no_se_puede_liberar_dos_veces()
    {
        var paquete = new SharedVideoHub.FrameBuffer(10);
        paquete.Retain();
        paquete.Release();
        paquete.Release();

        Assert.Throws<InvalidOperationException>(paquete.Release);
    }

    private static byte[] Cabecera => [70, 76, 86, 1, 1, 0, 0, 0, 9, 0, 0, 0, 0];

    /// <summary>Genera cuadros FLV: cada uno está relleno con un solo valor, distinto del anterior.</summary>
    private sealed class Camara : MemoryStream
    {
        private readonly byte[] cuadro = new byte[11 + Bytes + 4];
        private int numero = -1, posicion;

        public override async ValueTask<int> ReadAsync(Memory<byte> destino, CancellationToken fin = default)
        {
            if (posicion == 0)
            {
                if (++numero > Cuadros) return 0;
                if (numero % 4 == 0) await Task.Delay(1, fin);
                cuadro.AsSpan().Fill((byte)(numero % 251));
                cuadro[0] = 9;
                cuadro[1] = 0; cuadro[2] = Bytes >> 8; cuadro[3] = Bytes & 0xff;
                cuadro[11] = (byte)(numero % 30 <= 1 ? 0x17 : 0x27);
                cuadro[12] = (byte)(numero == 0 ? 0 : 1);
            }
            int bytes = Math.Min(destino.Length, cuadro.Length - posicion);
            cuadro.AsMemory(posicion, bytes).CopyTo(destino);
            posicion = (posicion + bytes) % cuadro.Length;
            return bytes;
        }
    }

    /// <summary>Comprueba el cuadro al empezar y al terminar de enviarlo, como lo leería la red.</summary>
    private sealed class Invitado(TimeSpan espera) : MemoryStream
    {
        internal int Correctos { get; private set; }
        internal int Alterados { get; private set; }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> datos, CancellationToken fin = default)
        {
            if (datos.Length < Bytes) return;
            byte valor = datos.Span[^1];
            if (espera > TimeSpan.Zero) await Task.Delay(espera, fin);
            else await Task.Yield();
            if (datos.Span[^(Bytes - 10)..].IndexOfAnyExcept(valor) < 0) Correctos++;
            else Alterados++;
        }
    }
}
