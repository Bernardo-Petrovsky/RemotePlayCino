using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Quic;

namespace RemotePlay;

internal static partial class QuicRecoveryProbe
{
    private const long SoakStop = 0x534F414B;

    private static async Task WatchSoakJob(Task job, CancellationToken finish, CancellationToken stop)
    {
        try { await job; }
        catch (OperationCanceledException error) when (finish.IsCancellationRequested &&
            stop.IsCancellationRequested && error.CancellationToken.IsCancellationRequested)
        {
            // The capture and input workers also use linked cancellation tokens.
        }
        catch (QuicException error) when (finish.IsCancellationRequested &&
            error.QuicError == QuicError.StreamAborted && error.ApplicationErrorCode == SoakStop)
        {
            // Cancelling QUIC I/O sends the configured stream reset to the opposite endpoint.
            // Only the timer completing successfully authorizes this specific reset.
        }
    }

    private static async Task SoakShutdownRegressionAsync()
    {
        using var done = new CancellationTokenSource();
        done.Cancel();
        await WatchSoakJob(Task.FromCanceled(done.Token), done.Token, done.Token);
        var unexpected = WatchSoakJob(Task.FromException(new OperationCanceledException()), done.Token, done.Token);
        await unexpected.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        Require(unexpected.IsCanceled, "Unexpected cancellation hidden");

        // Force a pending read to observe the peer reset before its own cancellation.
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        await using var pair = await Pair.CreateAsync("remote-play/9");
        foreach (var (closing, code) in new[] { (false, SoakStop), (true, 0L), (true, SoakStop) })
        {
            using var finish = new CancellationTokenSource();
            await using var tx = await pair.Server.OpenOutboundStreamAsync(QuicStreamType.Unidirectional, deadline.Token);
            byte[] data = [1];
            await tx.WriteAsync(data, deadline.Token);
            await using var rx = await pair.Client.AcceptInboundStreamAsync(deadline.Token);
            await rx.ReadExactlyAsync(data, deadline.Token);
            var pending = WatchSoakJob(rx.ReadExactlyAsync(data, deadline.Token).AsTask(), finish.Token, deadline.Token);
            if (closing) finish.Cancel();
            tx.Abort(QuicAbortDirection.Write, code);
            try
            {
                await pending;
                Require(closing && code == SoakStop, "Se ocultó un corte inesperado.");
            }
            catch (QuicException error) when (error.QuicError == QuicError.StreamAborted &&
                error.ApplicationErrorCode == code && (!closing || code != SoakStop))
            {
                // Correct: the worker propagated the unexpected reset.
            }
        }
    }

    // Only invoked by the NextSync probe, with a private loopback motion port.
    private sealed class MemoryPad(int index, Action released) : IPadOutput
    {
        public int Slot => -1;
        public int BusRoute => 129 + index;
        public event Action<byte, byte>? Vibration;
        public void Update(PadState state)
        {
            if (state != default && state.LT != index + 1) throw new IOException("Crossed input");
            Vibration?.Invoke(state == default ? (byte)0 : (byte)(31 + index), 0);
        }
        public void Dispose() => released();
    }

