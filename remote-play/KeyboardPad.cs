namespace RemotePlay;

internal sealed class KeyboardPad(Func<long>? clock = null) : ControllerDevice("keyboard:gamepad", "Teclado como mando", false, -1)
{
    private readonly Func<long> now = clock ?? (static () => Environment.TickCount64);
    private KeyboardBindings bindings = new();
    private KeyboardProfile feel = new();
    internal KeyboardBindings Bindings => new(bindings.Export());
    internal string Guide => "Haz clic en el vídeo. Solo necesitas permiso de mando.\n" +
        string.Join("\n", KeyboardBindings.Actions.Chunk(4).Select(row =>
            string.Join("   ", row.Select(a => $"{a.Label} · {KeyboardBindings.Name(bindings[a.Id])}"))));

    internal void Configure(KeyboardBindings map) => Configure(feel with { Map = map.Export() });

    // Always starts from neutral, so no key or half-travelled stick carries over to another profile.
    internal void Configure(KeyboardProfile profile)
    {
        lock (gate)
        {
            feel = profile.Clean();
            bindings = new(feel.Map);
            Clear();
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
    private PadButtons buttons;
    private (double X, double Y) left, right, leftGoal, rightGoal;
    private long moved;

    internal bool Maps(Keys key) => bindings.Resolve(key) != Keys.None;

    internal bool Set(Keys key, bool pressed)
    {
        lock (gate)
        {
            key = bindings.Resolve(key);
            if (key == Keys.None) return false;
            if (!(pressed ? held.Add(key) : held.Remove(key))) return true;
            // Finish the travel of the previous keys before the goal changes.
            Advance();
            buttons = 0;
            foreach (Keys down in held) buttons |= Buttons.GetValueOrDefault(down);
            buttons |= Direction(Keys.F, Keys.H, PadButtons.Left, PadButtons.Right);
            buttons |= Direction(Keys.G, Keys.T, PadButtons.Down, PadButtons.Up);
            leftGoal = Unit(Axis(Keys.A, Keys.D), Axis(Keys.S, Keys.W));
            rightGoal = Unit(Axis(Keys.Left, Keys.Right), Axis(Keys.Down, Keys.Up));
        }
        return true;
    }

    private byte Trigger(Keys key, int level) => held.Contains(key) ? (byte)(byte.MaxValue * level / 100) : (byte)0;
    private int Axis(Keys minus, Keys plus) => (held.Contains(plus) ? 1 : 0) - (held.Contains(minus) ? 1 : 0);
    private PadButtons Direction(Keys minus, Keys plus, PadButtons negative, PadButtons positive) =>
        Axis(minus, plus) switch { -1 => negative, 1 => positive, _ => 0 };

    private static (double X, double Y) Unit(int x, int y)
    {
        double magnitude = x != 0 && y != 0 ? Math.Sqrt(0.5) : 1;
        return (x * magnitude, y * magnitude);
    }

    private void Advance()
    {
        long time = now();
        double step = feel.RampMs == 0 ? double.PositiveInfinity : Math.Max(0, time - moved) / (double)feel.RampMs;
        moved = time;
        left = Towards(left, leftGoal, step);
        right = Towards(right, rightGoal, step);
    }

    private static (double X, double Y) Towards((double X, double Y) from, (double X, double Y) goal, double step)
    {
        double x = goal.X - from.X, y = goal.Y - from.Y, distance = Math.Sqrt(x * x + y * y);
        return distance <= step || distance < 1e-6 ? goal : (from.X + x / distance * step, from.Y + y / distance * step);
    }

    private static short Travel(double value, int level) => (short)Math.Round(value * short.MaxValue * level / 100);

    internal override PadState? Poll()
    {
        lock (gate)
        {
            Advance();
            return new PadState((ushort)buttons, Trigger(Keys.Z, feel.LeftTrigger), Trigger(Keys.C, feel.RightTrigger),
                Travel(left.X, feel.LeftStick), Travel(left.Y, feel.LeftStick),
                Travel(right.X, feel.RightStick), Travel(right.Y, feel.RightStick));
        }
    }

    internal void Reset() { lock (gate) Clear(); }

    private void Clear()
    {
        held.Clear();
        buttons = 0;
        left = right = leftGoal = rightGoal = default;
    }
    protected override void Dispose(bool disposing) => Reset();
}
