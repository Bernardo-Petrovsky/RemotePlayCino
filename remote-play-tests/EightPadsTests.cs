using RemotePlay;
using System.Diagnostics;
using System.IO.Pipes;
using Xunit;

public class EightPadsTests
{
    [Fact]
    public async Task SilenceWithoutGamepadReleasesDesktopButNeverRestoresRevokedPermissions()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var guest = new GuestSession("test", "", GuestDevices.Desktop, true, true, stop);
        var release = new TaskCompletionSource<GuestDevices>(TaskCreationOptions.RunContinuationsAsynchronously);
        guest.Revoked += devices => release.TrySetResult(devices);
        string pipe = "rpc-test-" + Guid.NewGuid().ToString("N");
        using var receiver = new NamedPipeServerStream(pipe, PipeDirection.In, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var sender = new NamedPipeClientStream(".", pipe, PipeDirection.Out, PipeOptions.Asynchronous);
        await Task.WhenAll(receiver.WaitForConnectionAsync(stop.Token), sender.ConnectAsync(stop.Token));
        var received = RemoteSession.ReceivePadAsync(receiver, _ => {}, stop.Token, new IdleTracker(0), false, true, guest, false);
        try
        {
            await sender.WriteAsync(new byte[PadState.PacketSize], stop.Token);
            Assert.Equal(GuestDevices.Desktop, await release.Task.WaitAsync(stop.Token));
            lock (guest.Gate) Assert.True(guest.InputPaused);
            guest.SetPermission(GuestDevices.Mouse, false);
            await sender.WriteAsync(new byte[PadState.PacketSize], stop.Token);
            while (true)
            {
                lock (guest.Gate) if (!guest.InputPaused) break;
                await Task.Delay(5, stop.Token);
            }
            Assert.Equal(GuestDevices.Keyboard, guest.Permissions);
        }
        finally
        {
            await stop.CancelAsync();
            sender.Dispose();
            try { await received.WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (Exception ex) when (ex is OperationCanceledException or IOException) { }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StalledPadReturnsToNeutralAndRecoversOnSameSlot(bool unplug)
    {
        if (Environment.GetEnvironmentVariable("REMOTEPLAY_TEST_EIGHT_VIRTUAL_PADS") != "1") return;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var guest = new GuestSession("test", "", GuestDevices.Pad, false, true, stop);
        string pipe = "rpc-test-" + Guid.NewGuid().ToString("N");
        using var receiver = new NamedPipeServerStream(pipe, PipeDirection.In, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var sender = new NamedPipeClientStream(".", pipe, PipeDirection.Out, PipeOptions.Asynchronous);
        await Task.WhenAll(receiver.WaitForConnectionAsync(stop.Token), sender.ConnectAsync(stop.Token));
        var received = RemoteSession.ReceivePadAsync(receiver, _ => { }, stop.Token, new IdleTracker(0), false, true, guest, false);
        var packet = new byte[PadState.PacketSize];
        var held = new PadState(0, 0, 0, 1234, 0, 0, 0);
        PadState.Write(packet, held);
        int slot = -1;
        try
        {
            do
            {
                await sender.WriteAsync(packet, stop.Token);
                await Task.Delay(15, stop.Token);
                slot = Enumerable.Range(0,4).FirstOrDefault(i => VirtualPad.IsOwnSlot(i) && XInput.Poll(i) == held, -1);
            } while (slot < 0);
            var elapsed = Stopwatch.StartNew();
            while (XInput.Poll(slot) != default(PadState) && elapsed.ElapsedMilliseconds < 600)
                await Task.Delay(5, stop.Token);
            Assert.Equal(default(PadState), XInput.Poll(slot));
            Assert.True(VirtualPad.IsOwnSlot(slot));
            Assert.False(received.IsCompleted);
            if (unplug)
            {
                await sender.WriteAsync(new byte[PadState.PacketSize], stop.Token);
                while (VirtualPad.IsOwnSlot(slot)) await Task.Delay(5, stop.Token);
                Assert.False(received.IsCompleted);
            }
            await sender.WriteAsync(packet, stop.Token);
            for (int n = 0; n < (unplug ? 600 : 20) && XInput.Poll(slot) != held; n++)
            {
                if (unplug) await sender.WriteAsync(packet, stop.Token);
                await Task.Delay(5, stop.Token);
            }
            Assert.Equal(held, XInput.Poll(slot));
        }
        finally
        {
            await stop.CancelAsync();
            sender.Dispose();
            try { await received.WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (Exception ex) when (ex is OperationCanceledException or IOException) { }
        }
    }

    [Fact]
    public async Task EightVirtualXboxPadsConnectWhenExplicitlyRequested()
    {
        // Guests 5-8 get no XInput slot; NextSync reads them from the xusb driver.
        if(Environment.GetEnvironmentVariable("REMOTEPLAY_TEST_EIGHT_VIRTUAL_PADS")!="1") return;
        var pads=new List<VirtualPad>();
        try
        {
            for(int i=0;i<8;i++)
            {
                var pad=new VirtualPad();pads.Add(pad);
                pad.Update(default);
            }
            Assert.Equal(8,pads.Count);
            Assert.All(pads, pad => Assert.InRange(pad.BusRoute, 129, 255));
            Assert.Equal(8, pads.Select(pad => pad.BusRoute).Distinct().Count());
            if (int.TryParse(Environment.GetEnvironmentVariable("NEXTSYNC_TEST_PORT"), out int port))
            {
                using var bridge = new MotionBridge(port);
                var feedback = new int[8];
                for (int i = 0; i < pads.Count; i++)
                {
                    int player = i;
                    pads[i].Vibration += (large, small) =>
                    {
                        if (large == player + 31 && small == 0) Interlocked.Exchange(ref feedback[player], 1);
                    };
                }
                for (int tick = 0; tick < 200 && feedback.Sum() < 8; tick++)
                {
                    for (int i = 0; i < pads.Count; i++)
                    {
                        int route = pads[i].BusRoute;
                        bridge.SendIdentity(route, new PadIdentity(2, i % 2 == 0 ? JoyConSides.Left : JoyConSides.Right));
                        bridge.Send(route, new MotionSample(0,0,0,0,(short)((i+1)*2),0));
                    }
                    await Task.Delay(40);
                }
                Assert.Equal(8, feedback.Sum());
            }
        }
        finally
        {
            foreach(var pad in pads)pad.Dispose();
        }
    }

    [Fact]
    public void EightGuestsFitTheHost()
    {
        using var stop = new CancellationTokenSource();
        var guests = Enumerable.Range(0,GuestSession.Limit).Select(i=>new GuestSession($"P{i}","",GuestDevices.Pad,false,true,stop)).ToArray();
        Assert.Equal(8,guests.Length);
    }

    [Fact]
    public void FourGuestVideoSafeguardStillAppliesWithEightGuestCapacity()
    {
        var limit=new LocalVideoLimit();
        for(int i=0;i<3;i++)limit.Join();
        Assert.False(limit.Snapshot().Limited);
        limit.Join();Assert.True(limit.Snapshot().Limited);
        for(int i=0;i<4;i++)limit.Join();
        Assert.True(limit.Snapshot().Limited);
        for(int i=0;i<5;i++)limit.Leave();
        Assert.False(limit.Snapshot().Limited);
    }
}
