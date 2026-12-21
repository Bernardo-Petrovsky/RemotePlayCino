namespace RemotePlay;
internal sealed class FakeFlvSource(int delayMs = 2) : Stream
{
    private byte[] tag = Tag(true);
    private int offset;
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (offset == 0) await Task.Delay(delayMs, cancellationToken);
        int count = Math.Min(buffer.Length, tag.Length - offset);
        tag.AsMemory(offset, count).CopyTo(buffer);
        offset += count;
        if (offset == tag.Length) { tag = Tag(false); offset = 0; }
        return count;
    }
    private static byte[] Tag(bool config)
    {
        byte[] data = new byte[20];
        data[0] = 9; data[3] = 5; data[11] = 0x17; data[12] = config ? (byte)0 : (byte)1;
        return data;
    }
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Flush() => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
