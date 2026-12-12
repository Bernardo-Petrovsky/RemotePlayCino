namespace RemotePlay;

[Flags]
internal enum JoyConSides : byte { None = 0, Left = 1, Right = 2, Both = 3 }

// Other controllers with a gyroscope that NextSync should recognise instead of the Xbox slot they take.
internal enum PadKind : byte { JoyCon = 0, Pro = 1, PlayStation = 2 }

// What kind of controller the guest is using, sent next to the pad so the host (and NextSync) can name it.
// It travels in the flag byte of the motion block: bit 0 means "motion present", bits 1-2 the generation, bits 3-4 the
// Joy-Con sides and bits 5-6 the kind. Older hosts ignore bits 5-6 and, seeing no sides, ignore a Pro or PlayStation pad.
internal readonly record struct PadIdentity(int Generation, JoyConSides Sides, PadKind Kind = PadKind.JoyCon)
{
    internal string Family => Kind switch
    {
        PadKind.Pro => Generation == 2 ? "Pro Controller 2" : "Pro Controller",
        PadKind.PlayStation => Generation == 2 ? "DualSense" : "DualShock 4",
        _ => Generation == 2 ? "Joy-Con 2" : "Joy-Con"
    };
    internal string SidesText => Sides switch { JoyConSides.Left => "L", JoyConSides.Right => "R", _ => "L + R" };
    internal string Name => Kind == PadKind.JoyCon ? $"{Family} ({SidesText})" : Family;

    internal byte Encode() => (byte)(((Generation & 3) << 1) | (((int)Sides & 3) << 3) | (((int)Kind & 3) << 5));

    internal static PadIdentity? Decode(byte flag)
    {
        int generation = (flag >> 1) & 3;
        var sides = (JoyConSides)((flag >> 3) & 3);
        var kind = (PadKind)((flag >> 5) & 3);
        if (generation is not (1 or 2)) return null;
        return kind switch
        {
            PadKind.JoyCon when sides != JoyConSides.None => new PadIdentity(generation, sides),
            PadKind.Pro or PadKind.PlayStation when sides == JoyConSides.None => new PadIdentity(generation, sides, kind),
            _ => null
        };
    }

    // From SDL's gamepad type: 5 PS4, 6 PS5, 7 Switch Pro. Joy-Con are recognised by their USB ids instead.
    internal static PadIdentity? FromSdlType(int type) => type switch
    {
        5 => new PadIdentity(1, JoyConSides.None, PadKind.PlayStation),
        6 => new PadIdentity(2, JoyConSides.None, PadKind.PlayStation),
        7 => new PadIdentity(1, JoyConSides.None, PadKind.Pro),
        _ => null
    };
}
