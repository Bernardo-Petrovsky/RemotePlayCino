using System.Buffers.Binary;
using System.Collections.Concurrent;
using RemotePlay;
using Xunit;

public sealed class SharedAudioTests
{
    [Fact]
    public async Task EightGuestsShareOneAudioCapture()
    {
        int captures = 0, ended = 0;
        var hub = new SharedAudioHub(async (target, source, status, stop) =>
        {
            Interlocked.Increment(ref captures);
            try
            {
                await target.WriteAsync(Header, stop);
                status("Audio de prueba");
                while (true) { await target.WriteAsync(new byte[1920], stop); await Task.Delay(4, stop); }
            }
            finally { Interlocked.Increment(ref ended); }
        });
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var sinks = Enumerable.Range(0, 8).Select(_ => new AudioSink()).ToArray();
        Task[] sends = sinks.Select(s => hub.SendAsync(s, true, _ => { }, stop.Token, standardFormat: true)).ToArray();
        try
        {
            await Task.WhenAll(sinks.Select(s => s.AudioReceived.Task)).WaitAsync(stop.Token);
            Assert.Equal(1, Volatile.Read(ref captures));
            Assert.All(sinks, s => Assert.Equal(Header, s.Prefix));
        }
        finally
        {
            await stop.CancelAsync();
            await Task.WhenAll(sends).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
            foreach (var sink in sinks) sink.Dispose();
        }
        Assert.Equal(1, ended);
    }

