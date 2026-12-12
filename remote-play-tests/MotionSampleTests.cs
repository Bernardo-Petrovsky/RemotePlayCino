using RemotePlay;
using Xunit;

public class MotionSampleTests
{
    [Fact]
    public void Write_Read_RoundTrip()
    {
        var sample = new MotionSample(16, -16, 32767, 0, 8192, -8192);
        var buffer = new byte[MotionSample.WireSize];
        MotionSample.Write(buffer, sample);
        Assert.Equal(sample, MotionSample.Read(buffer));
    }

    [Fact]
    public void Write_Null_ReadsNull()
    {
        var buffer = new byte[MotionSample.WireSize];
        Array.Fill(buffer, (byte)0xff);
        MotionSample.Write(buffer, null);
        Assert.Null(MotionSample.Read(buffer));
    }

    [Fact]
    public void FromSdl_UnitConversion() =>
        Assert.Equal(new MotionSample(16, 0, 0, 0, 8192, 0),
            MotionSample.FromSdl([MathF.PI / 180, 0, 0], [0, 9.80665f, 0]));

    [Fact]
    public void FromSdl_Clamps() =>
        Assert.Equal(short.MaxValue, MotionSample.FromSdl([1000f, 0, 0], [0, 0, 0]).Gx);

    [Fact]
    public void FromSdl_NaN_BecomesZero() =>
        Assert.Equal(0, MotionSample.FromSdl([float.NaN, 0, 0], [0, 0, 0]).Gx);

    [Fact]
    public void WithoutGyroBias_SubtractsGyroOnly() =>
        Assert.Equal(new MotionSample(5, -10, 0, 100, 200, 300),
            new MotionSample(15, -5, 7, 100, 200, 300).WithoutGyroBias(new MotionSample(10, 5, 7, 1, 2, 3)));

    [Fact]
    public void WithoutGyroBias_Clamps() =>
        Assert.Equal(short.MinValue, new MotionSample(short.MinValue, 0, 0, 0, 0, 0)
            .WithoutGyroBias(new MotionSample(100, 0, 0, 0, 0, 0)).Gx);

    [Fact]
    public void Average_IsPerAxisMean() =>
        Assert.Equal(new MotionSample(2, 0, -2, 10, 10, 10),
            MotionSample.Average([new MotionSample(0, 0, 0, 10, 10, 10), new MotionSample(4, 0, -4, 10, 10, 10)]));
}
