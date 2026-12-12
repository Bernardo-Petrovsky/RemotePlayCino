using System.Buffers.Binary;

namespace RemotePlay;

// Gyroscope and accelerometer reading in the raw units of a DualShock 4: gyro 1/16 degree per second, accelerometer 1/8192 g.
internal readonly record struct MotionSample(short Gx, short Gy, short Gz, short Ax, short Ay, short Az)
{
    internal const int WireSize = 13;
    private static readonly float GyroUnitsPerRadian = 180f / MathF.PI * 16f;
    private static readonly float AccelUnitsPerMetre = 8192f / 9.80665f;

    internal static void Write(Span<byte> destination, MotionSample? sample)
    {
        if (destination.Length < WireSize)
            throw new ArgumentException("Buffer too small for a motion sample.", nameof(destination));
        if (sample is not { } value)
        {
            destination[..WireSize].Clear();
            return;
        }
        destination[0] = 1;
        BinaryPrimitives.WriteInt16LittleEndian(destination[1..], value.Gx);
        BinaryPrimitives.WriteInt16LittleEndian(destination[3..], value.Gy);
        BinaryPrimitives.WriteInt16LittleEndian(destination[5..], value.Gz);
        BinaryPrimitives.WriteInt16LittleEndian(destination[7..], value.Ax);
        BinaryPrimitives.WriteInt16LittleEndian(destination[9..], value.Ay);
        BinaryPrimitives.WriteInt16LittleEndian(destination[11..], value.Az);
    }

    internal static MotionSample? Read(ReadOnlySpan<byte> source)
    {
        if (source.Length < WireSize)
            throw new ArgumentException("Buffer too small for a motion sample.", nameof(source));
        if ((source[0] & 1) == 0)
            return null;
        return new MotionSample(
            BinaryPrimitives.ReadInt16LittleEndian(source[1..]), BinaryPrimitives.ReadInt16LittleEndian(source[3..]),
            BinaryPrimitives.ReadInt16LittleEndian(source[5..]), BinaryPrimitives.ReadInt16LittleEndian(source[7..]),
            BinaryPrimitives.ReadInt16LittleEndian(source[9..]), BinaryPrimitives.ReadInt16LittleEndian(source[11..]));
    }

    // SDL reports gyro in rad/s and acceleration in m/s². The axis order is the identity until it is checked on real controllers.
    internal static MotionSample FromSdl(ReadOnlySpan<float> gyroRadPerSecond, ReadOnlySpan<float> accelMetresPerSecond2)
    {
        if (gyroRadPerSecond.Length < 3 || accelMetresPerSecond2.Length < 3)
            throw new ArgumentException("Three axes are required.");
        return new MotionSample(
            Scale(gyroRadPerSecond[0], GyroUnitsPerRadian), Scale(gyroRadPerSecond[1], GyroUnitsPerRadian),
            Scale(gyroRadPerSecond[2], GyroUnitsPerRadian), Scale(accelMetresPerSecond2[0], AccelUnitsPerMetre),
            Scale(accelMetresPerSecond2[1], AccelUnitsPerMetre), Scale(accelMetresPerSecond2[2], AccelUnitsPerMetre));
    }

    // A lone Joy-Con is read as a vertical controller but held sideways. Turn both sensors a quarter turn about the
    // axis through its face, the same turn ToHorizontal gives its stick, so tilting it matches how it is held.
    internal MotionSample ToHorizontal(bool left) => left
        ? new MotionSample(Negate(Gy), Gx, Gz, Negate(Ay), Ax, Az)
        : new MotionSample(Gy, Negate(Gx), Gz, Ay, Negate(Ax), Az);

    private static short Negate(short value) => value == short.MinValue ? short.MaxValue : (short)-value;

    // Subtracts a resting gyroscope reading (the bias) from this one; the accelerometer is left as it is.
    internal MotionSample WithoutGyroBias(MotionSample bias) =>
        this with { Gx = Subtract(Gx, bias.Gx), Gy = Subtract(Gy, bias.Gy), Gz = Subtract(Gz, bias.Gz) };

    internal static MotionSample Average(IReadOnlyList<MotionSample> samples)
    {
        if (samples.Count == 0) throw new ArgumentException("At least one sample is required.", nameof(samples));
        return new MotionSample(
            Mean(samples, s => s.Gx), Mean(samples, s => s.Gy), Mean(samples, s => s.Gz),
            Mean(samples, s => s.Ax), Mean(samples, s => s.Ay), Mean(samples, s => s.Az));
    }

    private static short Mean(IReadOnlyList<MotionSample> samples, Func<MotionSample, short> axis) =>
        (short)Math.Round(samples.Average(sample => (double)axis(sample)));

    private static short Subtract(short value, short bias) => (short)Math.Clamp(value - bias, short.MinValue, short.MaxValue);

    private static short Scale(float value, float factor) =>
        float.IsNaN(value) ? (short)0 : (short)Math.Clamp(MathF.Round(value * factor), short.MinValue, short.MaxValue);
}