    [Fact]
    public async Task LeavingAndJoiningGuestsDoNotRestartTheCapture()
    {
        var source = new TestCapture(); var hub = new SharedAudioHub(source.RunAsync);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var firstStop = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        using var first = new AudioSink(); using var second = new AudioSink(); using var late = new AudioSink();
        Task one = hub.SendAsync(first, true, _ => { }, firstStop.Token);
        Task two = hub.SendAsync(second, true, _ => { }, stop.Token);
        Task three = Task.CompletedTask;
        try
        {
            await Task.WhenAll(first.AudioReceived.Task, second.AudioReceived.Task).WaitAsync(stop.Token);
            await firstStop.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => one);
            Assert.Equal(0, source.Ended);
            three = hub.SendAsync(late, true, _ => { }, stop.Token);
            await late.AudioReceived.Task.WaitAsync(stop.Token);
            Assert.Equal(Header, late.Prefix);
            Assert.Single(source.Sources);
        }
        finally { await stop.CancelAsync(); await IgnoreAsync(one, two, three); }
        Assert.Equal(1, source.Ended);
    }

    [Fact]
    public async Task ABlockedAudioGuestDoesNotBlockCaptureOrAnotherGuest()
    {
        var source = new TestCapture(); var hub = new SharedAudioHub(source.RunAsync);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var fast = new AudioSink(); using var blocked = new AudioSink(block: true);
        Task one = hub.SendAsync(fast, true, _ => { }, stop.Token);
        Task two = hub.SendAsync(blocked, true, _ => { }, stop.Token);
        try
        {
            await Task.WhenAll(fast.AudioReceived.Task, blocked.Blocked.Task).WaitAsync(stop.Token);
            long before = fast.Bytes;
            await UntilAsync(() => fast.Bytes > before + 1920, stop.Token);
            Assert.False(two.IsCompleted);
            Assert.Single(source.Sources);
        }
        finally { await stop.CancelAsync(); await IgnoreAsync(one, two); }
        Assert.Equal(1, source.Ended);
    }

    [Theory]
    [InlineData(0, 0, 1, 0)] // another output device
    [InlineData(1, 2, 0, 0)] // include and exclude the same application
    [InlineData(1, 1, 0, 1)] // a process ID reused after restarting
    public async Task DistinctSourcesKeepIndependentCaptures(int mode1, int mode2, int deviceChange, int startedChange)
    {
        var source = new TestCapture(); var hub = new SharedAudioHub(source.RunAsync);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var first = new AudioSink(); using var second = new AudioSink();
        var app1 = new AudioApplication(123, 1, "Juego", "Primero");
        var app2 = app1 with { Started = 1 + startedChange, Title = "Segundo" };
        Task one = hub.SendAsync(first, true, _ => { }, stop.Token, "device-A", mode1, app1);
        Task two = hub.SendAsync(second, true, _ => { }, stop.Token, deviceChange == 1 ? "device-B" : "device-A", mode2, app2);
        try { await Task.WhenAll(first.AudioReceived.Task, second.AudioReceived.Task).WaitAsync(stop.Token); Assert.Equal(2, source.Sources.Count); }
        finally { await stop.CancelAsync(); await IgnoreAsync(one, two); }
        Assert.Equal(2, source.Ended);
    }

    [Fact]
    public async Task LiveMuteResumeAndSourceSwitchKeepThePersistentAudioHeader()
    {
        var source = new TestCapture(fragmentHeader: true); var hub = new SharedAudioHub(source.RunAsync);
        var options = new HostOptions(true, false); var settings = new LiveHostSettings(options);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var first = new AudioSink(); using var second = new AudioSink();
        int paused = 0;
        void Status(string text) { if (text == "Audio pausado por el anfitrión") Interlocked.Increment(ref paused); }
        Task one = LiveAudioFeed.SendAsync(first, settings, Status, stop.Token, hub);
        Task two = LiveAudioFeed.SendAsync(second, settings, Status, stop.Token, hub);
        try
        {
            await Task.WhenAll(first.AudioReceived.Task, second.AudioReceived.Task).WaitAsync(stop.Token);
            Assert.Single(source.Sources);
            settings.Apply(options with { Audio = false });
            await UntilAsync(() => Volatile.Read(ref paused) == 2 && source.Ended == 1, stop.Token);
            long before1 = first.Bytes, before2 = second.Bytes;
            settings.Apply(options with { AudioMode = 1, AudioApplication = new(123, 1, "Juego", "Juego") });
            await UntilAsync(() => first.Bytes > before1 && second.Bytes > before2, stop.Token);
            Assert.Equal(2, source.Sources.Count);
            Assert.Equal(Header, first.Prefix); Assert.Equal(Header, second.Prefix);
            Assert.All(source.Sources, s => Assert.True(s.StandardFormat));
            // Only one header belongs to each persistent stream; all later writes are whole PCM frames.
            Assert.Equal(3, first.Bytes % 4); Assert.Equal(3, second.Bytes % 4);
        }
        finally { await stop.CancelAsync(); await IgnoreAsync(one, two); }
        Assert.Equal(2, source.Ended);
    }

    [Fact]
    public async Task MutedAndFailedSourcesDoNotStartOrHideAnAudioFailure()
    {
        int starts = 0;
        var hub = new SharedAudioHub((_, _, _, _) => { Interlocked.Increment(ref starts); throw new IOException("Device unavailable"); });
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var muted = new MemoryStream();
        await hub.SendAsync(muted, false, _ => { }, stop.Token);
        Assert.Equal(new byte[] { (byte)'A', 0 }, muted.ToArray()); Assert.Equal(0, starts);
        using var failed = new MemoryStream();
        await Assert.ThrowsAsync<IOException>(() => hub.SendAsync(failed, true, _ => { }, stop.Token));
        Assert.Equal(new byte[] { (byte)'A' }, failed.ToArray());
    }

    private static async Task UntilAsync(Func<bool> condition, CancellationToken stop)
    { while (!condition()) await Task.Delay(5, stop); }

    private static Task IgnoreAsync(params Task[] tasks) => Task.WhenAll(tasks).ContinueWith(_ => { }, CancellationToken.None,
        TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    private sealed class TestCapture(bool fragmentHeader = false)
    {
        internal readonly ConcurrentQueue<SharedAudioHub.Source> Sources = new();
        private int ended;
        internal int Ended => Volatile.Read(ref ended);
        internal async Task RunAsync(Stream target, SharedAudioHub.Source source, Action<string> status, CancellationToken stop)
        {
            Sources.Enqueue(source);
            try
            {
                if (fragmentHeader) { foreach (byte value in Header) await target.WriteAsync(new byte[] { value }, stop); }
                else await target.WriteAsync(Header, stop);
                status("Audio de prueba");
                while (true) { await target.WriteAsync(new byte[1920], stop); await Task.Delay(4, stop); }
            }
            finally { Interlocked.Increment(ref ended); }
        }
    }

    private static byte[] Header
    {
        get { byte[] bytes = [(byte)'A', 1, 0, 0, 0, 0, 2]; BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(2), 48000); return bytes; }
    }

    private sealed class AudioSink(bool block = false) : Stream
    {
        private readonly byte[] prefix = new byte[7];
        private int received;
        private long bytes;
        internal long Bytes => Interlocked.Read(ref bytes);
        internal byte[] Prefix => prefix;
        internal TaskCompletionSource AudioReceived { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Blocked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (block && received >= prefix.Length)
            { Blocked.TrySetResult(); return new(Task.Delay(Timeout.Infinite, cancellationToken)); }
            int take = Math.Min(buffer.Length, Math.Max(0, prefix.Length - received));
            buffer.Span[..take].CopyTo(prefix.AsSpan(Math.Min(received, prefix.Length)));
            received += buffer.Length;
            Interlocked.Add(ref bytes, buffer.Length);
            if (received > prefix.Length) AudioReceived.TrySetResult();
            return ValueTask.CompletedTask;
        }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count)).GetAwaiter().GetResult();
    }
}
