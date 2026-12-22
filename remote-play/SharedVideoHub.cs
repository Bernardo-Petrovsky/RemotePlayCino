using System.Buffers;
using System.Buffers.Binary;
using System.Threading.Channels;
using System.Diagnostics;

namespace RemotePlay;

internal sealed class SharedVideoHub
{
    // Over the internet a write can stall for 2-3 s without the guest being gone.
    private static readonly TimeSpan WriteStallLimit = TimeSpan.FromSeconds(25);

    private readonly Lock gate = new();
    private readonly Dictionary<Profile, Feed> feeds = [];

    internal readonly record struct Profile(Size Size, int Fps, int Mbps, int Display, int Encoder, NvidiaCapture Capture = NvidiaCapture.Automatic);

    internal async Task<bool> TrySendAsync(Profile profile, Stream video, Action<string> status,
        Func<Feed, CancellationToken, Task> capture, CancellationToken stop, TimeSpan? writeStallLimit = null,
        Action? abortWriteOnStall = null, Action? trackSentFrames = null, Action? sentFrame = null,
        UploadMeter? upload = null)
    {
        TimeSpan writeLimit = writeStallLimit ?? WriteStallLimit;
        var subscriber = new Subscriber { Upload = upload };
        Feed feed;
        lock (gate)
        {
            if (!feeds.TryGetValue(profile, out feed!))
            {
                feed = new Feed(gate, profile);
                feeds.Add(profile, feed);
                feed.Subscribers.Add(subscriber);
                feed.Worker = Task.Run(() => CaptureAsync(profile, feed, capture), CancellationToken.None);
            }
            else
                feed.Subscribers.Add(subscriber);
        }

        try
        {
            if (!await subscriber.Packets.Reader.WaitToReadAsync(stop))
            {
                if (feed.Interruption is not null)
                    throw new VideoCaptureInterruptedException(feed.Interruption);
                return false;
            }

            var header = new byte[5];
            header[0] = VideoFeed.SharedH264;
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(1), (ushort)profile.Size.Width);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(3), (ushort)profile.Size.Height);
            await using var progress = new VideoTransferMonitor("envío QUIC", Describe(profile), stop,
                stall: PerformanceMetrics.Stall.Send);
            using var writing = CancellationTokenSource.CreateLinkedTokenSource(stop);
            using var aborting = writing.Token.Register(() =>
            {
                if (stop.IsCancellationRequested || abortWriteOnStall is null) return;
                try { abortWriteOnStall(); }
                catch (ObjectDisposedException) { /* The stream already closed. */ }
                catch (IOException) { /* The connection already closed. */ }
            });
            await WriteAsync(header);
            status(feed.Codec);
            trackSentFrames?.Invoke();
            await foreach (Packet packet in subscriber.Packets.Reader.ReadAllAsync(stop))
            {
                // If the write fails, QUIC may still be reading this memory: it's left to the garbage collector.
                await WriteAsync(packet.Data.Memory);
                upload?.Sent(packet.Data.Length);
                packet.Data.Release();
                if (packet.HasFrame) sentFrame?.Invoke();
            }
            throw new VideoCaptureInterruptedException(feed.Interruption);

