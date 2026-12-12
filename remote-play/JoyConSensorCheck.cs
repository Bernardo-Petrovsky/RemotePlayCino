namespace RemotePlay;

internal sealed class JoyConSensorCheck
{
    private const double StillLimit = 5 * 16; // degrees per second in wire units
    private const double TurnLimit = 15 * 16;
    private const int AllDirections = 0b111111;
    private static readonly string[] Directions = ["X+", "X−", "Y+", "Y−", "Z+", "Z−"];
    private int observed;
    private int candidate = -1;
    private TimeSpan since;
    private TimeSpan previous;

    internal bool HasMotion { get; private set; }
    internal bool Complete => HasMotion && observed == AllDirections;
    internal string Remaining => string.Join(", ", Directions.Where((_, index) => (observed & (1 << index)) == 0));

    internal void Observe(MotionSample? sample, TimeSpan elapsed)
    {
        if (elapsed - previous > TimeSpan.FromMilliseconds(250)) candidate = -1;
        previous = elapsed;
        if (sample is not { } reading)
        {
            candidate = -1;
            return;
        }

        double speed = Norm(reading.Gx, reading.Gy, reading.Gz);
        HasMotion |= speed >= TurnLimit;
        int direction = speed <= StillLimit ? GravityDirection(reading) : -1;
        if (direction != candidate)
        {
            candidate = direction;
            since = elapsed;
        }
        if (candidate >= 0 && elapsed - since >= TimeSpan.FromMilliseconds(300))
            observed |= 1 << candidate;
    }

    internal static int GravityDirection(MotionSample sample)
    {
        int x = sample.Ax, y = sample.Ay, z = sample.Az;
        double gravity = Norm(x, y, z);
        if (gravity is < (0.8 * 8192) or > (1.2 * 8192)) return -1;
        // Require the gravity vector to be within about 23 degrees of an axis.
        if (Math.Abs(x) >= gravity * 0.92) return x >= 0 ? 0 : 1;
        if (Math.Abs(y) >= gravity * 0.92) return y >= 0 ? 2 : 3;
        if (Math.Abs(z) >= gravity * 0.92) return z >= 0 ? 4 : 5;
        return -1;
    }

    private static double Norm(double x, double y, double z) => Math.Sqrt(x * x + y * y + z * z);
}
