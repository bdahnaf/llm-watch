using System.Text.Json;

namespace LlmWatch;

/// <summary>
/// Traces and incidents in memory, backed by append-only JSON Lines files.
/// Suits one instance and modest traffic on shared hosting; see the README for the limits.
/// </summary>
public sealed class Store
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly Lock _gate = new();
    private readonly List<Trace> _traces = [];
    private readonly HashSet<string> _ids = [];
    private readonly Dictionary<string, Incident> _incidents = [];
    private readonly string _traceFile, _incidentFile;
    private readonly int _max;

    public Store(string folder, int maxTraces)
    {
        Directory.CreateDirectory(folder);
        _traceFile = Path.Combine(folder, "traces.jsonl");
        _incidentFile = Path.Combine(folder, "incidents.jsonl");
        _max = maxTraces;
        foreach (var t in Read<Trace>(_traceFile)) if (_ids.Add(t.TraceId)) _traces.Add(t);
        foreach (var i in Read<Incident>(_incidentFile)) _incidents[i.Id] = i; // the last line for an id wins
        Trim();
    }

    /// <summary>False if the trace id was already stored, so clients can safely retry.</summary>
    public bool Add(Trace t)
    {
        lock (_gate)
        {
            if (!_ids.Add(t.TraceId)) return false;
            File.AppendAllText(_traceFile, JsonSerializer.Serialize(t, Json) + "\n");
            _traces.Add(t);
            if (_traces.Count > _max * 1.2) Trim();
            return true;
        }
    }

    public List<Trace> Traces(string? app = null)
    {
        lock (_gate) return _traces.Where(t => app is null || t.App == app).ToList();
    }

    public List<Incident> Incidents()
    {
        lock (_gate) return _incidents.Values.OrderBy(i => i.Status == "resolved").ThenByDescending(i => i.OpenedAt).ToList();
    }

    /// <summary>Open an incident unless one is already active for this rule and app.</summary>
    public Incident? Open(Breach b, string app, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_incidents.Values.Any(i => i.Rule == b.Rule && i.App == app && i.Status != "resolved")) return null;
            return Save(new Incident($"INC-{_incidents.Count + 1:0000}", b.Rule, app, b.Severity, b.Summary, now));
        }
    }

    public Incident? Update(string id, Func<Incident, Incident?> change)
    {
        lock (_gate) return _incidents.TryGetValue(id, out var i) && change(i) is { } next ? Save(next) : null;
    }

    private Incident Save(Incident i)
    {
        File.AppendAllText(_incidentFile, JsonSerializer.Serialize(i, Json) + "\n");
        return _incidents[i.Id] = i;
    }

    private void Trim()
    {
        if (_traces.Count <= _max) return;
        _traces.Sort((a, b) => a.At.CompareTo(b.At));
        _traces.RemoveRange(0, _traces.Count - _max);
        _ids.Clear();
        _ids.UnionWith(_traces.Select(t => t.TraceId));
        var temp = _traceFile + ".tmp";
        File.WriteAllLines(temp, _traces.Select(t => JsonSerializer.Serialize(t, Json)));
        File.Move(temp, _traceFile, overwrite: true);
    }

    private static IEnumerable<T> Read<T>(string path)
    {
        if (!File.Exists(path)) yield break;
        foreach (var line in File.ReadLines(path))
        {
            T? item = default;
            try { item = JsonSerializer.Deserialize<T>(line, Json); }
            catch (JsonException) { } // a half-written last line after a crash
            if (item is not null) yield return item;
        }
    }
}
