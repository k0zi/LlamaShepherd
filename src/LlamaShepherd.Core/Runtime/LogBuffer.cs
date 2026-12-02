namespace LlamaShepherd.Core.Runtime;

/// <summary>The last lines of a log.</summary>
public sealed class LogBuffer(int capacity = 4000)
{
    private readonly Lock _lock = new();
    private readonly Queue<string> _lines = new();

    /// <summary>Grows with every line, to see cheaply whether there is something new.</summary>
    public long Version { get; private set; }

    public void Add(string line)
    {
        lock (_lock)
        {
            if (_lines.Count == capacity)
                _lines.Dequeue();
            _lines.Enqueue(line);
            Version++;
        }
    }

    public IReadOnlyList<string> Snapshot()
    {
        lock (_lock)
            return [.. _lines];
    }
}
