using LlamaShepherd.Core.Gguf;
using LlamaShepherd.Core.Models;

namespace LlamaShepherd.Core.Tests;

public sealed class ModelTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Reads_metadata_and_tensors()
    {
        var path = TestGguf.Model(nextn: 1).With("qwen35.attention.head_count_kv", new[] { 2, 4, 2 })
            .Layers(0, 4).Write(_dir.Path, "m.gguf");

        var file = GgufReader.Read(path);

        Assert.Equal("qwen35", file.Architecture);
        Assert.Equal(4, file.GetArchInt("block_count"));
        Assert.Equal(4, file.GetArchInt("attention.head_count_kv"));
        Assert.Equal([2, 4, 2], file.GetArchArray("attention.head_count_kv")!);
        Assert.False(file.Metadata.ContainsKey("tokenizer.ggml.tokens"));
        Assert.Equal(256, file.Tensors[0].Bytes);
        Assert.Equal(3, file.Tensors[3].Layer);
        Assert.False(file.IsTruncated);
    }

    [Fact]
    public void Unknown_tensor_types_are_measured_by_their_offsets()
    {
        var path = TestGguf.Model().Tensor("a", 64, type: 42, bytes: 96).Tensor("b", 8).Write(_dir.Path, "m.gguf");
        Assert.Equal(96, GgufReader.Read(path).Tensors[0].Bytes);
    }

    [Fact]
    public void Rejects_other_files()
    {
        var path = Path.Combine(_dir.Path, "x.gguf");
        File.WriteAllText(path, "hello world");
        Assert.Throws<InvalidDataException>(() => GgufReader.Read(path));
        Assert.Equal(ModelProblem.Unreadable, ModelCatalog.Load(path).Problem);
    }

    [Fact]
    public async Task Classifies_the_files_of_a_directory()
    {
        TestGguf.Model(nextn: 1, blocks: 5).Layers(0, 4).Tensor("blk.4.nextn.eh_proj.weight", 8)
            .Write(_dir.Path, "Foo-27B-UD-IQ4_XS.gguf");
        TestGguf.Model(nextn: 1, blocks: 5).Layers(4, 1).Write(_dir.Path, "mtp-Foo-27B-Q4_0.gguf");
        new TestGguf().With("general.architecture", "clip").Tensor("v.blk.0.x", 8)
            .Write(_dir.Path, "Foo-27B-mmproj-BF16.gguf");
        TestGguf.Model().Layers(0, 4).Write(_dir.Path, "cut.gguf", truncateBytes: 100);

        var models = await ModelCatalog.ScanAsync([_dir.Path], recursive: true);

        Assert.Equal(ModelKind.Model, Find("Foo-27B-UD-IQ4_XS").Kind);
        Assert.True(Find("Foo-27B-UD-IQ4_XS").HasEmbeddedMtp);
        Assert.Equal("IQ4_XS", Find("Foo-27B-UD-IQ4_XS").Quantization);
        Assert.Equal(ModelKind.DraftHead, Find("mtp-Foo-27B-Q4_0").Kind);
        Assert.Equal(ModelKind.Mmproj, Find("Foo-27B-mmproj-BF16").Kind);
        Assert.Equal(ModelProblem.Truncated, Find("cut").Problem);
        Assert.Equal("mtp-Foo-27B-Q4_0",
            Assert.Single(ModelCatalog.Companions(Find("Foo-27B-UD-IQ4_XS"), models, ModelKind.DraftHead)).Name);

        ModelEntry Find(string name) => models.Single(m => m.Name == name);
    }

    [Fact]
    public async Task Shards_are_one_entry()
    {
        TestGguf.Model().Layers(0, 2).Write(_dir.Path, "Big-Q4_K_M-00001-of-00002.gguf");
        TestGguf.Model().Layers(2, 2).Write(_dir.Path, "Big-Q4_K_M-00002-of-00002.gguf");
        TestGguf.Model().Layers(0, 4).Write(_dir.Path, "Part-00001-of-00003.gguf");

        var models = await ModelCatalog.ScanAsync([_dir.Path], recursive: false);

        Assert.Equal(["Big-Q4_K_M", "Part"], models.Select(m => m.Name));
        Assert.Equal(4, models[0].Tensors.Count);
        Assert.EndsWith("00001-of-00002.gguf", models[0].Path);
        Assert.Equal(ModelProblem.MissingShards, models[1].Problem);
    }

    [Theory]
    [InlineData("Qwen3.6-35B-A3B-UD-Q5_K_XL", "Q5_K_XL")]
    [InlineData("Qwen3.8-27B-GSQ-RCO-IQ3_S", "IQ3_S")]
    [InlineData("Ternary-Bonsai-2.5-27B-Q2_0-mtp", "Q2_0")]
    [InlineData("model", "")]
    public void Quantization_comes_from_the_name(string name, string expected) =>
        Assert.Equal(expected, ModelCatalog.DetectQuantization(name));
}
