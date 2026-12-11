using System.Buffers.Binary;
using System.Text;

namespace Highball.Net;

/// A message being written: its id first (Protocol's, past RakNet's own), then its fields, little-endian.
public sealed class MessageWriter
{
    private byte[] _buffer = new byte[512];

    public int Length { get; private set; }

    public ReadOnlySpan<byte> Bytes => _buffer.AsSpan(0, Length);

    /// A new message of an id (what was written before let go).
    public MessageWriter Begin(Message id)
    {
        Length = 0;
        return U8((byte)(Session.UserBase + (byte)id));
    }

    private Span<byte> Take(int count)
    {
        if (Length + count > _buffer.Length)
            Array.Resize(ref _buffer, Math.Max(_buffer.Length * 2, Length + count));
        var span = _buffer.AsSpan(Length, count);
        Length += count;
        return span;
    }

    public MessageWriter U8(byte value)
    {
        Take(1)[0] = value;
        return this;
    }

    public MessageWriter Bool(bool value) => U8(value ? (byte)1 : (byte)0);

    public MessageWriter I16(short value)
    {
        BinaryPrimitives.WriteInt16LittleEndian(Take(2), value);
        return this;
    }

    public MessageWriter U16(ushort value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(Take(2), value);
        return this;
    }

    public MessageWriter I32(int value)
    {
        BinaryPrimitives.WriteInt32LittleEndian(Take(4), value);
        return this;
    }

    public MessageWriter F32(float value)
    {
        BinaryPrimitives.WriteSingleLittleEndian(Take(4), value);
        return this;
    }

    public MessageWriter F64(double value)
    {
        BinaryPrimitives.WriteDoubleLittleEndian(Take(8), value);
        return this;
    }

    /// A long string: its length (to 65535 bytes of UTF-8), then them; a string, to 255.
    public MessageWriter Text(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        var count = Math.Min(bytes.Length, ushort.MaxValue);
        U16((ushort)count);
        bytes.AsSpan(0, count).CopyTo(Take(count));
        return this;
    }

    public MessageWriter Str(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        var count = Math.Min(bytes.Length, 255);
        U8((byte)count);
        bytes.AsSpan(0, count).CopyTo(Take(count));
        return this;
    }
}

/// A message being read, past its id. Reading past its end gives nothing (zeros, empty strings) rather than throwing: a message cut
/// short or made up is read as harmless.
public ref struct MessageReader(ReadOnlySpan<byte> data)
{
    private readonly ReadOnlySpan<byte> _data = data;
    private int _at = 1;

    public readonly Message Id => (Message)(_data.Length > 0 ? _data[0] - Session.UserBase : 0);

    private ReadOnlySpan<byte> Take(int count)
    {
        var start = _at;
        _at += count;
        return _at <= _data.Length ? _data.Slice(start, count) : [];
    }

    public byte U8() => Take(1) is [var b] ? b : (byte)0;

    public bool Bool() => U8() != 0;

    public short I16() => Take(2) is { Length: 2 } s ? BinaryPrimitives.ReadInt16LittleEndian(s) : (short)0;

    public ushort U16() => Take(2) is { Length: 2 } s ? BinaryPrimitives.ReadUInt16LittleEndian(s) : (ushort)0;

    public int I32() => Take(4) is { Length: 4 } s ? BinaryPrimitives.ReadInt32LittleEndian(s) : 0;

    public float F32() => Take(4) is { Length: 4 } s ? BinaryPrimitives.ReadSingleLittleEndian(s) : 0f;

    public double F64() => Take(8) is { Length: 8 } s ? BinaryPrimitives.ReadDoubleLittleEndian(s) : 0.0;

    public string Text()
    {
        var count = U16();
        return Take(count) is var s && s.Length == count ? Encoding.UTF8.GetString(s) : "";
    }

    public string Str()
    {
        var count = U8();
        return Take(count) is var s && s.Length == count ? Encoding.UTF8.GetString(s) : "";
    }
}
