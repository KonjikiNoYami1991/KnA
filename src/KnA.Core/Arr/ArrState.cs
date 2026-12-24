using System.Text.Json;
using System.Text.Json.Serialization;
using KnA.Core.Settings;

namespace KnA.Core.Arr;

/// <summary>An import KnA could not work on yet (a share offline, a folder read-only): tried again later, for a week.</summary>
public sealed record ArrWaiting(ArrImport Import, DateTimeOffset Next, int Tries);

/// <summary>What KnA remembers of one instance between runs.</summary>
public sealed class ArrInstanceState
{
    /// <summary>The newest import looked at (the *arr's clock); null: no rule was on, nothing is followed yet.</summary>
    public DateTimeOffset? LastSeen { get; set; }
    public DateTimeOffset? LastCheck { get; set; }
    public string? LastMessage { get; set; }
    public bool LastFailed { get; set; }
    /// <summary>Files already converted, tried or written by KnA ("path:size", as the *arr names them): never taken twice.</summary>
    public List<string> Handled { get; set; } = [];
    public List<ArrPath> Learnt { get; set; } = [];
    public List<ArrWaiting> Waiting { get; set; } = [];
    /// <summary>Newest first.</summary>
    public List<string> Log { get; set; } = [];

    public void Write(string line)
    {
        Log.Insert(0, DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) + " " + line);
        if (Log.Count > 200) Log.RemoveRange(200, Log.Count - 200);
    }

    internal void Done(string key)
    {
        if (Handled.Contains(key)) return;
        Handled.Add(key);
        if (Handled.Count > 20_000) Handled.RemoveRange(0, Handled.Count - 20_000);
    }
}

[JsonConverter(typeof(JsonStringEnumConverter<ArrStage>))]
public enum ArrStage
{
    /// <summary>In KnA's queue.</summary>
    Converting,
    /// <summary>The files are being swapped (undone at the next start when KnA was killed right then).</summary>
    Swapping,
    /// <summary>Converted and in place: the *arr still has to be told.</summary>
    Telling,
    /// <summary>Converted, but with a warning: the original stays until the user decides.</summary>
    Held,
}

/// <summary>A file of a pending job: the original, and where it was when the job was queued.</summary>
public sealed record ArrSource(string Local, ArrFile Remote, long Size, DateTime Written)
{
    /// <summary>The converted file, in the work folder and then in its place.</summary>
    public string? Output { get; init; }
    public string? Placed { get; init; }
}

/// <summary>A conversion asked by a rule, from the queue to the *arr knowing the new file.</summary>
public sealed class ArrPending
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..12];
    public Guid JobId { get; set; }
    public string InstanceId { get; init; } = "";
    public string RuleName { get; init; } = "";
    public ArrFiles Files { get; init; }
    public ArrItem Item { get; init; } = new();
    public List<ArrSource> Sources { get; set; } = [];
    /// <summary>KnA's own folder for the converted files (null: written where the rule says).</summary>
    public string? Work { get; init; }
    public ArrStage Stage { get; set; }
    public string? Message { get; set; }
    /// <summary>An image + CUE Lidarr could not import: the download, the release its tracks are those of.</summary>
    public string? DownloadId { get; init; }
    public ArrRelease? Release { get; init; }
    public List<int>? Monitored { get; set; }
    public DateTimeOffset Next { get; set; }
    public int Tries { get; set; }
}

public sealed class ArrStateData
{
    public Dictionary<string, ArrInstanceState> Instances { get; set; } = [];
    public List<ArrPending> Pending { get; set; } = [];
}

/// <summary>The state's file (arr-state.json in KnA's data folder), replaced only when complete.</summary>
public sealed class ArrStateStore
{
    private readonly string _path;
    private readonly object _lock = new();
    private readonly ArrStateData _data = new();

    public ArrStateStore(string dataDirectory)
    {
        _path = Path.Combine(dataDirectory, "arr-state.json");
        try { if (File.Exists(_path)) _data = JsonSerializer.Deserialize<ArrStateData>(File.ReadAllText(_path), SettingsStore.Json) ?? new(); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // kept aside: it may say where an original waits
            try { File.Copy(_path, _path + ".bad", true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    public T Read<T>(Func<ArrStateData, T> read) { lock (_lock) return read(_data); }

    public void Change(Action<ArrStateData> change)
    {
        lock (_lock)
        {
            change(_data);
            try
            {
                File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(_data, SettingsStore.Json));
                File.Move(_path + ".tmp", _path, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public void Of(string instance, Action<ArrInstanceState> change) => Change(d =>
    {
        if (!d.Instances.TryGetValue(instance, out var s)) d.Instances[instance] = s = new();
        change(s);
    });
}