            async ValueTask WriteAsync(ReadOnlyMemory<byte> packet)
            {
                writing.CancelAfter(writeLimit);
                try
                {
                    // Canceling WriteAsync itself resets QUIC with the default code (0).
                    // For recoverable channels, send the replacement code first instead.
                    await progress.WriteAsync(video, packet, abortWriteOnStall is null ? writing.Token : stop);
                }
                catch (Exception ex) when (!stop.IsCancellationRequested && writing.IsCancellationRequested &&
                    ex is IOException or OperationCanceledException)
                {
                    throw new VideoSendStalledException(writeLimit, ex);
                }
                finally { writing.CancelAfter(Timeout.InfiniteTimeSpan); }
            }
        }
        catch (OperationCanceledException ex) when (!stop.IsCancellationRequested)
        {
            throw new VideoSendStalledException(writeLimit, ex);
        }
        finally
        {
            bool last;
            lock (gate)
            {
                feed.Subscribers.Remove(subscriber);
                while (subscriber.Packets.Reader.TryRead(out Packet pending))
                    pending.Data.Release();
                last = feed.Subscribers.Count == 0;
                if (last)
                    Forget(profile, feed);
            }
            if (last)
            {
                try { await feed.Stop.CancelAsync(); }
                finally
                {
                    await feed.Worker;
                    feed.Stop.Dispose();
                }
            }
        }
    }

    private async Task CaptureAsync(Profile profile, Feed feed, Func<Feed, CancellationToken, Task> capture)
    {
        try { await capture(feed, feed.Stop.Token); }
        catch (OperationCanceledException) when (feed.Stop.IsCancellationRequested) { /* Last guest left. */ }
        catch (Exception ex)
        {
            feed.Interruption = ex;
            ConnectionLog.Write("Anfitrión", "Captura de video compartida", ex);
            Trace.Note($"Captura compartida terminada. {ex.Message}");
        }
        finally
        {
            lock (gate)
            {
                Forget(profile, feed);
                foreach (Subscriber subscriber in feed.Subscribers)
                    subscriber.Packets.Writer.TryComplete();
            }
        }
    }

    private void Forget(Profile profile, Feed feed)
    {
        if (feeds.TryGetValue(profile, out Feed? current) && ReferenceEquals(current, feed))
            feeds.Remove(profile);
    }

    internal readonly record struct Packet(FrameBuffer Data, bool HasFrame, bool StartsStream = false);

    /// <summary>
    /// One encoded packet in reusable memory. The capture and every guest's queue hold a reference;
    /// the memory goes back to the pool when the last one releases it.
    /// </summary>
    internal sealed class FrameBuffer(int length)
    {
        private readonly byte[] array = ArrayPool<byte>.Shared.Rent(length);
        private int references = 1;

        internal Memory<byte> Memory => array.AsMemory(0, length);
        internal Span<byte> Span => array.AsSpan(0, length);
        internal int Length => length;

        internal static FrameBuffer Join(params ReadOnlySpan<ReadOnlyMemory<byte>> parts)
        {
            int total = 0;
            foreach (ReadOnlyMemory<byte> part in parts) total += part.Length;
            var joined = new FrameBuffer(total);
            int offset = 0;
            foreach (ReadOnlyMemory<byte> part in parts)
            {
                part.CopyTo(joined.Memory[offset..]);
                offset += part.Length;
            }
            return joined;
        }

        internal void Retain() => Interlocked.Increment(ref references);

        internal void Release()
        {
            int left = Interlocked.Decrement(ref references);
            if (left == 0)
                ArrayPool<byte>.Shared.Return(array);
            else if (left < 0)
                throw new InvalidOperationException("El paquete de video ya se había liberado.");
        }
    }

    internal sealed class Subscriber
    {
        // A decoder may take several hundred milliseconds to start. A full queue resumes at a keyframe.
        internal Channel<Packet> Packets { get; } = Channel.CreateBounded<Packet>(new BoundedChannelOptions(64)
            { SingleReader = false, SingleWriter = true, FullMode = BoundedChannelFullMode.Wait });
        internal bool Started;
        internal UploadMeter? Upload { get; init; }

        // The queue holds its own reference before the reader can see the packet.
        internal bool TryAdd(Packet packet)
        {
            packet.Data.Retain();
            if (Packets.Writer.TryWrite(packet)) return true;
            packet.Data.Release();
            return false;
        }

        internal bool WaitingForKeyframe = true;

        internal void Skip()
        {
            PerformanceMetrics.SendDrop();
            Upload?.Skipped();
        }

        // Only skip a backlog at an independently decodable frame. If the reader
        // hasn't taken the FLV header yet, the replacement must include it.
        internal void CatchUp(int fps)
        {
            if (Packets.Reader.Count < Math.Max(3, fps / 10) && !WaitingForKeyframe)
                return;
            while (Packets.Reader.TryRead(out var old))
            {
                if (old.StartsStream) Started = false;
                if (old.HasFrame) Skip();
                old.Data.Release();
            }
            WaitingForKeyframe = true;
        }
    }

    private static string Describe(Profile profile) =>
        $"{profile.Size.Width}x{profile.Size.Height}, {profile.Fps} FPS, {profile.Mbps} Mbps";

    internal sealed class Feed(Lock gate, Profile profile)
    {
        private const int TagHeaderSize = 11;
        private const int MaxTagBytes = 4 * 1024 * 1024;
        internal List<Subscriber> Subscribers { get; } = [];
        internal CancellationTokenSource Stop { get; } = new();
        internal Task Worker { get; set; } = Task.CompletedTask;
        internal Exception? Interruption { get; set; }
        internal string Codec { get; private set; } = "H.264";

        // FFmpeg writes an FLV header, the AVC configuration and complete video tags.
        // Each new viewer starts at a live keyframe with the latest decoder configuration.
        internal async Task ReadAsync(Stream source, ReadOnlyMemory<byte> prefix, string codec, CancellationToken stop,
            Action? interruptCapture = null)
        {
            await using var progress = new VideoTransferMonitor("captura FFmpeg", $"{codec}; {Describe(profile)}", stop,
                interruptCapture: interruptCapture);
            var header = new byte[13];
            await ReadExactlyAsync(header);
            if (!header.AsSpan(0, 4).SequenceEqual("FLV\u0001"u8) || BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(5)) != 9)
                throw new IOException("Encabezado FLV inválido del codificador.");
            Codec = codec + " · compartido";
            byte[]? config = null;
            var tagHeader = new byte[TagHeaderSize];
            long previousFrame = 0, nextReport = 0, frameNumber = 0;
            TimeSpan longestGap = TimeSpan.Zero;
            int gapCount = 0;
            uint previousPts = 0;
            TimeSpan warningGap = TimeSpan.FromMilliseconds(Math.Max(50, 3000.0 / profile.Fps));
            while (!stop.IsCancellationRequested)
            {
                await ReadExactlyAsync(tagHeader);
                int size = tagHeader[1] << 16 | tagHeader[2] << 8 | tagHeader[3];
                if (size > MaxTagBytes)
                    throw new IOException("El codificador produjo un paquete de video demasiado grande.");
                var tag = new FrameBuffer(TagHeaderSize + size + sizeof(uint));
                tagHeader.CopyTo(tag.Memory);
                await ReadExactlyAsync(tag.Memory[TagHeaderSize..]);
                Accept(tag, size);
                tag.Release();
            }

            void Accept(FrameBuffer packet, int size)
            {
                Span<byte> tag = packet.Span;
                if (tag[0] != 9 || size < 5 || (tag[TagHeaderSize] & 0x0f) != 7)
                    return;
                if (tag[TagHeaderSize + 1] == 0)
                {
                    config = tag.ToArray();
                    Publish(header, config, packet, false, configuration: true);
                }
                else if (config is not null && tag[TagHeaderSize + 1] == 1)
                {
                    long now = Stopwatch.GetTimestamp();
                    uint pts = ((uint)tagHeader[7] << 24) | ((uint)tagHeader[4] << 16) |
                        ((uint)tagHeader[5] << 8) | tagHeader[6];
                    bool keyframe = (tag[TagHeaderSize] >> 4) == 1;
                    frameNumber++;
                    TimeSpan gap = previousFrame == 0 ? TimeSpan.Zero : Stopwatch.GetElapsedTime(previousFrame, now);
                    PerformanceMetrics.RecordEncoded(gap);
                    if (gap >= warningGap)
                    {
                        PerformanceMetrics.CaptureGap();
                        gapCount++;
                        if (gap > longestGap) longestGap = gap;
                        if (now >= nextReport)
                        {
                            string warning = $"Anfitrión · intervalo a la salida de FFmpeg antes de QUIC: {gap.TotalMilliseconds:0.0} ms; " +
                                $"{Describe(profile)}; cuadro={frameNumber}; PTS anterior={previousPts} ms, actual={pts} ms; " +
                                $"paquete={tag.Length} bytes; clave={keyframe}; intervalos largos={gapCount}; máximo del tramo={longestGap.TotalMilliseconds:0.0} ms.";
                            ThreadPool.QueueUserWorkItem(static text => ConnectionLog.Note(text), warning, preferLocal: false);
                            nextReport = now + 5 * Stopwatch.Frequency;
                            gapCount = 0;
                            longestGap = TimeSpan.Zero;
                        }
                    }
                    previousFrame = now;
                    previousPts = pts;
                    Publish(header, config, packet, keyframe, configuration: false);
                }
            }

            async ValueTask ReadExactlyAsync(Memory<byte> destination)
            {
                int buffered = Math.Min(destination.Length, prefix.Length);
                prefix[..buffered].CopyTo(destination);
                prefix = prefix[buffered..];
                await progress.ReadExactlyAsync(source, destination[buffered..], stop);
            }
        }

        private void Publish(byte[] header, byte[] config, FrameBuffer tag, bool keyframe, bool configuration)
        {
            lock (gate)
            {
                FrameBuffer? initial = null;
                FrameBuffer? resume = null;
                foreach (Subscriber subscriber in Subscribers)
                {
                    if (keyframe && !configuration) subscriber.CatchUp(profile.Fps);
                    if (subscriber.WaitingForKeyframe)
                    {
                        if (!keyframe || configuration)
                            continue;
                        FrameBuffer start = subscriber.Started
                            ? resume ??= FrameBuffer.Join(config, tag.Memory)
                            : initial ??= FrameBuffer.Join(header, config, tag.Memory);
                        if (subscriber.TryAdd(new Packet(start, true, !subscriber.Started)))
                        {
                            subscriber.Started = true;
                            subscriber.WaitingForKeyframe = false;
                        }
                    }
                    else if (!subscriber.TryAdd(new Packet(tag, !configuration)))
                    {
                        subscriber.Skip();
                        subscriber.WaitingForKeyframe = true;
                    }
                }
                initial?.Release();
                resume?.Release();
            }
        }
    }
}
