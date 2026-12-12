namespace RemotePlay;

internal readonly record struct JoyConIdentity(int Generation, bool Left)
{
    internal string Family => Generation == 2 ? "Joy-Con 2" : "Joy-Con";
    internal string Name => $"{Family} ({(Left ? "L" : "R")})";

    // A single sideways Joy-Con uses its stick for movement and SL/SR as shoulders.
    internal static PadState ToHorizontal(bool left, PadState vertical, uint sdlButtons)
    {
        PadButtons raw = (PadButtons)vertical.Buttons;
        PadButtons buttons = left
            ? Convert(PadButtons.Left, PadButtons.A) | Convert(PadButtons.Down, PadButtons.B) |
              Convert(PadButtons.Up, PadButtons.X) | Convert(PadButtons.Right, PadButtons.Y) |
              Convert(PadButtons.Back, PadButtons.Back) | Convert(PadButtons.LS, PadButtons.LS) | Sdl(15, PadButtons.Start)
            : Convert(PadButtons.B, PadButtons.A) | Convert(PadButtons.Y, PadButtons.B) |
              Convert(PadButtons.A, PadButtons.X) | Convert(PadButtons.X, PadButtons.Y) |
              Convert(PadButtons.Start, PadButtons.Start) | Convert(PadButtons.RS, PadButtons.LS);
        buttons |= left
            ? Sdl(17, PadButtons.LB) | Sdl(19, PadButtons.RB)
            : Sdl(18, PadButtons.LB) | Sdl(16, PadButtons.RB);
        return left
            ? new((ushort)buttons, Trigger(PadButtons.LB), vertical.LT, Negate(vertical.LY), vertical.LX, 0, 0)
            : new((ushort)buttons, Trigger(PadButtons.RB), vertical.RT, vertical.RY, Negate(vertical.RX), 0, 0);

        PadButtons Convert(PadButtons from, PadButtons to) => (raw & from) != 0 ? to : PadButtons.None;
        PadButtons Sdl(int index, PadButtons to) => (sdlButtons & (1u << index)) != 0 ? to : PadButtons.None;
        byte Trigger(PadButtons from) => (raw & from) != 0 ? byte.MaxValue : (byte)0;
        static short Negate(short value) => value == short.MinValue ? short.MaxValue : (short)-value;
    }

    internal static JoyConIdentity? FromUsb(ushort vendor, ushort product) => vendor != 0x057e ? null : product switch
    {
        0x2006 => new(1, true),
        0x2007 => new(1, false),
        0x2067 => new(2, true),
        0x2066 => new(2, false),
        _ => null
    };

    // NextSync's single-half Xbox output is already horizontal. Undo its default layout
    // before merging halves, otherwise the right stick would be lost in LX/LY.
    internal static PadState ToVertical(bool left, PadState horizontal)
    {
        PadButtons raw = (PadButtons)horizontal.Buttons;
        PadButtons buttons = left
            ? Convert(PadButtons.A, PadButtons.Left) | Convert(PadButtons.B, PadButtons.Down) |
              Convert(PadButtons.X, PadButtons.Up) | Convert(PadButtons.Y, PadButtons.Right) |
              Convert(PadButtons.Back, PadButtons.Back) | Convert(PadButtons.LS, PadButtons.LS)
            : Convert(PadButtons.A, PadButtons.B) | Convert(PadButtons.B, PadButtons.Y) |
              Convert(PadButtons.X, PadButtons.A) | Convert(PadButtons.Y, PadButtons.X) |
              Convert(PadButtons.Start, PadButtons.Start) | Convert(PadButtons.LS, PadButtons.RS);
        if (horizontal.LT != 0) buttons |= left ? PadButtons.LB : PadButtons.RB;
        return left
            ? new((ushort)buttons, horizontal.RT, 0, horizontal.LY, Negate(horizontal.LX), 0, 0)
            : new((ushort)buttons, 0, horizontal.RT, 0, 0, Negate(horizontal.LY), horizontal.LX);

        PadButtons Convert(PadButtons from, PadButtons to) => (raw & from) != 0 ? to : PadButtons.None;
        static short Negate(short value) => value == short.MinValue ? short.MaxValue : (short)-value;
    }
}

// The physical devices own their SDL handles. A pair only routes their reports.
internal sealed class JoyConPair : ControllerDevice
{
    private readonly ControllerDevice leftPad, rightPad;

    private JoyConPair(ControllerDevice left, ControllerDevice right, string name)
        : base($"joycon-pair:{left.Key}+{right.Key}", name, true, -1)
    {
        leftPad = left;
        rightPad = right;
    }

    internal static JoyConPair[] Discover(ControllerDevice[] devices, JoyConPair[] previous)
    {
        var result = new List<JoyConPair>();
        foreach (var generation in devices.Where(device => device.JoyCon.HasValue)
            .GroupBy(device => device.JoyCon!.Value.Generation))
        {
            ControllerDevice[] left = [.. generation.Where(device => device.JoyCon is { Left: true })];
            ControllerDevice[] right = [.. generation.Where(device => device.JoyCon is { Left: false })];
            for (int l = 0; l < left.Length; l++)
            {
                for (int r = 0; r < right.Length; r++)
                {
                    ControllerDevice first = left[l], second = right[r];
                    string family = first.JoyCon!.Value.Family;
                    string name = left.Length == 1 && right.Length == 1
                        ? $"{family} (L + R)"
                        : $"{family} (L {l + 1} + R {r + 1})";
                    JoyConPair? prior = Array.Find(previous, item =>
                        ReferenceEquals(item.leftPad, first) && ReferenceEquals(item.rightPad, second) && item.Name == name);
                    result.Add(prior ?? new(first, second, name));
                }
            }
        }
        return [.. result];
    }

    internal override PadState? Poll() => leftPad is SdlPad sdlLeft && rightPad is SdlPad sdlRight
        ? SdlPad.PollPair(sdlLeft, sdlRight) : Merge(leftPad.PairState, rightPad.PairState);

    internal static PadState? Merge(PadState? left, PadState? right)
    {
        if (left is not { } l || right is not { } r) return null;
        return new((ushort)(l.Buttons | r.Buttons), l.LT, r.RT, l.LX, l.LY, r.RX, r.RY);
    }

    internal override PadIdentity? Identity => leftPad.JoyCon is { } left ? new PadIdentity(left.Generation, JoyConSides.Both) : null;
    // The pair is held upright, so it takes the halves' upright sensors, not a lone Joy-Con's sideways ones.
    internal override MotionSample? Motion => rightPad.PairMotion ?? leftPad.PairMotion;
    internal override void Rumble(byte left, byte right)
    {
        leftPad.Rumble(left, right);
        rightPad.Rumble(left, right);
    }

    protected override void Dispose(bool disposing) { /* Physical pads own their handles. */ }
}
