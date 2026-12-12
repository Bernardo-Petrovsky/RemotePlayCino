using RemotePlay;
using Xunit;

public class EightPadsTests
{
    [Fact]
    public void EightVirtualXboxPadsConnectWhenExplicitlyRequested()
    {
        // Guests 5-8 get no XInput slot; NextSync reads them from the xusb driver.
        if(Environment.GetEnvironmentVariable("REMOTEPLAY_TEST_EIGHT_VIRTUAL_PADS")!="1") return;
        var pads=new List<VirtualPad>();
        try
        {
            for(int i=0;i<8;i++)
            {
                var pad=new VirtualPad();pads.Add(pad);
                pad.Update(new PadState((ushort)PadButtons.A,0,0,(short)(1000*(i+1)),0,0,0));
            }
            Assert.Equal(8,pads.Count);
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
