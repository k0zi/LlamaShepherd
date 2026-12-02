using System.Collections.Concurrent;
using System.Diagnostics;

namespace LlamaShepherd.Core.Runtime;

/// <summary>
/// Starts the servers on a thread that lives as long as the application. With <c>setpriv --pdeathsig</c> the kernel
/// stops a server when the thread that started it ends, so a crash of the application leaves no server behind – and
/// a thread pool thread must not be used, as it may end at any time.
/// </summary>
public sealed class ProcessSpawner : IDisposable
{
    private const string SetPriv = "/usr/bin/setpriv";

    private readonly BlockingCollection<Action> _work = [];

    public ProcessSpawner()
    {
        var thread = new Thread(() =>
        {
            foreach (var action in _work.GetConsumingEnumerable())
                action();
        })
        {
            IsBackground = true,
            Name = "Server spawner",
        };
        thread.Start();
    }

    public Task StartAsync(Process process)
    {
        var info = process.StartInfo;
        if (File.Exists(SetPriv))
        {
            var command = new[] { info.FileName }.Concat(info.ArgumentList).ToList();
            info.FileName = SetPriv;
            info.ArgumentList.Clear();
            foreach (var argument in (string[])["--pdeathsig", "TERM", "--", .. command])
                info.ArgumentList.Add(argument);
        }

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _work.Add(() =>
        {
            try
            {
                process.Start();
                completion.SetResult();
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
        });
        return completion.Task;
    }

    public void Dispose() => _work.CompleteAdding();
}
