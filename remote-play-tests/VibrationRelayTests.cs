using RemotePlay;
using Xunit;

public class VibrationRelayTests
{
    private static async Task<List<(byte, byte)>> RunAsync(VibrationRelay relay, Func<Task> scenario)
    {
        var sent = new List<(byte, byte)>();
        using var stop = new CancellationTokenSource();
        Task run = relay.RunAsync((l, r, _) => { lock (sent) sent.Add((l, r)); return Task.CompletedTask; }, stop.Token);
        await scenario();
        await stop.CancelAsync();
        await run;
        lock (sent) return [.. sent];
    }

    [Fact]
    public async Task Sends_OnChange()
    {
        var relay = new VibrationRelay(TimeSpan.FromMilliseconds(50));
        var sent = await RunAsync(relay, async () => { relay.Set(10, 20); await Task.Delay(120); });
        Assert.Equal(((byte)10, (byte)20), sent[0]);
    }

    [Fact]
    public async Task Repeats_WhileNonZero()
    {
        var relay = new VibrationRelay(TimeSpan.FromMilliseconds(50));
        var sent = await RunAsync(relay, async () => { relay.Set(10, 20); await Task.Delay(450); });
        Assert.True(sent.Count >= 3, $"sent {sent.Count}");
        Assert.All(sent, pair => Assert.Equal(((byte)10, (byte)20), pair));
    }

    [Fact]
    public async Task Sends_ZeroOnce_ThenSilent()
    {
        var relay = new VibrationRelay(TimeSpan.FromMilliseconds(50));
        var sent = await RunAsync(relay, async () =>
        {
            relay.Set(10, 20);
            await Task.Delay(120);
            relay.Set(0, 0);
            await Task.Delay(300);
        });
        Assert.Equal(1, sent.Count(pair => pair == ((byte)0, (byte)0)));
        Assert.Equal(((byte)0, (byte)0), sent[^1]);
    }

    [Fact]
    public void Current_ReflectsLastSet()
    {
        var relay = new VibrationRelay();
        relay.Set(3, 4);
        Assert.Equal(((byte)3, (byte)4), relay.Current);
    }
}
