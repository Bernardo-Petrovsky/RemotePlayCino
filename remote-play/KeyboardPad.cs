namespace RemotePlay;

internal sealed class KeyboardPad() : ControllerDevice("keyboard:gamepad", "Teclado como mando", false, -1)
{
    private KeyboardBindings bindings = new();
    internal KeyboardBindings Bindings => new(bindings.Export());
    internal string Guide => "Haz clic en el vídeo. Solo necesitas permiso de mando.\n" +
        string.Join("\n", KeyboardBindings.Actions.Chunk(4).Select(row =>
            string.Join("   ", row.Select(a => $"{a.Label} · {KeyboardBindings.Name(bindings[a.Id])}"))));

    internal void Configure(KeyboardBindings map)
    {
        lock (gate)
        {
            bindings = new(map.Export());
            held.Clear();
            current = default;
        }
    }

    private static readonly Dictionary<Keys, PadButtons> Buttons = new()
    {
        [Keys.J] = PadButtons.A, [Keys.K] = PadButtons.B,
        [Keys.U] = PadButtons.X, [Keys.I] = PadButtons.Y,
        [Keys.Q] = PadButtons.LB, [Keys.E] = PadButtons.RB,
        [Keys.V] = PadButtons.LS, [Keys.B] = PadButtons.RS,
        [Keys.Enter] = PadButtons.Start, [Keys.Back] = PadButtons.Back
    };

    private readonly Lock gate = new();
    private readonly HashSet<Keys> held = [];
    private PadState current;

    internal bool Maps(Keys key) => bindings.Resolve(key) != Keys.None;

    internal bool Set(Keys key, bool pressed)
    {
        lock (gate)
        {
            key = bindings.Resolve(key);
            if (key == Keys.None) return false;
            if (!(pressed ? held.Add(key) : held.Remove(key))) return true;
            PadButtons buttons = 0;
            foreach (Keys down in held) buttons |= Buttons.GetValueOrDefault(down);
            buttons |= Direction(Keys.F, Keys.H, PadButtons.Left, PadButtons.Right);
            buttons |= Direction(Keys.G, Keys.T, PadButtons.Down, PadButtons.Up);
            var left = Stick(Axis(Keys.A, Keys.D), Axis(Keys.S, Keys.W));
            var right = Stick(Axis(Keys.Left, Keys.Right), Axis(Keys.Down, Keys.Up));
            current = new((ushort)buttons, Trigger(Keys.Z), Trigger(Keys.C), left.X, left.Y, right.X, right.Y);
        }
        return true;
    }

    private byte Trigger(Keys key) => held.Contains(key) ? byte.MaxValue : (byte)0;
    private int Axis(Keys minus, Keys plus) => (held.Contains(plus) ? 1 : 0) - (held.Contains(minus) ? 1 : 0);
    private PadButtons Direction(Keys minus, Keys plus, PadButtons negative, PadButtons positive) =>
        Axis(minus, plus) switch { -1 => negative, 1 => positive, _ => 0 };

    private static (short X, short Y) Stick(int x, int y)
    {
        int magnitude = x != 0 && y != 0 ? 23170 : short.MaxValue;
        return ((short)(x * magnitude), (short)(y * magnitude));
    }

    internal override PadState? Poll() { lock (gate) return current; }
    internal void Reset() { lock (gate) { held.Clear(); current = default; } }
    protected override void Dispose(bool disposing) => Reset();
}
