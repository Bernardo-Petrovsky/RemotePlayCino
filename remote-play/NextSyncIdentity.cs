using System.Diagnostics;
using System.Text.Json;

namespace RemotePlay;

// Buttons and sticks come from XInput. NextSync supplies the Joy-Con identity and optional sensor data.
internal sealed class NextSyncIdentity : IDisposable
{
    private static readonly string FileName = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NextSync", "RemotePlayCino", "joycons.json");
    private readonly Dictionary<ControllerDevice, NamedPad> aliases = [];
    private NextSyncMotion? motion;
    private int publisher;

    internal int[] PublishedSlots() => [.. Read(FileName, DateTimeOffset.UtcNow).Slots.Keys];

    internal static int[] MissingSlots(ControllerDevice[] devices, IEnumerable<int> published) =>
        [.. published.Where(slot => slot is >= 0 and < 4 && !devices.Any(device =>
            device.CanUseNextSyncIdentity && device.PlayerIndex == slot)).Distinct()];

    internal ControllerDevice[] Apply(ControllerDevice[] physical)
    {
        var (pid, slots) = Read(FileName, DateTimeOffset.UtcNow);
        if (pid != publisher)
        {
            motion?.Dispose();
            motion = null;
            publisher = pid;
        }
        if (pid != 0 && motion is null)
        {
            var candidate = new NextSyncMotion(pid);
            if (candidate.Available) motion = candidate;
            else candidate.Dispose();
        }
        var active = new HashSet<ControllerDevice>();
        var result = new ControllerDevice[physical.Length];
        for (int i = 0; i < physical.Length; i++)
        {
            ControllerDevice device = physical[i];
            if (device.CanUseNextSyncIdentity && slots.TryGetValue(device.PlayerIndex, out PadIdentity identity))
            {
                active.Add(device);
                if (!aliases.TryGetValue(device, out NamedPad? alias) || alias.Identity != identity || alias.Source != motion)
                    aliases[device] = alias = new NamedPad(device, identity, motion);
                result[i] = alias;
            }
            else
                result[i] = device;
        }
        foreach (ControllerDevice device in aliases.Keys.Where(device => !active.Contains(device)).ToArray())
            aliases.Remove(device);
        return result;
    }

    internal static (int Publisher, Dictionary<int, PadIdentity> Slots) Read(string path, DateTimeOffset now)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length is <= 0 or > 2048)
                return (0, []);
            using JsonDocument json = JsonDocument.Parse(stream);
            JsonElement root = json.RootElement;
            if (root.GetProperty("version").GetInt32() != 1)
                return (0, []);
            long age = now.ToUnixTimeMilliseconds() - root.GetProperty("updated").GetInt64();
            if (age is < -1000 or > 3500)
                return (0, []);
            using Process publisher = Process.GetProcessById(root.GetProperty("pid").GetInt32());
            if (publisher.HasExited)
                return (0, []);
            var result = new Dictionary<int, PadIdentity>();
            foreach (JsonProperty slot in root.GetProperty("slots").EnumerateObject())
            {
                if (slot.Name is not ("0" or "1" or "2" or "3"))
                    continue;
                JsonElement entry = slot.Value;
                int generation = entry.GetProperty("generation").GetInt32();
                string? sides = entry.GetProperty("sides").GetString();
                if (generation is not (1 or 2) || sides is not ("L" or "R" or "LR"))
                    continue;
                var flags = sides switch
                {
                    "L" => JoyConSides.Left,
                    "R" => JoyConSides.Right,
                    _ => JoyConSides.Both
                };
                result[slot.Name[0] - '0'] = new PadIdentity(generation, flags);
            }
            return (publisher.Id, result);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or
            InvalidOperationException or ArgumentException or KeyNotFoundException or FormatException or System.ComponentModel.Win32Exception)
        { return (0, []); }
    }

    public void Dispose() => motion?.Dispose();

    internal sealed class NamedPad(ControllerDevice device, PadIdentity identity, NextSyncMotion? source)
        : ControllerDevice(device.Key, $"{identity.Name} · NextSync", false, device.PlayerIndex)
    {
        internal NextSyncMotion? Source => source;
        internal override JoyConIdentity? JoyCon => identity.Kind == PadKind.JoyCon
            && identity.Sides is JoyConSides.Left or JoyConSides.Right
                ? new JoyConIdentity(identity.Generation, identity.Sides == JoyConSides.Left) : null;
        internal override PadState? Poll() => device.Poll();
        internal override PadState? PairState
        {
            get
            {
                PadState? state = device.Poll();
                return state is { } value && JoyCon is { } half ? JoyConIdentity.ToVertical(half.Left, value) : state;
            }
        }
        internal override PadIdentity? Identity => identity;
        internal override MotionSample? Motion => source?.Read(PlayerIndex, identity) ?? device.Motion;
        internal override MotionSample? PairMotion => source?.Read(PlayerIndex, identity, upright: true) ?? device.PairMotion;
        internal override void Rumble(byte left, byte right) => device.Rumble(left, right);
        protected override void Dispose(bool disposing) { /* The controller registry owns the input handle. */ }
    }
}
