using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LlamaShepherd.Core.Source;

public interface ICommandRunner
{
    /// <summary>Runs a command that may take long.</summary>
    /// <param name="output">Gets the lines of both outputs, on any thread.</param>
    /// <returns>The exit code.</returns>
    Task<int> RunAsync(string fileName, IReadOnlyList<string> arguments, string workingDirectory,
        IReadOnlyDictionary<string, string> environment, Action<string> output, CancellationToken cancellationToken);
}

/// <summary>
/// The command is the leader of its own process group, so that cancelling also ends the compilers it started. It gets
/// time to clean up: git removes an incomplete clone and its lock files.
/// </summary>
public sealed partial class CommandRunner : ICommandRunner
{
    private const string SetSid = "/usr/bin/setsid";
    private const int SigTerm = 15;
    private const int SigKill = 9;

    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(10);

    public async Task<int> RunAsync(string fileName, IReadOnlyList<string> arguments, string workingDirectory,
        IReadOnlyDictionary<string, string> environment, Action<string> output, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var ownGroup = File.Exists(SetSid);
        var info = ownGroup
            ? new ProcessStartInfo(SetSid, ["--wait", fileName, .. arguments])
            : new ProcessStartInfo(fileName, arguments);
        info.WorkingDirectory = workingDirectory;
        info.RedirectStandardInput = true;
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        info.UseShellExecute = false;
        foreach (var (name, value) in environment)
            info.Environment[name] = value;

        using var process = new Process { StartInfo = info };
        process.OutputDataReceived += (_, e) => Add(e.Data);
        process.ErrorDataReceived += (_, e) => Add(e.Data);
        process.Start();
        var pid = process.Id;
        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return process.ExitCode;
        }
        catch (OperationCanceledException)
        {
            await StopAsync(process, pid, ownGroup).ConfigureAwait(false);
            throw;
        }

        void Add(string? line)
        {
            if (!string.IsNullOrWhiteSpace(line))
                output(line.TrimEnd());
        }
    }

    private static async Task StopAsync(Process process, int pid, bool ownGroup)
    {
        Signal(SigTerm);
        using var timeout = new CancellationTokenSource(StopTimeout);
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // it did not react
        }
        Signal(SigKill); // also what outlived the leader of the group

        void Signal(int signal)
        {
            // Right after the start there is no group yet.
            if ((!ownGroup || Kill(-pid, signal) != 0) && !process.HasExited)
                Kill(pid, signal);
        }
    }

    [LibraryImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static partial int Kill(int pid, int signal);
}
