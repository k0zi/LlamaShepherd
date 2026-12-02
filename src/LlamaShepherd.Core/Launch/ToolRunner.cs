using System.Diagnostics;

namespace LlamaShepherd.Core.Launch;

public sealed record ToolResult(int ExitCode, string StandardOutput, string StandardError);

public interface IToolRunner
{
    Task<ToolResult> RunAsync(string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken);
}

/// <summary>Runs a short lived command line tool and collects its output.</summary>
/// <param name="gate">Keeps tools from being used while they are built.</param>
public sealed class ToolRunner(BuildGate? gate = null) : IToolRunner
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    public async Task<ToolResult> RunAsync(string fileName, IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        using var use = gate?.Use(fileName);
        var info = new ProcessStartInfo(fileName, arguments)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        LlamaInstallation.CleanEnvironment(info);

        using var process = new Process { StartInfo = info };
        process.Start();
        process.StandardInput.Close();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            return new ToolResult(process.ExitCode, await output.ConfigureAwait(false),
                await error.ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            cancellationToken.ThrowIfCancellationRequested();
            throw new TimeoutException($"{Path.GetFileName(fileName)} did not finish in {Timeout.TotalSeconds:0} s.");
        }
    }

    private static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // already gone
        }
    }
}
