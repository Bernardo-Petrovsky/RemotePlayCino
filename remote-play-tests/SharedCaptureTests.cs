using RemotePlay;
using Xunit;

public class SharedCaptureTests
{
    [Fact]
    public async Task SharedAudioVideoSurviveRepeatedJoins()
    {
        int rounds = Environment.GetEnvironmentVariable("RPC_LONG_TEST") == "1" ? 100 : 4;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(rounds * 2 + 15));
        int videos = 0, audios = 0, finished = 0;
        var audio = new SharedAudioHub(async (sink, _, _, token) =>
        {
            Interlocked.Increment(ref audios);
            try
            {
                await sink.WriteAsync(new byte[] { AudioFeed.Tag, 1, 128, 187, 0, 0, 2 }, token);
                byte[] pcm = new byte[1920];
                while (true) { await sink.WriteAsync(pcm, token); await Task.Delay(10, token); }
            }
            finally { Interlocked.Increment(ref finished); }
        });
        var hub = new SharedVideoHub();
        var profile = new SharedVideoHub.Profile(new Size(640, 360), 60, 5, 0, 1);
        async Task Capture(SharedVideoHub.Feed feed, CancellationToken token)
        {
            Interlocked.Increment(ref videos);
            try { await feed.ReadAsync(new FakeFlvSource(), Header, "test", token); }
            finally { Interlocked.Increment(ref finished); }
        }
        var sinks = Enumerable.Range(0,16).Select(_ => new CountingSink()).ToArray();
        Task[] Start(int i, CancellationToken token) =>
            [hub.TrySendAsync(profile, sinks[2*i], _ => {}, Capture, token),
             audio.SendAsync(sinks[2*i+1], true, _ => {}, token)];
        var stable = Enumerable.Range(0,7).SelectMany(i => Start(i,stop.Token)).ToArray();
        try
        {
            for (int round = 0; round < rounds; ++round)
            {
                using var guest = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                long[] before = sinks.Select(s => s.Bytes).ToArray();
                var transient = Start(7, guest.Token);
                await Task.Delay(rounds == 100 ? 1200 : 100, stop.Token);
                while (sinks.Where((s, i) => s.Bytes <= before[i]+32).Any())
                    await Task.Delay(10, stop.Token);
                await guest.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.WhenAll(transient));
                Assert.All(stable, t => Assert.False(t.IsCompleted));
            }
        }
        finally
        {
            await stop.CancelAsync();
            await Task.WhenAll(stable).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
            foreach (var sink in sinks) sink.Dispose();
        }
        Assert.Equal((1,1,2), (videos,audios,finished));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void KeyframeCatchUpPreservesExactlyOneHeader(bool headerQueued)
    {
        var queue = new SharedVideoHub.Subscriber { Started = true, WaitingForKeyframe = false };
        for (int i = 0; i < 6; ++i)
            Assert.True(queue.Packets.Writer.TryWrite(new(new(1), true, headerQueued && i == 0)));
        queue.CatchUp(120);
        Assert.Equal(6, queue.Packets.Reader.Count);
        queue.CatchUp(60);
        Assert.Equal(0, queue.Packets.Reader.Count);
        Assert.Equal(!headerQueued, queue.Started);
        Assert.True(queue.WaitingForKeyframe);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public async Task IdenticalProfilesShareOneCaptureAndDifferentProfilesGetTheirOwn(bool different, int expected)
    {
        var hub = new SharedVideoHub();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        int captures = 0;
        var profile = new SharedVideoHub.Profile(new Size(320, 180), 60, 5, 0, 1);
        Task Capture(SharedVideoHub.Feed feed, CancellationToken token)
        {
            Interlocked.Increment(ref captures);
            return feed.ReadAsync(new FakeFlvSource(), Header, "test", token);
        }
        using var first = new CountingSink(); using var second = new CountingSink();
        Task one = hub.TrySendAsync(profile, first, _ => { }, Capture, stop.Token);
        Task two = hub.TrySendAsync(different ? profile with { Fps = 30 } : profile, second, _ => { }, Capture, stop.Token);
        try
        {
            await Task.WhenAll(first.Written.Task, second.Written.Task).WaitAsync(stop.Token);
            Assert.Equal(expected, Volatile.Read(ref captures));
        }
        finally
        {
            await stop.CancelAsync();
            await Task.WhenAll(one, two).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        }
    }

    [Fact]
    public async Task ABlockedGuestDoesNotStopTheOtherGuest()
    {
        var hub = new SharedVideoHub();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var profile = new SharedVideoHub.Profile(new Size(320, 180), 60, 5, 0, 1);
        Task Capture(SharedVideoHub.Feed feed, CancellationToken token) => feed.ReadAsync(new FakeFlvSource(), Header, "test", token);
        using var fast = new CountingSink(); using var blocked = new BlockedSink();
        Task healthy = hub.TrySendAsync(profile, fast, _ => { }, Capture, stop.Token);
        Task slow = hub.TrySendAsync(profile, blocked, _ => { }, Capture, stop.Token, TimeSpan.FromMilliseconds(100));
        try
        {
            await fast.Written.Task.WaitAsync(stop.Token);
            await Assert.ThrowsAsync<VideoSendStalledException>(() => slow);
            long before = fast.Bytes;
            await Task.Delay(60, stop.Token);
            Assert.False(healthy.IsCompleted);
            Assert.True(fast.Bytes > before);
        }
        finally
        {
            await stop.CancelAsync();
            await Task.WhenAll(healthy, slow).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        }
    }

    private static byte[] Header => [70, 76, 86, 1, 1, 0, 0, 0, 9, 0, 0, 0, 0];
    private sealed class CountingSink : MemoryStream
    {
        private long bytes;
        internal long Bytes => Interlocked.Read(ref bytes);
        internal TaskCompletionSource Written { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Add(ref bytes, buffer.Length);
            Written.TrySetResult();
            return ValueTask.CompletedTask;
        }
    }
    private sealed class BlockedSink : MemoryStream
    {
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
    }
}
