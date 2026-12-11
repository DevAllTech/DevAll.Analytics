using System.Collections.Concurrent;
using System.Text.Json;

namespace DevAll.Analytics;

/// <summary>
/// Persistent offline event queue (JSON array in a file), the .NET counterpart of the Flutter
/// SharedPreferences queue. Events that could not be delivered are saved here and retried later.
/// Oldest events are dropped once <c>maxOfflineEvents</c> is exceeded.
/// </summary>
internal sealed class DevAllOfflineStorage
{
    public const string FileName = "offline_events.json";

    // One lock per file so several SDK instances sharing a directory do not corrupt it.
    private static readonly ConcurrentDictionary<string, object> Locks = new(StringComparer.OrdinalIgnoreCase);

    private readonly string _file;
    private readonly object _lock;
    private readonly int _maxOfflineEvents;
    private readonly Action<string> _log;

    public DevAllOfflineStorage(string directory, int maxOfflineEvents, Action<string> log)
    {
        _file = Path.Combine(directory, FileName);
        _lock = Locks.GetOrAdd(_file, _ => new object());
        _maxOfflineEvents = Math.Max(0, maxOfflineEvents);
        _log = log;
    }

    public string FilePath => _file;

    public void SaveEvents(IReadOnlyList<Dictionary<string, object?>> events)
    {
        if (events.Count == 0) return;

        lock (_lock)
        {
            var all = LoadUnlocked();
            all.AddRange(events);
            Trim(all);
            WriteUnlocked(all);
            _log($"{events.Count} event(s) saved offline. Total queued: {all.Count}");
        }
    }

    public List<Dictionary<string, object?>> LoadEvents()
    {
        lock (_lock) return LoadUnlocked();
    }

    public int PendingCount
    {
        get { lock (_lock) return LoadUnlocked().Count; }
    }

    public void Clear()
    {
        lock (_lock) WriteUnlocked(new List<Dictionary<string, object?>>());
    }

    /// <summary>
    /// Replaces the first <paramref name="consumedCount"/> stored events (the ones a retry loaded
    /// and processed) with <paramref name="failed"/>, keeping anything saved in the meantime.
    /// </summary>
    public void ReplaceProcessed(int consumedCount, IReadOnlyList<Dictionary<string, object?>> failed)
    {
        lock (_lock)
        {
            var current = LoadUnlocked();
            var remainder = current.Skip(consumedCount);
            var next = failed.Concat(remainder).ToList();
            Trim(next);
            WriteUnlocked(next);
        }
    }

    private void Trim(List<Dictionary<string, object?>> events)
    {
        var excess = events.Count - _maxOfflineEvents;
        if (excess > 0) events.RemoveRange(0, excess);
    }

    private List<Dictionary<string, object?>> LoadUnlocked()
    {
        try
        {
            if (!File.Exists(_file)) return new();
            var raw = File.ReadAllText(_file);
            if (string.IsNullOrWhiteSpace(raw)) return new();

            return JsonSerializer.Deserialize<List<Dictionary<string, object?>>>(raw) ?? new();
        }
        catch (JsonException ex)
        {
            // Corrupted data: clear it, like the Flutter SDK.
            _log($"Failed to decode offline events: {ex.Message}");
            WriteUnlocked(new List<Dictionary<string, object?>>());
            return new();
        }
        catch (Exception ex)
        {
            _log($"Failed to read offline events: {ex.Message}");
            return new();
        }
    }

    private void WriteUnlocked(List<Dictionary<string, object?>> events)
    {
        try
        {
            if (events.Count == 0)
            {
                if (File.Exists(_file)) File.Delete(_file);
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            var temp = _file + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(events));
            File.Move(temp, _file, overwrite: true);
        }
        catch (Exception ex)
        {
            // Offline persistence is best effort: never break the host application.
            _log($"Failed to persist offline events: {ex.Message}");
        }
    }
}
