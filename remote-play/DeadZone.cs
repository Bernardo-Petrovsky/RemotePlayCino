namespace RemotePlay;

// Radial dead zone for sticks and linear dead zone for triggers, in percent. The output is rescaled so it stays continuous at the edge of the zone.
internal sealed record DeadZone(int LeftStick, int RightStick, int Triggers)
{
    internal const int MaxPercent = 50;
    internal static readonly DeadZone None = new(0, 0, 0);

    internal PadState Apply(PadState pad)
    {
        if (this == None) return pad;
        (short lx, short ly) = Stick(pad.LX, pad.LY, LeftStick);
        (short rx, short ry) = Stick(pad.RX, pad.RY, RightStick);
        return pad with { LX = lx, LY = ly, RX = rx, RY = ry, LT = Trigger(pad.LT, Triggers), RT = Trigger(pad.RT, Triggers) };
    }

    internal static (short X, short Y) Stick(short x, short y, int percent)
    {
        percent = Math.Clamp(percent, 0, MaxPercent);
        if (percent == 0) return (x, y);
        double magnitude = Math.Sqrt((double)x * x + (double)y * y);
        double zone = short.MaxValue * percent / 100.0;
        if (magnitude <= zone) return (0, 0);
        double output = (Math.Min(magnitude, short.MaxValue) - zone) / (short.MaxValue - zone) * short.MaxValue;
        double factor = output / magnitude;
        return (Clamp(x * factor), Clamp(y * factor));
    }

    internal static byte Trigger(byte value, int percent)
    {
        percent = Math.Clamp(percent, 0, MaxPercent);
        if (percent == 0) return value;
        double zone = byte.MaxValue * percent / 100.0;
        if (value <= zone) return 0;
        return (byte)Math.Clamp(Math.Round((value - zone) / (byte.MaxValue - zone) * byte.MaxValue), 0, byte.MaxValue);
    }

    private static short Clamp(double value) => (short)Math.Clamp(Math.Round(value), short.MinValue, short.MaxValue);
}
