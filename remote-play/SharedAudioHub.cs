using System.Buffers.Binary;
using System.Threading.Channels;

namespace RemotePlay;

internal sealed class SharedAudioHub(SharedAudioHub.Capture? capture = null)
{
    internal sealed record Source(string? DeviceId, int Mode, AudioApplication? Application, bool StandardFormat);
    internal delegate Task Capture(Stream target, Source source, Action<string> status, CancellationToken stop);
    private readonly Capture capture = capture ?? CaptureAsync;
    private readonly Lock gate = new();
    private readonly Dictionary<Profile, Feed> feeds = [];
    private sealed record Profile(string? Device, int Mode, int? Process, long? Started, bool StandardFormat)
    {
        internal static Profile From(Source source) => new(source.Mode == 0 ? source.DeviceId : null, source.Mode,
            source.Mode == 0 ? null : source.Application?.ProcessId,
            source.Mode == 0 ? null : source.Application?.Started, source.StandardFormat);
    }
    private readonly record struct Packet(byte[]? Pcm, string? Status = null);
    private sealed class Subscriber
    {
        internal readonly Channel<Packet> Packets = Channel.CreateBounded<Packet>(new BoundedChannelOptions(8)
            { SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.DropOldest });
    }
    private sealed class Feed
    {
        internal readonly HashSet<Subscriber> Subscribers = [];
        internal readonly CancellationTokenSource Stop = new();
        internal readonly TaskCompletionSource<byte[]> Header = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task Worker = Task.CompletedTask;
        internal string? Status;
    }

    internal async Task SendAsync(Stream target, bool allowed, Action<string> status, CancellationToken stop,
        string? deviceId = null, int audioMode = 0, AudioApplication? application = null, bool standardFormat = false)
    {
        // Identify the optional audio stream before a device failure, just as AudioFeed does.
        await target.WriteAsync(new byte[] { AudioFeed.Tag }, stop).ConfigureAwait(false);
        if (!allowed) { await target.WriteAsync(new byte[] { 0 }, stop).ConfigureAwait(false); return; }
        var source = new Source(string.IsNullOrEmpty(deviceId) ? null : deviceId, audioMode, application, standardFormat);
        Profile profile = Profile.From(source);
        var subscriber = new Subscriber();
        Feed feed;
        lock (gate)
        {
            if (!feeds.TryGetValue(profile, out feed!))
            {
                feed = new Feed();
                feeds.Add(profile, feed);
                feed.Subscribers.Add(subscriber);
                feed.Worker = Task.Run(() => CaptureFeedAsync(profile, feed, source), CancellationToken.None);
            }
            else
            {
                feed.Subscribers.Add(subscriber);
                if (feed.Status is { } text) subscriber.Packets.Writer.TryWrite(new(null, text));
            }
        }
        try
        {
            byte[] header = await feed.Header.Task.WaitAsync(stop).ConfigureAwait(false);
            await target.WriteAsync(header.AsMemory(1), stop).ConfigureAwait(false);
            await foreach (Packet packet in subscriber.Packets.Reader.ReadAllAsync(stop).ConfigureAwait(false))
            {
                if (packet.Status is { } text) status(text);
                if (packet.Pcm is { } pcm) await target.WriteAsync(pcm, stop).ConfigureAwait(false);
            }
        }
        finally
        {
            bool last;
            lock (gate)
            {
                feed.Subscribers.Remove(subscriber);
                last = feed.Subscribers.Count == 0;
                if (last) Forget(profile, feed);
            }
            if (last)
            {
                try { await feed.Stop.CancelAsync().ConfigureAwait(false); }
                finally { await feed.Worker.ConfigureAwait(false); feed.Stop.Dispose(); }
            }
        }
    }

    private async Task CaptureFeedAsync(Profile profile, Feed feed, Source source)
    {
        Exception? failure = null;
        try
        {
            using var sink = new CaptureSink(this, feed);
            await capture(sink, source, text => Publish(feed, new(null, text)), feed.Stop.Token).ConfigureAwait(false);
            if (!feed.Header.Task.IsCompleted) throw new IOException("La captura terminó sin un formato de audio completo.");
        }
        catch (OperationCanceledException) when (feed.Stop.IsCancellationRequested)
        { feed.Header.TrySetCanceled(feed.Stop.Token); }
        catch (Exception ex) { failure = ex; feed.Header.TrySetException(ex); }
        finally
        {
            lock (gate)
            {
                Forget(profile, feed);
                foreach (Subscriber subscriber in feed.Subscribers) subscriber.Packets.Writer.TryComplete(failure);
            }
        }
    }

    private void Forget(Profile profile, Feed feed)
    {
        if (feeds.TryGetValue(profile, out Feed? current) && ReferenceEquals(current, feed)) feeds.Remove(profile);
    }

    private void Publish(Feed feed, Packet packet)
    {
        lock (gate)
        {
            if (packet.Status is { } text) feed.Status = text;
            // Each guest owns its bounded queue. A blocked write never holds up capture or other guests.
            foreach (Subscriber subscriber in feed.Subscribers) subscriber.Packets.Writer.TryWrite(packet);
        }
    }

    private sealed class CaptureSink(SharedAudioHub owner, Feed feed) : Stream
    {
        private readonly byte[] header = new byte[7];
        private int received;
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadOnlySpan<byte> pcm = buffer.Span;
            while (received < header.Length && !pcm.IsEmpty)
            {
                header[received++] = pcm[0]; pcm = pcm[1..];
                if (received == 1 && header[0] != AudioFeed.Tag) throw new IOException("Identificador de audio inválido.");
                if (received == 2 && header[1] == 0) { feed.Header.TrySetResult(header[..2]); received = header.Length; return ValueTask.CompletedTask; }
                if (received == header.Length)
                {
                    int rate = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(2));
                    if (header[1] != 1 || rate is < 8000 or > 192000 || header[6] is < 1 or > 2)
                        throw new IOException("Formato de captura de audio inválido.");
                    feed.Header.TrySetResult(header);
                }
            }
            if (!pcm.IsEmpty) owner.Publish(feed, new(pcm.ToArray()));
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

    private static Task CaptureAsync(Stream target, Source source, Action<string> status, CancellationToken stop) =>
        AudioFeed.SendAsync(target, true, status, stop, source.DeviceId, source.Mode, source.Application, source.StandardFormat);
}
