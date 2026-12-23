using System.Buffers.Binary;
using System.IO;

namespace QuickClip.Engine;

public static class Mp4
{
    /// <summary>Exact length in seconds, read from the file header. Windows' own player rounds to whole seconds.</summary>
    public static double? ReadLength(string path)
    {
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var end = f.Length;
            Span<byte> head = stackalloc byte[32];
            while (f.Position + 8 <= end)
            {
                var start = f.Position;
                f.ReadExactly(head[..8]);
                long size = BinaryPrimitives.ReadUInt32BigEndian(head);
                var type = head[4..8];
                if (size == 1)
                {
                    f.ReadExactly(head[8..16]);
                    size = BinaryPrimitives.ReadInt64BigEndian(head[8..]);
                }
                if (type.SequenceEqual("moov"u8)) continue; // step inside
                if (type.SequenceEqual("mvhd"u8))
                {
                    f.ReadExactly(head);
                    var (scale, length) = head[0] == 1
                        ? (BinaryPrimitives.ReadUInt32BigEndian(head[20..]), BinaryPrimitives.ReadUInt64BigEndian(head[24..]))
                        : (BinaryPrimitives.ReadUInt32BigEndian(head[12..]), BinaryPrimitives.ReadUInt32BigEndian(head[16..]));
                    return scale == 0 ? null : length / (double)scale;
                }
                if (size < 8) return null;
                f.Position = start + size;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }
}
