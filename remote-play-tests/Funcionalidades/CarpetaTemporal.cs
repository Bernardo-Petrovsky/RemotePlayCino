namespace RemotePlay.Tests.Funcionalidades;

/// <summary>Carpeta propia de cada prueba. Nunca se usan los Datos reales del usuario.</summary>
internal sealed class CarpetaTemporal : IDisposable
{
    internal string Ruta { get; } = Directory.CreateTempSubdirectory("RemotePlayCino-prueba-").FullName;
    internal string Archivo(string nombre) => Path.Combine(Ruta, nombre);
    public void Dispose() => Directory.Delete(Ruta, recursive: true);
}
