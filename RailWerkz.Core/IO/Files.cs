using System.IO.Compression;
using System.Text;

namespace RailWerkz.Core.IO;

/// Files written whole or not at all, and the game's deflated binary files (a four-byte tag, then what's in them).
public static class Files
{
    /// A file written whole: into one beside it, then moved into its place, so a crash part way leaves the old one as it was.
    public static void Replace(string path, Action<Stream> write)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var part = path + ".part";
        using (var stream = File.Create(part))
            write(stream);
        File.Move(part, path, true);
    }

    /// Text written whole (UTF-8, no byte-order mark).
    public static void ReplaceText(string path, string text) =>
        Replace(path, stream =>
        {
            var bytes = new UTF8Encoding(false).GetBytes(text);
            stream.Write(bytes);
        });

    /// A file that couldn't be read copied aside, as it was, beside it (its name with ".unreadable" and the time), so nothing written
    /// over it afterwards loses what was in it; the copy's path (none: there was no file, or it couldn't be copied).
    public static string? KeepAside(string path)
    {
        if (!File.Exists(path))
            return null;
        var aside = $"{path}.unreadable-{DateTime.Now:yyyyMMdd-HHmmss}";
        try
        {
            File.Copy(path, aside, true);
            return aside;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// A deflated file opened to read: its tag checked first.
    public static BinaryReader OpenDeflated(string path, ReadOnlySpan<byte> tag)
    {
        var reader = new BinaryReader(new ZLibStream(File.OpenRead(path), CompressionMode.Decompress));
        if (!reader.ReadBytes(tag.Length).AsSpan().SequenceEqual(tag))
        {
            reader.Dispose();
            throw new InvalidDataException($"{Path.GetFileName(path)}: not a {Encoding.ASCII.GetString(tag)} file");
        }

        return reader;
    }

    /// A deflated file written into a stream: its tag first.
    public static BinaryWriter WriteDeflated(Stream stream, ReadOnlySpan<byte> tag)
    {
        var writer = new BinaryWriter(new ZLibStream(stream, CompressionLevel.Optimal, leaveOpen: true));
        writer.Write(tag);
        return writer;
    }

    /// A deflated file created to write: its tag first.
    public static BinaryWriter CreateDeflated(string path, ReadOnlySpan<byte> tag)
    {
        var writer = new BinaryWriter(new ZLibStream(File.Create(path), CompressionLevel.Optimal));
        writer.Write(tag);
        return writer;
    }

    /// A stream's bytes read straight into a span of values.
    public static void ReadExactly<T>(this BinaryReader reader, Span<T> into) where T : unmanaged =>
        reader.BaseStream.ReadExactly(System.Runtime.InteropServices.MemoryMarshal.AsBytes(into));
}
