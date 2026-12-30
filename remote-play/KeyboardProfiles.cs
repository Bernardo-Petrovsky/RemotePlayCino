namespace RemotePlay;

/// <summary>Keys and feel for one game. Levels are percentages of the full stick or trigger travel.</summary>
internal sealed record KeyboardProfile
{
    internal const string DefaultName = "General";
    internal const int NameLength = 32, MinLevel = 10, MaxRamp = 500;

    public string Name { get; init; } = DefaultName;
    public Dictionary<int,int>? Map { get; init; }
    public int LeftStick { get; init; } = 100;
    public int RightStick { get; init; } = 100;
    public int LeftTrigger { get; init; } = 100;
    public int RightTrigger { get; init; } = 100;
    /// <summary>Milliseconds a stick takes to reach its limit. Zero answers at once.</summary>
    public int RampMs { get; init; }

    internal static string CleanName(string? value)
    {
        string name = GuestSession.CleanName(value);
        if (name.Length > NameLength) name = name[..NameLength].Trim();
        return name.Length == 0 ? DefaultName : name;
    }

    internal KeyboardProfile Clean() => this with
    {
        Name = CleanName(Name), Map = new KeyboardBindings(Map).Export(),
        LeftStick = Math.Clamp(LeftStick, MinLevel, 100), RightStick = Math.Clamp(RightStick, MinLevel, 100),
        LeftTrigger = Math.Clamp(LeftTrigger, MinLevel, 100), RightTrigger = Math.Clamp(RightTrigger, MinLevel, 100),
        RampMs = Math.Clamp(RampMs, 0, MaxRamp)
    };
}

/// <summary>The guest's profiles. There is always at least one and exactly one is active.</summary>
internal sealed class KeyboardProfiles
{
    internal const int Limit = 20;
    private readonly List<KeyboardProfile> items = [];
    internal IReadOnlyList<KeyboardProfile> Items => items;
    internal int Selected { get; private set; }
    internal KeyboardProfile Active => items[Selected];

    internal KeyboardProfiles(IEnumerable<KeyboardProfile?>? saved = null, string? selected = null, Dictionary<int,int>? oldMap = null)
    {
        foreach (KeyboardProfile profile in (saved ?? []).OfType<KeyboardProfile>().Take(Limit))
            items.Add(profile.Clean() with { Name = FreeName(profile.Name, -1) });
        // Before profiles there was one map: it becomes the first one and keeps its immediate answer.
        if (items.Count == 0) items.Add(new KeyboardProfile { Map = oldMap }.Clean());
        Selected = Math.Max(0, items.FindIndex(item => item.Name == selected));
    }

    internal KeyboardProfiles Copy() => new(items, Active.Name);
    internal void Select(int index) { if (index >= 0 && index < items.Count) Selected = index; }
    internal void Update(KeyboardProfile profile) =>
        items[Selected] = profile.Clean() with { Name = FreeName(profile.Name, Selected) };

    internal bool Duplicate()
    {
        if (items.Count >= Limit) return false;
        items.Add(Active with { Name = FreeName(Active.Name, -1) });
        Selected = items.Count - 1;
        return true;
    }

    internal bool Remove()
    {
        if (items.Count == 1) return false;
        items.RemoveAt(Selected);
        Selected = Math.Min(Selected, items.Count - 1);
        return true;
    }

    private string FreeName(string? wanted, int own)
    {
        string name = KeyboardProfile.CleanName(wanted);
        string candidate = name;
        for (int number = 2; items.Where((_, index) => index != own)
            .Any(item => string.Equals(item.Name, candidate, StringComparison.CurrentCultureIgnoreCase)); number++)
        {
            string suffix = $" {number}";
            candidate = name[..Math.Min(name.Length, KeyboardProfile.NameLength - suffix.Length)] + suffix;
        }
        return candidate;
    }
}
