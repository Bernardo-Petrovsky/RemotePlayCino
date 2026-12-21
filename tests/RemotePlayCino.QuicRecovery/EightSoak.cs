using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Quic;

namespace RemotePlay;

internal static partial class QuicRecoveryProbe
{
    // Only invoked by the NextSync probe, with a private loopback motion port.
    private static async Task<int> EightSoak(int port, int seconds)
    {
        if (port is < 1 or > 65535 || seconds is < 5 or > 86400) throw new ArgumentOutOfRangeException();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(seconds + 90));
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
        int running = 0;
        async Task Drain(QuicConnection client, int channel)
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
            await using var pair = await Pair.CreateAsync("remote-play/9");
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
            Task[] jobs = [RemoteSession.ReceivePadAsync(rx,Console.Error.WriteLine,token,new IdleTracker(0),true,true,guest,true,bridge),
                Inputs(), video.TrySendAsync(profile,vs,_=>{},Capture,token), Drain(pair.Client,8+i),
                audio.SendAsync(aus,true,_=>{},token),Drain(pair.Client,16+i)];
            try { await await Task.WhenAny(jobs); }
            catch (Exception error) when (!token.IsCancellationRequested)
            {
                Console.Error.WriteLine($"P{i+1}: {error}");
                throw;
            }
            finally
            {
                await stop.CancelAsync();
                await Task.WhenAll(jobs).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
        var players = Enumerable.Range(0,8).Select(Player).ToArray();
        try
        {
            var control = Task.Run(Console.ReadLine, token);
            while (!control.IsCompleted || counts.Min()==0 || motors.Min()==0)
            {
                await Task.Delay(1000,token);
                Console.WriteLine($"startup {control.IsCompleted} {string.Join(',',counts)} motors {string.Join(',',motors)}");
            }
            Require(await control=="READY","Expected NextSync");
            Console.WriteLine("START");
            Volatile.Write(ref running, 1);
            var elapsed=Stopwatch.StartNew();
            using var self=Process.GetCurrentProcess();
            do
            {
                await Task.Delay(Math.Min(seconds,5)*1000,token);
                self.Refresh();
                var snapshot=counts.ToArray();
                Require(snapshot.Zip(last).All(p=>p.First>p.Second),"Stalled stream");
                last=snapshot;
                Console.WriteLine($"seconds={elapsed.Elapsed.TotalSeconds:F2} echoes={last.Take(8).Sum()} min={last.Take(8).Min()} av_bytes={last.Skip(8).Sum()} motorRepliesMin={motors.Min()} maxGapMs={gaps.Max()} privateMB={self.PrivateMemorySize64/1048576} handles={self.HandleCount} threads={self.Threads.Count}");
            } while (elapsed.Elapsed.TotalSeconds<seconds);
        }
        finally
        {
            await stop.CancelAsync();
            await Task.WhenAll(players).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            foreach(var player in players) if (player.IsFaulted) Console.Error.WriteLine(player.Exception);
            Require(!players.Any(p=>p.IsFaulted),"Player fault");
        }
        Require((videos,audios,finished)==(1,1,2),"Capture leak or restart");
        Console.WriteLine("PASS 8 guests, 8 pads, 16 media streams, both captures released");
        return 0;
    }
}
