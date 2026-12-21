using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text.Json;
using RemotePlay;
using Xunit;

public class FrameAgeTests
{
    [Theory]
    [InlineData(0u)]
    [InlineData(1u)]
    [InlineData(uint.MaxValue)]
    [InlineData(0x12345678u)]
    public void MarkerSurvivesScaling(uint id)
    {
        using var source = new Bitmap(1920, 1080);
        using (Graphics g = Graphics.FromImage(source)) { g.Clear(Color.Gray); FrameAgeMarker.Draw(g, source.Size, id); }
        var smaller = new Bitmap(1280, 720);
        using (Graphics g = Graphics.FromImage(smaller)) { g.InterpolationMode = InterpolationMode.Bilinear; g.DrawImage(source, 0, 0, 1280, 720); }
        using var frame = new VideoFrame(smaller);
        Assert.True(FrameAgeMarker.TryRead(frame, out uint decoded));
        Assert.Equal(id, decoded);
    }

    [Fact]
    public void CorruptBitAndItsInverseAreRejectedByCrc()
    {
        var bitmap = new Bitmap(1280, 720);
        using (Graphics g = Graphics.FromImage(bitmap)) FrameAgeMarker.Draw(g, bitmap.Size, 123);
        int x = (int)(1280 * (1.0 / 32 + 31.5 / 128));
        foreach (double row in new[] { .5, 1.5 })
        {
            int y = (int)(720 * (1.0 / 32 + row / 32));
            Color original = bitmap.GetPixel(x, y);
            bitmap.SetPixel(x, y, original.R > 128 ? Color.Black : Color.White);
        }
        using var frame = new VideoFrame(bitmap);
        Assert.False(FrameAgeMarker.TryRead(frame, out _));
    }

    [Fact]
    public void OrdinaryImageDoesNotBecomeAMeasurement()
    {
        using var frame = new VideoFrame(new Bitmap(1280, 720));
        Assert.False(FrameAgeMarker.TryRead(frame, out _));
        var recorder = new FrameAgeRecorder(); recorder.Start();
        long now = Stopwatch.GetTimestamp();
        recorder.Decoded(frame, now); recorder.Drawn(frame, now + 1);
        using var report = JsonDocument.Parse(JsonSerializer.Serialize(recorder.Summary(1)));
        Assert.Equal(1, report.RootElement.GetProperty("InvalidMarkers").GetInt64());
        Assert.Equal(0, report.RootElement.GetProperty("MatchedDraws").GetInt32());
        Assert.Equal(JsonValueKind.Null, report.RootElement.GetProperty("SourcePaintStartToDrawnMs").GetProperty("P95").ValueKind);
        Assert.False(recorder.HasReliableCoverage);
    }

    [Fact]
    public void SameClockMeasuresSourceDecodeAndDrawWithoutCountingRepaints()
    {
        long origin = Stopwatch.GetTimestamp();
        long Tick(double ms) => origin + (long)(ms * Stopwatch.Frequency / 1000);
        var recorder = new FrameAgeRecorder(() => Tick(11)); recorder.Start();
        recorder.Publish(7, Tick(0), Tick(1));
        var bitmap = new Bitmap(1280, 720);
        using (Graphics g = Graphics.FromImage(bitmap)) FrameAgeMarker.Draw(g, bitmap.Size, 7);
        using var frame = new VideoFrame(bitmap);
        recorder.Decoded(frame, Tick(10));
        recorder.Drawn(frame, Tick(13)); recorder.Drawn(frame, Tick(15));
        Assert.Single(recorder.Samples);
        Assert.Equal(13, recorder.Samples[0].SourceToDrawnMs, 2);
        Assert.Equal(3, recorder.Samples[0].DecodedToDrawnMs, 2);
        Assert.Throws<ArgumentException>(() => recorder.Publish(7, Tick(20), Tick(21)));
    }

    [Fact]
    public void FutureSourceTimestampIsRejected()
    {
        var recorder = new FrameAgeRecorder(); recorder.Start();
        long now = Stopwatch.GetTimestamp();
        recorder.Publish(8, now + Stopwatch.Frequency, now + Stopwatch.Frequency + 1);
        var bitmap = new Bitmap(1280, 720);
        using (Graphics g = Graphics.FromImage(bitmap)) FrameAgeMarker.Draw(g, bitmap.Size, 8);
        using var frame = new VideoFrame(bitmap);
        recorder.Decoded(frame, now); recorder.Drawn(frame, now + 1);
        Assert.Empty(recorder.Samples);
        Assert.False(recorder.HasReliableCoverage);
    }

    [Fact]
    public void PartialCoverageCannotBecomeAValidLatencyReport()
    {
        long origin = Stopwatch.GetTimestamp();
        var recorder = new FrameAgeRecorder(() => origin + 30);
        recorder.Publish(5, origin, origin + 1);
        recorder.Start();
        for (int i = 0; i < 40; i++)
        {
            var bitmap = new Bitmap(256, 128);
            using (Graphics g = Graphics.FromImage(bitmap)) FrameAgeMarker.Draw(g, bitmap.Size, 5);
            using var frame = new VideoFrame(bitmap);
            recorder.Decoded(frame, origin + 10); recorder.Drawn(frame, origin + 40);
        }
        Assert.True(recorder.HasReliableCoverage);
        using var hidden = new VideoFrame(new Bitmap(256, 128));
        recorder.Decoded(hidden, origin + 10); recorder.Drawn(hidden, origin + 40);
        Assert.False(recorder.HasReliableCoverage);
    }
}
