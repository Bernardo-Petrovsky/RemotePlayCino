using RemotePlay;

string privateKey = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".remoteplaycino", "clave-de-publicacion.pem");
try
{
    switch (args)
    {
        case ["crear", var repository]:
            string first = Ask($"Contraseña nueva (mínimo {ReleaseKey.MinimumPassword} caracteres): ");
            if (first != Ask("Repítela: "))
                throw new InvalidOperationException("Las contraseñas no coinciden.");
            ReleaseKey.Create(privateKey, Path.Combine(repository, "remote-play", "UpdateKey.cs"), repository, first);
            Console.WriteLine($"Clave privada: {privateKey}");
            Console.WriteLine("Guarda una copia en otro lugar seguro. Sin ella no podrás publicar más actualizaciones.");
            Console.WriteLine("La clave pública quedó en remote-play/UpdateKey.cs. Ese archivo sí se sube a GitHub.");
            return 0;
        case ["firmar", var package]:
            Console.WriteLine("Firma: " + ReleaseKey.Sign(privateKey, package, Ask("Contraseña de la clave: "), UpdateKey.Public));
            Console.WriteLine("Súbela al borrador de la Release junto al EXE.");
            return 0;
        default:
            Console.Error.WriteLine("Usa tools/Crear-clave.ps1 o tools/Firmar-publicacion.ps1.");
            return 2;
    }
}
catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine("ERROR: " + ex.Message);
    return 1;
}

// La contraseña no se muestra ni se acepta como argumento: quedaría en el historial.
static string Ask(string text)
{
    Console.Write(text);
    var typed = new System.Text.StringBuilder();
    while (Console.ReadKey(intercept: true) is var key && key.Key != ConsoleKey.Enter)
    {
        if (key.Key == ConsoleKey.Backspace) { if (typed.Length > 0) typed.Length--; }
        else if (!char.IsControl(key.KeyChar)) typed.Append(key.KeyChar);
    }
    Console.WriteLine();
    return typed.ToString();
}
