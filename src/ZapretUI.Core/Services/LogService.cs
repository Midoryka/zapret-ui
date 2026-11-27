using System.Collections.Concurrent;
using ZapretUI.Core.Models;

namespace ZapretUI.Core.Services;

public sealed class LogService
{
    private readonly ConcurrentQueue<LogEntry> _entries = new();
    private const int MaxEntries = 600;

    public event Action<LogEntry>? OnLogAdded;

    public void Add(string level, string source, string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;

        var entry = new LogEntry
        {
            Timestamp = DateTimeOffset.Now,
            Level = level,
            Source = source,
            Message = message.TrimEnd('\r', '\n')
        };

        _entries.Enqueue(entry);
        while (_entries.Count > MaxEntries)
            _entries.TryDequeue(out _);

        OnLogAdded?.Invoke(entry);
    }

    public void Info(string source, string message) => Add("info", source, message);
    public void Success(string source, string message) => Add("success", source, message);
    public void Warn(string source, string message) => Add("warn", source, message);
    public void Error(string source, string message) => Add("error", source, message);
    public void Engine(string source, string message) => Add("engine", source, message);

    public IReadOnlyList<LogEntry> GetRecent(int limit = 200)
    {
        return _entries.TakeLast(limit).ToList();
    }

    public void Clear()
    {
        while (_entries.TryDequeue(out _)) { }
        Info("system", "Log buffer cleared.");
    }
}
