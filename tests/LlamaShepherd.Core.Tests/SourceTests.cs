using System.Diagnostics;
using LlamaShepherd.Core.Launch;
using LlamaShepherd.Core.Source;

namespace LlamaShepherd.Core.Tests;

/// <summary>With the real git, but repositories in a temporary directory only.</summary>
public sealed class SourceTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("llamashepherd-source").FullName;
    private readonly BuildGate _gate = new();
    private readonly List<string> _log = [];
    private readonly EngineSource _source;

    public SourceTests()
    {
        Write("upstream/CMakeLists.txt", "project(x)");
        Write("upstream/ggml/ggml.c", "1");
        Write("upstream/.gitignore", "/build*\n");
        Git("upstream", "init", "-q", "-b", "master");
        Commit("upstream", "first");
        _source = new EngineSource(EngineDefinition.LlamaCpp, new ToolRunner(_gate), new CommandRunner(), _gate,
            "file://" + At("upstream"));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task Clones_into_a_new_or_empty_directory_and_adds_the_script()
    {
        Assert.Equal(SourceKind.Missing, (await Inspect()).Kind);
        Directory.CreateDirectory(At("clone"));
        Assert.Equal(SourceKind.Missing, (await Inspect()).Kind);

        await _source.CloneAsync(At("clone"), Log, CancellationToken.None);

        var state = await Inspect();
        Assert.Equal(SourceKind.Repository, state.Kind);
        Assert.Equal("master", state.Branch);
        Assert.Equal("origin", state.Remote);
        Assert.Equal(Head("upstream"), state.Head);
        Assert.True(state.NeedsBuild);
        Assert.False(state.CanUpdate);
        Assert.Equal(EngineDefinition.LlamaCpp.DefaultScript, File.ReadAllText(At("clone/build_vulkan.sh")));
        Assert.Equal(0, state.Modified);
    }

    [Fact]
    public async Task Does_not_clone_into_a_used_directory()
    {
        Write("clone/notes.txt", "mine");
        Assert.Equal(SourceKind.Other, (await Inspect()).Kind);
        await AssertError(SourceError.NotEmpty, () => _source.CloneAsync(At("clone"), Log, CancellationToken.None));
        Assert.Equal(["notes.txt"], Directory.EnumerateFileSystemEntries(At("clone")).Select(Path.GetFileName));
    }

    [Fact]
    public async Task A_directory_inside_another_repository_is_not_that_repository()
    {
        Write("upstream/sub/CMakeLists.txt", "x");
        Directory.CreateDirectory(At("upstream/sub/ggml"));
        Assert.Equal(SourceKind.Other, (await _source.InspectAsync(At("upstream/sub"), CancellationToken.None)).Kind);
    }

    [Fact]
    public async Task Finds_and_applies_updates()
    {
        await Clone();
        Publish("2");
        Publish("3");
        Assert.Equal(0, (await Inspect()).Behind);

        await _source.FetchAsync(At("clone"), Log, CancellationToken.None);
        var state = await Inspect();
        Assert.Equal(2, state.Behind);
        Assert.True(state.CanUpdate);
        Assert.Equal("1", File.ReadAllText(At("clone/ggml/ggml.c"))); // fetching changes no files

        await _source.UpdateAsync(At("clone"), Log, CancellationToken.None);
        state = await Inspect();
        Assert.Equal(Head("upstream"), state.Head);
        Assert.False(state.CanUpdate);
        Assert.Equal("3", File.ReadAllText(At("clone/ggml/ggml.c")));
    }

    [Theory]
    [InlineData("modified", UpdateBlocker.Modified)]
    [InlineData("diverged", UpdateBlocker.Diverged)]
    [InlineData("local branch", UpdateBlocker.NoUpstream)]
    [InlineData("detached", UpdateBlocker.NoUpstream)]
    public async Task Leaves_work_of_the_user_alone(string situation, UpdateBlocker expected)
    {
        await Clone();
        File.WriteAllText(At("clone/ggml/ggml.c"), "stashed");
        Git("clone", "stash", "-q");
        Publish("2");
        Git("clone", "fetch", "-q");
        switch (situation)
        {
            case "modified":
                File.WriteAllText(At("clone/ggml/ggml.c"), "mine");
                break;
            case "diverged":
                File.WriteAllText(At("clone/mine.txt"), "mine");
                Commit("clone", "mine");
                break;
            case "local branch":
                Git("clone", "switch", "-q", "-c", "amdnpu", "--no-track");
                break;
            case "detached":
                Git("clone", "switch", "-q", "--detach");
                break;
        }
        var before = Snapshot();

        var state = await Inspect();
        Assert.Equal(expected, state.Blocker);
        Assert.False(state.CanUpdate);
        await AssertError(SourceError.Blocked, () => _source.UpdateAsync(At("clone"), Log, CancellationToken.None));

        Assert.Equal(before, Snapshot());

        string Snapshot() => string.Join('\n', Head("clone"), Git("clone", "branch", "-v", "-a"),
            Git("clone", "stash", "list"), Git("clone", "status", "--porcelain"),
            File.ReadAllText(At("clone/ggml/ggml.c")));
    }

    [Fact]
    public async Task Builds_with_the_script_of_the_user()
    {
        await Clone();
        var script = FakeBuild(Head("clone")[..9]);
        await _source.BuildAsync(At("clone"), Log, CancellationToken.None);

        Assert.Equal(script, File.ReadAllText(At("clone/build_vulkan.sh")));
        var state = await Inspect();
        Assert.True(state.HasBinaries);
        Assert.False(state.NeedsBuild);
        Assert.Contains(_log, l => l.Contains("jobs", StringComparison.Ordinal) && !l.EndsWith("jobs ", StringComparison.Ordinal));
        Assert.Empty(_gate.Directories);

        Publish("2");
        await _source.FetchAsync(At("clone"), Log, CancellationToken.None);
        await _source.UpdateAsync(At("clone"), Log, CancellationToken.None);
        state = await Inspect();
        Assert.True(state.IsBuildOutdated);
        Assert.True(state.NeedsBuild);
    }

    [Fact]
    public async Task A_failed_first_step_stops_the_build()
    {
        await Clone();
        File.WriteAllText(At("clone/build_vulkan.sh"), "false\necho second step\n");
        await AssertError(SourceError.CommandFailed, () => _source.BuildAsync(At("clone"), Log, CancellationToken.None));
        Assert.DoesNotContain("second step", _log);
        Assert.True((await Inspect()).IsBuildIncomplete);
        Assert.Empty(_gate.Directories);
    }

    [Fact]
    public async Task A_build_without_result_is_an_error()
    {
        await Clone();
        File.WriteAllText(At("clone/build_vulkan.sh"), "true\n");
        await AssertError(SourceError.NoBinaries, () => _source.BuildAsync(At("clone"), Log, CancellationToken.None));
    }

    [Fact]
    public async Task Cancelling_ends_all_processes_of_the_build()
    {
        await Clone();
        File.WriteAllText(At("clone/build_vulkan.sh"), "sleep 4321 & echo child $!\necho self $$\nwait\n");
        using var cancellation = new CancellationTokenSource();
        var build = _source.BuildAsync(At("clone"), Log, cancellation.Token);
        await Until(() => Lines().Any(l => l.StartsWith("self ", StringComparison.Ordinal)));
        var pids = Lines().Where(l => l.StartsWith("self ", StringComparison.Ordinal)
            || l.StartsWith("child ", StringComparison.Ordinal)).Select(l => l.Split(' ')[1]).ToList();
        Assert.Equal(2, pids.Count);
        Assert.NotEmpty(_gate.Directories);

        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => build);

        await Until(() => pids.TrueForAll(p => !IsAlive(p)));
        Assert.Empty(_gate.Directories);
        Assert.True((await Inspect()).IsBuildIncomplete);
    }

    [Fact]
    public async Task Does_not_build_over_running_programs()
    {
        await Clone();
        FakeBuild("x");
        Directory.CreateDirectory(At("clone/build_vulkan/bin"));
        File.Copy("/usr/bin/sleep", At("clone/build_vulkan/bin/llama-server"));
        if (File.ResolveLinkTarget("/usr/bin/sleep", true) is not null)
        {
            // A multi-call binary looks at its name, so a copy of another program is needed.
            File.Copy("/usr/bin/bash", At("clone/build_vulkan/bin/llama-server"), overwrite: true);
        }
        using var server = Process.Start(new ProcessStartInfo(At("clone/build_vulkan/bin/llama-server"), ["-c", "read x"])
        {
            RedirectStandardInput = true,
        })!;
        try
        {
            var error = await AssertError(SourceError.InUse, () => _source.BuildAsync(At("clone"), Log, CancellationToken.None));
            Assert.Contains(server.Id.ToString(), error.Detail);
            Assert.False((await Inspect()).IsBuildIncomplete);
        }
        finally
        {
            server.Kill();
            server.WaitForExit();
        }
    }

    [Fact]
    public async Task The_gate_waits_for_users_and_refuses_new_ones()
    {
        var use = _gate.Use("/x/bin/llama-fit-params");
        var begin = _gate.BeginBuildAsync("/x/bin", CancellationToken.None);
        Assert.False(begin.IsCompleted);
        Assert.Throws<BuildInProgressException>(() => _gate.Use("/x/bin/llama-server"));
        using (_gate.Use("/x/bin2/llama-server"))
        using (_gate.Use("git"))
            use.Dispose();
        using (await begin)
        {
            Assert.True(_gate.IsBuilding("/x/bin/"));
            await Assert.ThrowsAsync<BuildInProgressException>(() => _gate.BeginBuildAsync("/x/bin", CancellationToken.None));
            // The other engine can be built at the same time.
            using (await _gate.BeginBuildAsync("/y/bin", CancellationToken.None))
                Assert.Equal(2, _gate.Directories.Count);
            Assert.Throws<BuildInProgressException>(() => _gate.Use("/x/bin/llama-server"));
            _gate.Use("/y/bin/radiance").Dispose();
        }
        _gate.Use("/x/bin/llama-server").Dispose();
    }

    [Fact]
    public async Task Radiance_remembers_the_commit_it_was_built_from()
    {
        Write("rad/CMakeLists.txt", "project(radiance)");
        Write("rad/core/main.cpp", "1");
        Write("rad/libquant/quant.cpp", "1");
        Write("rad/.gitignore", "/build*/\n");
        Git("rad", "init", "-q", "-b", "main");
        Commit("rad", "first");
        // The machine of the tests has no ROCm.
        var engine = EngineDefinition.Radiance with { BuildTools = ["git", "bash", "nice"] };
        var source = new EngineSource(engine, new ToolRunner(_gate), new CommandRunner(), _gate, "file://" + At("rad"));
        var clone = At("radclone");

        await source.CloneAsync(clone, Log, CancellationToken.None);
        Assert.Equal(EngineDefinition.Radiance.DefaultScript, File.ReadAllText(At("radclone/build_radiance.sh")));
        var state = await source.InspectAsync(clone, CancellationToken.None);
        Assert.Equal(SourceKind.Repository, state.Kind);
        Assert.Equal("main", state.Branch);
        Assert.True(state.NeedsBuild);

        File.WriteAllText(At("radclone/build_radiance.sh"),
            "mkdir -p build/bin build/radiance_home\ntouch build/bin/radiance build/bin/rad-convert\n");
        await source.BuildAsync(clone, Log, CancellationToken.None);
        state = await source.InspectAsync(clone, CancellationToken.None);
        Assert.True(state.HasBinaries);
        Assert.Equal(Head("radclone"), state.Version?.Commit);
        Assert.False(state.NeedsBuild);
        Assert.Equal(0, state.Modified); // the script is not part of the source
        Assert.Equal(Path.Combine(clone, "build", "radiance_home"), RadianceInstallation.Locate(clone).Home);

        File.WriteAllText(At("rad/core/main.cpp"), "2");
        Commit("rad", "second");
        await source.FetchAsync(clone, Log, CancellationToken.None);
        await source.UpdateAsync(clone, Log, CancellationToken.None);
        state = await source.InspectAsync(clone, CancellationToken.None);
        Assert.True(state.IsBuildOutdated);
        Assert.True(state.NeedsBuild);
    }

    [Theory]
    [InlineData("version: 9765 (39d825f6e)\nbuilt with GNU", "9765 (39d825f6e)", "39d825f6e")]
    [InlineData("version: 0.9.0 (build 12345, commit 2a4daf0e0)\n", "0.9.0 (build 12345, commit 2a4daf0e0)", "2a4daf0e0")]
    [InlineData("version: 0 (unknown)", "0 (unknown)", null)]
    public void Reads_the_version(string output, string text, string? commit) =>
        Assert.Equal(new LlamaVersion(text, commit), LlamaVersion.Parse(output));

    [Fact]
    public void Hides_credentials() =>
        Assert.Equal("https://example.com/x.git", EngineSource.WithoutCredentials("https://me:secret@example.com/x.git"));

    private Task<SourceState> Inspect() => _source.InspectAsync(At("clone"), CancellationToken.None);

    private Task Clone() => _source.CloneAsync(At("clone"), Log, CancellationToken.None);

    private string FakeBuild(string commit)
    {
        var script = $"""
            echo jobs $CMAKE_BUILD_PARALLEL_LEVEL
            mkdir -p build_vulkan/bin
            printf '#!/bin/sh\necho "version: 1 ({commit})"\n' > build_vulkan/bin/llama-server
            cp build_vulkan/bin/llama-server build_vulkan/bin/llama-fit-params
            chmod +x build_vulkan/bin/llama-*
            """;
        File.WriteAllText(At("clone/build_vulkan.sh"), script);
        return script;
    }

    private void Publish(string content)
    {
        File.WriteAllText(At("upstream/ggml/ggml.c"), content);
        Commit("upstream", content);
    }

    private void Commit(string directory, string message)
    {
        Git(directory, "add", "-A");
        Git(directory, "commit", "-q", "-m", message);
    }

    private string Head(string directory) => Git(directory, "rev-parse", "HEAD").Trim();

    private string Git(string directory, params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo("git",
            ["-c", "user.name=test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false", "-C", At(directory), .. arguments])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, error);
        return output;
    }

    private string At(string path) => Path.Combine(_root, path);

    private void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(path))!);
        File.WriteAllText(At(path), content);
    }

    private void Log(string line)
    {
        lock (_log)
            _log.Add(line);
    }

    private List<string> Lines()
    {
        lock (_log)
            return [.. _log];
    }

    private static bool IsAlive(string pid) =>
        File.Exists($"/proc/{pid}/stat") && !File.ReadAllText($"/proc/{pid}/stat").Contains(") Z ", StringComparison.Ordinal);

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
            await Task.Delay(100);
        Assert.True(condition());
    }

    private static async Task<SourceException> AssertError(SourceError expected, Func<Task> action)
    {
        var exception = await Assert.ThrowsAsync<SourceException>(action);
        Assert.Equal(expected, exception.Error);
        return exception;
    }
}