    private static async Task<int> EightSoak(int port, int seconds, bool memoryOnly = false)
    {
        if (port is < 1 or > 65535 || seconds is < 5 or > 86400) throw new ArgumentOutOfRangeException();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(seconds + 90));
        using var finish = new CancellationTokenSource();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
        var token = stop.Token;
        var video = new SharedVideoHub();
        var profile = new SharedVideoHub.Profile(new Size(640,360),60,5,0,1);
        int videos = 0, audios = 0, finished = 0;
        var audio = new SharedAudioHub(async (sink, _, _, ct) =>
        {
            Interlocked.Increment(ref audios);
            try
            {
                await sink.WriteAsync(new byte[]{ AudioFeed.Tag,1,128,187,0,0,2 },ct);
                var pcm = new byte[1920];
                using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(10));
                while (await timer.WaitForNextTickAsync(ct)) await sink.WriteAsync(pcm,ct);
            }
            finally { Interlocked.Increment(ref finished); }
        });
        async Task Capture(SharedVideoHub.Feed feed, CancellationToken ct)
        {
            Interlocked.Increment(ref videos);
            try { await feed.ReadAsync(new FakeFlvSource(16), new byte[]{70,76,86,1,1,0,0,0,9,0,0,0,0}, "test", ct); }
            finally { Interlocked.Increment(ref finished); }
        }
        long[] counts = new long[24], last = new long[24], motors = new long[8], gaps = new long[8];
        bool injectPause = Environment.GetEnvironmentVariable("RPC_SOAK_PAUSE") == "1";
        int running = 0, openPads = 0;
        IPadOutput CreatePad(int index)
        {
            Interlocked.Increment(ref openPads);
            return new MemoryPad(index, () => Interlocked.Decrement(ref openPads));
        }
        int interval = int.Parse(Environment.GetEnvironmentVariable("RPC_SOAK_RECONNECT") ?? "0");
        Require(interval == 0 || (interval >= 10 && seconds >= interval + 5), "Invalid reconnect interval");
        var cuts = new CancellationTokenSource[8];
        var motorBaseline = new long[8];
        var globalFinish = finish.Token;
        var globalStop = token;
        async Task Drain(QuicConnection client, int channel, CancellationToken token)
        {
            await using var stream = await client.AcceptInboundStreamAsync(token);
            byte[] bytes = new byte[16384];
            while (await stream.ReadAsync(bytes,token) is int n && n > 0)
                Interlocked.Add(ref counts[channel],n);
            token.ThrowIfCancellationRequested();
            throw new EndOfStreamException();
        }
        async Task Player(int i)
        {
            while (true)
            {
                using var cut = cuts[i] = new CancellationTokenSource();
                using var ending = CancellationTokenSource.CreateLinkedTokenSource(globalFinish);
                using var session = CancellationTokenSource.CreateLinkedTokenSource(globalStop);
                using var registration = cut.Token.Register(() => { ending.Cancel(); session.Cancel(); });
                await Connection(i, session.Token, ending.Token);
                if (!cut.IsCancellationRequested || globalStop.IsCancellationRequested) return;
                Interlocked.Exchange(ref motorBaseline[i], motors[i]);
                Console.WriteLine($"OFFLINE {i+1}");
                await Task.Delay(450, globalStop);
            }
        }
        async Task Connection(int i, CancellationToken token, CancellationToken ending)
        {
            await using var pair = await Pair.CreateAsync("remote-play/9", SoakStop);
            using var bridge = new MotionBridge(port);
            var guest = new GuestSession($"P{i+1}","local",GuestDevices.Pad,false,true,stop);
            await using var tx = await pair.Client.OpenOutboundStreamAsync(QuicStreamType.Bidirectional,token);
            var packet = new byte[PadWire.ClientPacketSize(true,true)];
            var echo = new byte[PadWire.HostReplySize(true)];
            void Prepare(long seq)
            {
                PadState.Write(packet,new PadState(0,(byte)(i+1),(byte)(seq%16),0,0,0,0));
                BinaryPrimitives.WriteInt64LittleEndian(packet.AsSpan(PadState.PacketSize),seq);
                PadWire.WriteMotionBlock(packet.AsSpan(PadState.PacketSize+8),
                    new MotionSample(0,0,0,0,(short)(2*(i+1)),0),
                    new PadIdentity(2,i%2==0 ? JoyConSides.Left : JoyConSides.Right));
            }
            Prepare(1);
            await tx.WriteAsync(packet,token);
            await using var rx = await pair.Server.AcceptInboundStreamAsync(token);
            await using var vs = await pair.Server.OpenOutboundStreamAsync(QuicStreamType.Unidirectional,token);
            await using var aus = await pair.Server.OpenOutboundStreamAsync(QuicStreamType.Unidirectional,token);
            async Task Inputs()
            {
                using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(16));
                long prev = 0;
                int activeReports = 0;
                for (long seq=1; ;seq++)
                {
                    if (seq>1)
                    {
                        await timer.WaitForNextTickAsync(token);
                        if (injectPause && i == 0 && Volatile.Read(ref running) == 1 && ++activeReports == 100)
                            await Task.Delay(350, token);
                        Prepare(seq);
                        await tx.WriteAsync(packet,token);
                    }
                    while (true)
                    {
                        await tx.ReadExactlyAsync(echo,token);
                        var reply = PadWire.ReadReply(echo);
                        Require(reply.Right==0 && (reply.Left==0 || reply.Left==31+i),"Motor crossed routes");
                        if (reply.Left!=0) Interlocked.Increment(ref motors[i]);
                        if (reply.Stamp==0) continue;
                        Require(reply.Stamp==seq && reply.Devices.HasFlag(GuestDevices.Pad), $"P{i+1}: invalid echo/pad");
                        break;
                    }
                    long now = Stopwatch.GetTimestamp();
                    if (prev!=0) gaps[i]=Math.Max(gaps[i],(long)Stopwatch.GetElapsedTime(prev,now).TotalMilliseconds);
                    prev=now;
                    Interlocked.Increment(ref counts[i]);
                }
            }
            Task[] jobs = [RemoteSession.ReceivePadAsync(rx,Console.Error.WriteLine,token,new IdleTracker(0),true,true,guest,true,bridge,
                memoryOnly ? () => CreatePad(i) : null),
                Inputs(), video.TrySendAsync(profile,vs,_=>{},Capture,token), Drain(pair.Client,8+i,token),
                audio.SendAsync(aus,true,_=>{},token),Drain(pair.Client,16+i,token)];
            var monitored = jobs.Select(job => WatchSoakJob(job, ending, token)).ToArray();
            Task first = await Task.WhenAny(monitored);
            bool premature = !token.IsCancellationRequested;
            if (premature) await stop.CancelAsync();
            // Observe all six tasks, including failures that lost the race with cancellation.
            var all = Task.WhenAll(monitored);
            await all.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (all.Exception is { } errors)
                throw new InvalidOperationException($"P{i+1}: QUIC worker failed", errors);
            if (ending.IsCancellationRequested)
                Require(all.IsCompletedSuccessfully, $"P{i+1}: unexpected cancellation in job {Array.FindIndex(monitored, t => t.IsCanceled)}");
            Require(!premature, $"P{i+1}: stream ended early (job {Array.IndexOf(monitored, first)})");
        }
        var players = Enumerable.Range(0,8).Select(Player).ToArray();
        try
        {
            var control = Task.Run(Console.ReadLine, token);
            while (!control.IsCompleted || counts.Min()==0 || motors.Min()==0)
            {
                foreach (var player in players)
                    if (player.IsCompleted)
                    {
                        await player;
                        throw new InvalidOperationException("Player exited during startup");
                    }
                await Task.Delay(1000,token);
                Console.WriteLine($"startup {control.IsCompleted} {string.Join(',',counts)} motors {string.Join(',',motors)}");
            }
            Require(await control=="READY","Expected NextSync");
            Console.WriteLine("START");
            Volatile.Write(ref running, 1);
            var elapsed=Stopwatch.StartNew();
            using var self=Process.GetCurrentProcess();
            int round = 0;
            int pending = -1;
            do
            {
                await Task.Delay(Math.Min(seconds,5)*1000,token);
                self.Refresh();
                var snapshot=counts.ToArray();
                Require(snapshot.Zip(last).All(p=>p.First>p.Second),"Stalled stream");
                if (pending >= 0)
                {
                    Require(motors[pending] > Interlocked.Read(ref motorBaseline[pending]), $"P{pending+1}: no vibration after reconnect");
                    Console.WriteLine($"REJOIN {pending+1}");
                    pending = -1;
                }
                if (interval > 0 && elapsed.Elapsed.TotalSeconds >= interval * (round + 1)
                    && elapsed.Elapsed.TotalSeconds < seconds - 4)
                {
                    pending = round++ % 8;
                    Console.WriteLine($"CUT {pending+1}");
                    cuts[pending].Cancel();
                }
                last=snapshot;
                Console.WriteLine($"seconds={elapsed.Elapsed.TotalSeconds:F2} echoes={last.Take(8).Sum()} min={last.Take(8).Min()} av_bytes={last.Skip(8).Sum()} motorRepliesMin={motors.Min()} maxGapMs={gaps.Max()} privateMB={self.PrivateMemorySize64/1048576} handles={self.HandleCount} threads={self.Threads.Count}");
            } while (elapsed.Elapsed.TotalSeconds<seconds);
            token.ThrowIfCancellationRequested();
            Require(pending < 0 && round == (interval == 0 ? 0 : (seconds - 5) / interval), "Incomplete reconnect schedule");
            finish.Cancel();
        }
        finally
        {
            await stop.CancelAsync();
            Task allPlayers = Task.WhenAll(players);
            await allPlayers.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            Require(allPlayers.IsCompleted, "QUIC shutdown timeout");
            foreach(var player in players) if (player.IsFaulted) Console.Error.WriteLine(player.Exception);
            Require(!players.Any(p=>p.IsFaulted),"Player fault");
            if (finish.IsCancellationRequested)
                Require(allPlayers.IsCompletedSuccessfully, "Unexpected player cancellation");
        }
        Require(openPads == 0, "Leaked memory pads");
        Require((videos,audios,finished)==(1,1,2),"Capture leak or restart");
        Console.WriteLine("PASS 8 guests, 8 pads, 16 media streams, both captures released");
        return 0;
    }
}
