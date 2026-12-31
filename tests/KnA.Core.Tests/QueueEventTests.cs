using System.Collections.Concurrent;
using System.Net;
using KnA.Core.Processing;
using KnA.Core.Queue;
using KnA.Core.Remote;
using KnA.Core.Settings;
using KnA.Core.Tools;

namespace KnA.Core.Tests;

/// <summary>What follows the queue through its events (the window, the web page, a desktop app in client mode) ends with the queue's own list.</summary>
public sealed class QueueEventTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("kna-events-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    /// <summary>Removed while it was being analysed: the end of the analysis used to put it back into every list, for good.</summary>
    [FfmpegFact]
    public async Task A_job_removed_during_its_analysis_does_not_come_back()
    {
        var tools = FfmpegLocator.Locate(null, Path.GetTempPath())!;
        string film = Path.Combine(_dir, "a.mkv"), album = Directory.CreateDirectory(Path.Combine(_dir, "Album")).FullName;
        await ProcessRunner.RunAsync(tools.Ffmpeg, ["-v", "error", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=24:duration=2", "-c:v", "libx264", film]);
        await ProcessRunner.RunAsync(tools.Ffmpeg, ["-v", "error", "-f", "lavfi", "-i", "sine=duration=2", Path.Combine(album, "01.flac")]);
        using var q = new QueueService(new SettingsStore(Path.Combine(_dir, "data")), restoreQueue: false);
        Assert.NotNull(q.RefreshTools());
        var shown = new ConcurrentDictionary<Guid, bool>();
        q.JobChanged += j => shown[j.Id] = true;
        q.JobRemoved += id => shown.TryRemove(id, out _);
        q.AddPaths([film], new KnA.Core.Encoding.JobSettings());
        q.AddMusic([album], new KnA.Core.Music.MusicSettings());
        Assert.Equal(2, shown.Count);
        q.Remove(q.Jobs.Select(j => j.Id));
        Assert.Empty(shown);
        for (int i = 0; i < 30 && shown.IsEmpty; i++) await Task.Delay(100);
        Assert.Empty(shown);
    }

    /// <summary>A job that ended after the state was read and before the events were open: no event will ever tell.</summary>
    [Fact]
    public async Task What_happens_while_the_connection_opens_is_not_missed()
    {
        var id = Guid.NewGuid();
        bool events = false;
        using var http = Listen(out var url);
        _ = Task.Run(async () =>
        {
            while (http.IsListening)
            {
                HttpListenerContext c;
                try { c = await http.GetContextAsync(); } catch (Exception) { return; }
                var path = c.Request.Url!.AbsolutePath;
                if (path == "/api/events")
                {
                    events = true;
                    c.Response.ContentType = "text/event-stream";
                    c.Response.SendChunked = true;
                    await c.Response.OutputStream.WriteAsync("retry: 2000\n\n"u8.ToArray());
                    await c.Response.OutputStream.FlushAsync();
                    continue;   // open, and silent
                }
                var body = path switch
                {
                    "/api/version" => """{"app":"KnA","version":"3.3.0","apiVersion":1,"platform":"Linux","name":"fake"}""",
                    "/api/auth/status" => """{"user":{"name":"u","isAdmin":true}}""",
                    "/api/state" => $$$"""{"jobs":[{"id":"{{{id}}}","sourcePath":"/media/a.mkv","status":"{{{(events ? "Done" : "Running")}}}"}],"queue":{"running":{{{(events ? "false" : "true")}}}}}""",
                    _ => "",
                };
                if (body.Length == 0) c.Response.StatusCode = 404;
                await c.Response.OutputStream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(body));
                c.Response.Close();
            }
        });
        await using var remote = new RemoteQueue(new KnaClient(url, "u", "p"), Directory.CreateDirectory(Path.Combine(_dir, "client")).FullName);
        await remote.ConnectAsync();
        for (int i = 0; i < 100 && (remote.IsRunning || remote.Jobs[0].Status != JobStatus.Done); i++) await Task.Delay(100);
        Assert.Equal(JobStatus.Done, Assert.Single(remote.Jobs).Status);
        Assert.False(remote.IsRunning);
        http.Stop();
    }

    private static HttpListener Listen(out string url)
    {
        using (var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
        {
            l.Start();
            url = $"http://127.0.0.1:{((IPEndPoint)l.LocalEndpoint).Port}/";
        }
        var http = new HttpListener();
        http.Prefixes.Add(url);
        http.Start();
        return http;
    }
}
