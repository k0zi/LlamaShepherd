using System.Text;

namespace LlamaShepherd.Core.Tests;

/// <summary>Writes small GGUF files.</summary>
internal sealed class TestGguf
{
    private readonly List<(string Key, object Value)> _metadata = [];
    private readonly List<(string Name, uint Type, long[] Dimensions, long Bytes)> _tensors = [];

    public TestGguf With(string key, object value)
    {
        _metadata.Add((key, value));
        return this;
    }

    /// <summary>F32 tensor.</summary>
    public TestGguf Tensor(string name, long elements, uint type = 0, long? bytes = null)
    {
        _tensors.Add((name, type, [elements], bytes ?? elements * 4));
        return this;
    }

    public static TestGguf Model(string arch = "qwen35", int blocks = 4, int nextn = 0, int context = 262144)
    {
        var gguf = new TestGguf()
            .With("general.architecture", arch)
            .With("tokenizer.ggml.tokens", new[] { "a", "bc" })
            .With($"{arch}.block_count", (uint)blocks)
            .With($"{arch}.context_length", (uint)context)
            .With($"{arch}.nextn_predict_layers", (uint)nextn);
        return gguf;
    }

    public TestGguf Layers(int from, int count, long elements = 64)
    {
        for (var i = from; i < from + count; i++)
            Tensor($"blk.{i}.attn_q.weight", elements);
        return this;
    }

    public string Write(string directory, string name, long truncateBytes = 0)
    {
        using var memory = new MemoryStream();
        using var writer = new BinaryWriter(memory);
        writer.Write("GGUF"u8);
        writer.Write(3u);
        writer.Write((long)_tensors.Count);
        writer.Write((long)_metadata.Count);
        foreach (var (key, value) in _metadata)
        {
            Text(key);
            switch (value)
            {
                case string s:
                    writer.Write(8u);
                    Text(s);
                    break;
                case uint u:
                    writer.Write(4u);
                    writer.Write(u);
                    break;
                case string[] texts:
                    writer.Write(9u);
                    writer.Write(8u);
                    writer.Write((long)texts.Length);
                    foreach (var t in texts)
                        Text(t);
                    break;
                case int[] numbers:
                    writer.Write(9u);
                    writer.Write(5u);
                    writer.Write((long)numbers.Length);
                    foreach (var n in numbers)
                        writer.Write(n);
                    break;
                default:
                    throw new NotSupportedException();
            }
        }
        long offset = 0;
        foreach (var (tensorName, type, dimensions, bytes) in _tensors)
        {
            Text(tensorName);
            writer.Write((uint)dimensions.Length);
            foreach (var d in dimensions)
                writer.Write(d);
            writer.Write(type);
            writer.Write(offset);
            offset += (bytes + 31) / 32 * 32;
        }
        while (memory.Length % 32 != 0)
            writer.Write((byte)0);
        writer.Write(new byte[offset]);
        writer.Flush();

        var path = Path.Combine(directory, name);
        File.WriteAllBytes(path, memory.ToArray()[..(int)(memory.Length - truncateBytes)]);
        return path;

        void Text(string s)
        {
            var bytes = Encoding.UTF8.GetBytes(s);
            writer.Write((long)bytes.Length);
            writer.Write(bytes);
        }
    }
}

internal sealed class TempDirectory : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("llamashepherd-tests-").FullName;

    public void Dispose() => Directory.Delete(Path, recursive: true);
}
