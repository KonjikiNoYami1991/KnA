using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace KnA.App.Platform;

/// <summary>
/// Command line: files/folders plus <c>--preset NAME</c> and <c>--start</c>. From foobar2000's "Send to KnA"
/// (docs/foo_kna-protocol.md): <c>--music=DESTINATION</c> (empty: the music settings) and, after a file,
/// <c>--tracks=1,3</c>, the tracks picked of it.
/// </summary>
public sealed record LaunchArgs(IReadOnlyList<string> Paths, string? Preset, bool Start)
{
    /// <summary>The files are music: "" for KnA's music settings, else the id of a destination; null: not said.</summary>
    public string? Music { get; init; }
    public IReadOnlyDictionary<string, List<int>> Picked { get; init; } = new Dictionary<string, List<int>>();

    public static LaunchArgs Parse(IReadOnlyList<string> args)
    {
        var paths = new List<string>();
        string? preset = null;
        string? music = null;
        var picked = new Dictionary<string, List<int>>();
        bool start = false;
        for (int i = 0; i < args.Count; i++)
        {
            var a = args[i];
            if (a is "--preset" or "-p" && i + 1 < args.Count) preset = args[++i];
            else if (a.StartsWith("--preset=", StringComparison.Ordinal)) preset = a["--preset=".Length..];
            else if (a.StartsWith("--music=", StringComparison.Ordinal)) music = a["--music=".Length..];
            else if (a.StartsWith("--tracks=", StringComparison.Ordinal))
            {
                if (paths.Count > 0) picked[paths[^1]] = a["--tracks=".Length..].Split(',').Select(n => int.TryParse(n, out var x) ? x : 0).Where(n => n > 0).ToList();
            }
            else if (a is "--start" or "-s") start = true;
            else if (!a.StartsWith("--", StringComparison.Ordinal)) paths.Add(Path.GetFullPath(a));
        }
        return new(paths, string.IsNullOrWhiteSpace(preset) ? null : preset, start) { Music = music, Picked = picked };
    }
}

/// <summary>
/// One KnA window per user: a second launch (Send To with many files, double click…) forwards its
/// arguments to the running instance through a named pipe and exits.
/// </summary>
public static class SingleInstance
{
    private static string PipeName => "KnA-" + string.Concat(Environment.UserName.Where(char.IsLetterOrDigit));

    /// <summary>True when another instance received the arguments (this process should exit).</summary>
    public static bool TryForward(string[] args)
    {
        if (KnA.Core.Settings.AppEnv.Flag("MULTI_INSTANCE")) return false;
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(400);
            var json = JsonSerializer.Serialize(args);
            var bytes = Encoding.UTF8.GetBytes(json);
            client.Write(bytes);
            client.Flush();
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Listens for forwarded launches; <paramref name="received"/> runs on a background thread.</summary>
    public static void Listen(Action<string[]> received, CancellationToken ct)
    {
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(ct);
                    using var ms = new MemoryStream();
                    await server.CopyToAsync(ms, ct);
                    var args = JsonSerializer.Deserialize<string[]>(ms.ToArray()) ?? [];
                    received(args);
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
                {
                    await Task.Delay(500, CancellationToken.None);
                }
            }
        }, ct);
    }
}
