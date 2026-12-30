namespace RemotePlay;

// The original key identifies the action, independent of display order or language.
internal sealed class KeyboardBindings
{
    internal static readonly (Keys Id, string Label)[] Actions =
    [
        (Keys.J,"A"), (Keys.K,"B"), (Keys.U,"X"), (Keys.I,"Y"),
        (Keys.Q,"LB"), (Keys.E,"RB"), (Keys.Z,"LT"), (Keys.C,"RT"),
        (Keys.V,"L3"), (Keys.B,"R3"), (Keys.Enter,"Start"), (Keys.Back,"Back"),
        (Keys.T,"Cruceta ↑"), (Keys.F,"Cruceta ←"), (Keys.G,"Cruceta ↓"), (Keys.H,"Cruceta →"),
        (Keys.W,"Stick izq. ↑"), (Keys.A,"Stick izq. ←"), (Keys.S,"Stick izq. ↓"), (Keys.D,"Stick izq. →"),
        (Keys.Up,"Stick der. ↑"), (Keys.Left,"Stick der. ←"), (Keys.Down,"Stick der. ↓"), (Keys.Right,"Stick der. →")
    ];

    private readonly Dictionary<Keys, Keys> keys = Actions.ToDictionary(a => a.Id, a => a.Id);
    internal Keys this[Keys id] => keys[id];
    internal KeyboardBindings(Dictionary<int,int>? saved = null)
    {
        if (saved is null || saved.Count != keys.Count ||
            saved.Any(pair => !keys.ContainsKey((Keys)pair.Key) || !Allowed((Keys)pair.Value)) ||
            saved.Values.Distinct().Count() != keys.Count) return;
        foreach (var (id, key) in saved) keys[(Keys)id] = (Keys)key;
    }

    internal Dictionary<int,int> Export() => keys.ToDictionary(p => (int)p.Key, p => (int)p.Value);
    internal Keys Resolve(Keys key) => keys.FirstOrDefault(p => p.Value == key).Key;
    private static bool Allowed(Keys key) => key is >= Keys.A and <= Keys.Z or >= Keys.D0 and <= Keys.D9
        or >= Keys.NumPad0 and <= Keys.Divide or >= Keys.Left and <= Keys.Down
        or Keys.Space or Keys.Enter or Keys.Back or Keys.Insert or Keys.Delete or Keys.Home or Keys.End
        or Keys.PageUp or Keys.PageDown or >= Keys.Oem1 and <= Keys.Oemtilde
        or >= Keys.OemOpenBrackets and <= Keys.OemQuotes or Keys.Oem102;

    internal bool Assign(Keys id, Keys key)
    {
        if (!keys.TryGetValue(id, out var previous) || !Allowed(key)) return false;
        var other = Resolve(key);
        if (other != Keys.None) keys[other] = previous;
        keys[id] = key;
        return true;
    }

    internal static string Name(Keys key) => key switch
    {
        Keys.Left => "←", Keys.Right => "→", Keys.Up => "↑", Keys.Down => "↓",
        Keys.Space => "Espacio", Keys.Enter => "Intro", Keys.Back => "Retroceso",
        Keys.Delete => "Supr", Keys.Home => "Inicio", Keys.End => "Fin",
        >= Keys.D0 and <= Keys.D9 => ((int)key - (int)Keys.D0).ToString(),
        _ => key.ToString()
    };
}
