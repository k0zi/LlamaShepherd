using System.Buffers.Binary;
using System.Text;

namespace LlamaShepherd.Core.Gguf;

public static class GgufReader
{
    private const uint Magic = 0x46554747; // "GGUF"
    private const int MaxStringBytes = 64 * 1024 * 1024;
    private const int MaxKeptArray = 4096;
    private const int MaxCount = 10_000_000;

    /// <exception cref="InvalidDataException">The file is not a GGUF file or its header is damaged.</exception>
    public static GgufFile Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20,
            FileOptions.SequentialScan);
        try
        {
            return Read(stream, stream.Length);
        }
        catch (EndOfStreamException ex)
        {
            throw new InvalidDataException("The GGUF header is incomplete.", ex);
        }
    }

    internal static GgufFile Read(Stream stream, long fileSize)
    {
        var reader = new Reader(stream);
        if (reader.UInt32() != Magic)
            throw new InvalidDataException("Not a GGUF file.");
        var version = reader.UInt32();
        if (version is not (2 or 3))
            throw new InvalidDataException($"Unsupported GGUF version {version}.");

        var tensorCount = reader.Count();
        var keyCount = reader.Count();

        var metadata = new Dictionary<string, object>(StringComparer.Ordinal);
        for (var i = 0; i < keyCount; i++)
        {
            var key = reader.String();
            if (reader.Value(reader.UInt32()) is { } value)
                metadata[key] = value;
        }

        var raw = new List<(string Name, uint Type, long Elements, long Offset)>(tensorCount);
        for (var i = 0; i < tensorCount; i++)
        {
            var name = reader.String();
            var dimensions = reader.UInt32();
            if (dimensions > 8)
                throw new InvalidDataException($"Tensor {name} has {dimensions} dimensions.");
            long elements = 1;
            for (var d = 0; d < dimensions; d++)
                elements = checked(elements * reader.Int64());
            raw.Add((name, reader.UInt32(), elements, reader.Int64()));
        }

        var alignment = metadata.GetValueOrDefault("general.alignment") is long a and > 0 ? a : 32;
        var dataOffset = (reader.Position + alignment - 1) / alignment * alignment;
        return new GgufFile(metadata, SizeTensors(raw, dataOffset, fileSize), dataOffset, fileSize);
    }

    // Types missing from the table (new or fork specific ones) are measured by the distance to the next tensor.
    private static List<GgufTensor> SizeTensors(List<(string Name, uint Type, long Elements, long Offset)> raw,
        long dataOffset, long fileSize)
    {
        var offsets = raw.Select(t => t.Offset).Order().ToArray();
        var tensors = new List<GgufTensor>(raw.Count);
        foreach (var (name, type, elements, offset) in raw)
        {
            var bytes = GgmlTypes.TensorBytes(type, elements);
            if (bytes is null)
            {
                var next = Array.BinarySearch(offsets, offset + 1);
                next = next < 0 ? ~next : next;
                var end = next < offsets.Length ? offsets[next] : fileSize - dataOffset;
                bytes = Math.Max(0, end - offset);
            }
            tensors.Add(new GgufTensor(name, type, offset, bytes.Value));
        }
        return tensors;
    }

    private sealed class Reader(Stream stream)
    {
        private readonly byte[] _buffer = new byte[8];

        public long Position { get; private set; }

        public uint UInt32() => BinaryPrimitives.ReadUInt32LittleEndian(Fill(4));

        public long Int64() => BinaryPrimitives.ReadInt64LittleEndian(Fill(8));

        public int Count()
        {
            var count = Int64();
            return count is >= 0 and <= MaxCount
                ? (int)count
                : throw new InvalidDataException("The GGUF header is damaged.");
        }

        public string String()
        {
            var length = Int64();
            if (length is < 0 or > MaxStringBytes)
                throw new InvalidDataException("The GGUF header is damaged.");
            var bytes = new byte[length];
            stream.ReadExactly(bytes);
            Position += length;
            return Encoding.UTF8.GetString(bytes);
        }

        // null for what is not kept: long arrays and arrays of strings (tokenizer tables).
        public object? Value(uint type)
        {
            switch (type)
            {
                case 8:
                    return String();
                case 9:
                    return ArrayValue();
                default:
                    return Scalar(type);
            }
        }

        private object Scalar(uint type) => type switch
        {
            0 => (long)Fill(1)[0],
            1 => (long)(sbyte)Fill(1)[0],
            2 => (long)BinaryPrimitives.ReadUInt16LittleEndian(Fill(2)),
            3 => (long)BinaryPrimitives.ReadInt16LittleEndian(Fill(2)),
            4 => (long)UInt32(),
            5 => (long)BinaryPrimitives.ReadInt32LittleEndian(Fill(4)),
            6 => (double)BinaryPrimitives.ReadSingleLittleEndian(Fill(4)),
            7 => Fill(1)[0] != 0,
            10 or 11 => Int64(),
            12 => BinaryPrimitives.ReadDoubleLittleEndian(Fill(8)),
            _ => throw new InvalidDataException($"Unknown GGUF value type {type}."),
        };

        private long[]? ArrayValue()
        {
            var type = UInt32();
            var count = Int64();
            if (count is < 0 or > int.MaxValue)
                throw new InvalidDataException("The GGUF header is damaged.");
            var keep = count <= MaxKeptArray && (type <= 5 || type is 10 or 11);
            var kept = keep ? new long[count] : null;
            for (long i = 0; i < count; i++)
            {
                var value = Value(type);
                if (kept is not null)
                    kept[i] = value as long? ?? 0;
            }
            return kept;
        }

        private ReadOnlySpan<byte> Fill(int count)
        {
            var span = _buffer.AsSpan(0, count);
            stream.ReadExactly(span);
            Position += count;
            return span;
        }
    }
}
