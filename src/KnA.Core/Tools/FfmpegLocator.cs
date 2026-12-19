namespace KnA.Core.Tools;

public sealed record FfmpegTools(string Ffmpeg, string Ffprobe, string? Scxvid, string? DoviTool = null, string? Hdr10PlusTool = null, string? VsPipe = null)
{
    /// <summary>Standalone Fraunhofer AAC encoder (shipped with KnA, or installed by the component manager).</summary>
    public string? Fdkaac { get; init; }
    /// <summary>qaac64 (Windows), only when Apple's CoreAudioToolbox can be loaded by it.</summary>
    public string? Qaac { get; init; }
    /// <summary>rigaya's hardware encoders: NVEncC (NVIDIA), QSVEncC (Intel), VCEEncC (AMD).</summary>
    public string? NvencC { get; init; }
    public string? QsvencC { get; init; }
    public string? VceencC { get; init; }
    /// <summary>MKVToolNix's mkvmerge: writes the Dolby Vision configuration record FFmpeg can't (see Queue.HdrMetadata).</summary>
    public string? Mkvmerge { get; init; }
    /// <summary>sacd_extract (sacd-ripper): reads SACD ISO images, decoding DST (shipped with KnA).</summary>
    public string? SacdExtract { get; init; }
}

/// <summary>Tool ids accepted in <see cref="Settings.AppSettings.ToolPaths"/>.</summary>
public static class ToolIds
{
    public const string Ffprobe = "ffprobe", Fdkaac = "fdkaac", DoviTool = "dovi_tool", Hdr10PlusTool = "hdr10plus_tool",
        VsPipe = "vspipe", Scxvid = "scxvid", Python = "python", Qaac = "qaac", NvencC = "nvencc", QsvencC = "qsvencc", VceencC = "vceencc",
        Mkvmerge = "mkvmerge", SacdExtract = "sacd_extract";
    public static readonly string[] All = [Ffprobe, Fdkaac, DoviTool, Hdr10PlusTool, VsPipe, Scxvid, Python, Qaac, NvencC, QsvencC, VceencC, Mkvmerge, SacdExtract];
}

/// <summary>
/// Finds the external programs. Order: configured path → KnA-managed copies in the data folder
/// (installed by the component manager) → next to the app → PATH → Homebrew / jellyfin-ffmpeg.
/// </summary>
public static class FfmpegLocator
{
    public static string ExeName(string name) => OperatingSystem.IsWindows() ? name + ".exe" : name;

    public static string ManagedDir(string dataDirectory, string component) =>
        component == "ffmpeg" ? KnA.Core.Settings.AppPaths.Ffmpeg(dataDirectory) : Path.Combine(KnA.Core.Settings.AppPaths.Tools(dataDirectory), component);

    public static FfmpegTools? Locate(string? configuredFfmpeg, string dataDirectory) =>
        Locate(configuredFfmpeg, dataDirectory, null);

    /// <summary>
    /// <paramref name="toolPaths"/>: user-chosen executables (tool id → path); a missing file is ignored
    /// and the normal search applies.
    /// </summary>
    public static FfmpegTools? Locate(string? configuredFfmpeg, string dataDirectory, IReadOnlyDictionary<string, string>? toolPaths)
    {
        string? Custom(string id) => toolPaths?.GetValueOrDefault(id) is { Length: > 0 } p && File.Exists(p) ? p : null;
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(configuredFfmpeg))
            candidates.Add(Directory.Exists(configuredFfmpeg) ? Path.Combine(configuredFfmpeg, ExeName("ffmpeg")) : configuredFfmpeg);
        if (KnA.Core.Settings.AppEnv.Get("FFMPEG") is { } env) candidates.Add(env);
        candidates.Add(Path.Combine(ManagedDir(dataDirectory, "ffmpeg"), ExeName("ffmpeg")));
        candidates.Add(Path.Combine(dataDirectory, "ffmpeg", ExeName("ffmpeg")));   // portable copies of KnA ≤ 3.1.1
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "tools", "ffmpeg", ExeName("ffmpeg")));   // bundled (portable packages)
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "ffmpeg", ExeName("ffmpeg")));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, ExeName("ffmpeg")));
        candidates.AddRange(SearchPath("ffmpeg"));
        if (OperatingSystem.IsMacOS()) candidates.AddRange(["/opt/homebrew/bin/ffmpeg", "/usr/local/bin/ffmpeg"]);
        if (OperatingSystem.IsLinux()) candidates.Add("/usr/lib/jellyfin-ffmpeg/ffmpeg");

        foreach (var ff in candidates.Where(File.Exists))
        {
            var dir = Path.GetDirectoryName(ff)!;
            var probe = Custom(ToolIds.Ffprobe) ?? Path.Combine(dir, ExeName("ffprobe"));
            if (!File.Exists(probe)) probe = SearchPath("ffprobe").FirstOrDefault() ?? "";
            if (File.Exists(probe))
                return new FfmpegTools(ff, probe,
                    Custom(ToolIds.Scxvid) ?? LocateTool(["scxvid", "SCXvid"], dataDirectory, dir),
                    Custom(ToolIds.DoviTool) ?? LocateTool(["dovi_tool"], dataDirectory, dir),
                    Custom(ToolIds.Hdr10PlusTool) ?? LocateTool(["hdr10plus_tool"], dataDirectory, dir),
                    Custom(ToolIds.VsPipe) ?? LocateVsPipe(dataDirectory))
                {
                    Fdkaac = Custom(ToolIds.Fdkaac) ?? LocateFdkaac(dataDirectory, dir),
                    Qaac = Custom(ToolIds.Qaac) ?? LocateQaac(dataDirectory),
                    NvencC = Custom(ToolIds.NvencC) ?? LocateTool(["NVEncC64", "nvencc"], dataDirectory, Path.Combine(KnA.Core.Settings.AppPaths.Tools(dataDirectory), "nvencc")),
                    QsvencC = Custom(ToolIds.QsvencC) ?? LocateTool(["QSVEncC64", "qsvencc"], dataDirectory, Path.Combine(KnA.Core.Settings.AppPaths.Tools(dataDirectory), "qsvencc")),
                    VceencC = Custom(ToolIds.VceencC) ?? LocateTool(["VCEEncC64", "vceencc"], dataDirectory, Path.Combine(KnA.Core.Settings.AppPaths.Tools(dataDirectory), "vceencc")),
                    Mkvmerge = Custom(ToolIds.Mkvmerge) ?? LocateMkvmerge(dataDirectory),
                    SacdExtract = Custom(ToolIds.SacdExtract) ?? LocateSacdExtract(dataDirectory),
                };
        }
        return null;
    }

    /// <summary>
    /// mkvmerge: KnA's copy (tools/mkvtoolnix in the data folder, then the one shipped with the program — on Linux a
    /// small launcher script next to its libraries), Homebrew, PATH (the Docker image's package).
    /// </summary>
    public static string? LocateMkvmerge(string dataDirectory)
    {
        foreach (var dir in new[] { ManagedDir(dataDirectory, "mkvtoolnix"), Path.Combine(AppContext.BaseDirectory, "tools", "mkvtoolnix") })
            if (File.Exists(Path.Combine(dir, ExeName("mkvmerge")))) return Path.Combine(dir, ExeName("mkvmerge"));
        return LocateTool(["mkvmerge"], dataDirectory);
    }

    /// <summary>sacd_extract: $KNA_SACD_EXTRACT, "tools/sacd_extract" next to the app (release bundles, Docker image), PATH.</summary>
    public static string? LocateSacdExtract(string dataDirectory)
    {
        if (Settings.AppEnv.Get("SACD_EXTRACT") is { } env && File.Exists(env)) return env;
        var bundled = Path.Combine(AppContext.BaseDirectory, "tools", "sacd_extract", ExeName("sacd_extract"));
        return File.Exists(bundled) ? bundled : LocateTool(["sacd_extract"], dataDirectory, ManagedDir(dataDirectory, "sacd_extract"));
    }

    /// <summary>fpcalc (Chromaprint's fingerprinter): $KNA_FPCALC, "tools/fpcalc" next to the app (release bundles), PATH.</summary>
    public static string? LocateFpcalc(string dataDirectory)
    {
        if (Settings.AppEnv.Get("FPCALC") is { } env && File.Exists(env)) return env;
        var bundled = Path.Combine(AppContext.BaseDirectory, "tools", "fpcalc", ExeName("fpcalc"));
        return File.Exists(bundled) ? bundled : LocateTool(["fpcalc"], dataDirectory, ManagedDir(dataDirectory, "fpcalc"));
    }

    /// <summary>fdkaac: $KNA_FDKAAC, component folder, "tools" next to the app (release bundles), next to FFmpeg, PATH.</summary>
    public static string? LocateFdkaac(string dataDirectory, string? ffmpegDir = null)
    {
        if (Settings.AppEnv.Get("FDKAAC") is { } env && File.Exists(env)) return env;
        foreach (var bundled in new[] { Path.Combine(AppContext.BaseDirectory, "tools", "fdkaac", ExeName("fdkaac")), Path.Combine(AppContext.BaseDirectory, "tools", ExeName("fdkaac")) })
            if (File.Exists(bundled)) return bundled;
        return LocateTool(["fdkaac"], dataDirectory, ffmpegDir);
    }

    /// <summary>
    /// qaac64.exe (Windows only) when Apple's CoreAudioToolbox is reachable: QTfiles64 next to it (extracted from the
    /// iTunes installer by the component manager), or an installed iTunes / Apple Application Support.
    /// </summary>
    public static string? LocateQaac(string dataDirectory)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var exe = LocateTool(["qaac64"], dataDirectory, Path.Combine(KnA.Core.Settings.AppPaths.Tools(dataDirectory), "qaac"));
        if (exe is null) return null;
        var dir = Path.GetDirectoryName(exe)!;
        var common = Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles);
        var program = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        bool coreAudio = new[]
        {
            Path.Combine(dir, "QTfiles64"), dir, Path.Combine(common, "Apple", "Apple Application Support"), Path.Combine(program, "iTunes"),
        }.Any(d => File.Exists(Path.Combine(d, "CoreAudioToolbox.dll")));
        return coreAudio ? exe : null;
    }

    /// <summary>
    /// vspipe: $KNA_VSPIPE, KnA's portable VapourSynth (data folder, then the one shipped with the program), PATH,
    /// the VapourSynth installer folders. KnA's portable one is prepared (configuration written) when found.
    /// </summary>
    public static string? LocateVsPipe(string? dataDirectory = null)
    {
        var found = FindVsPipe(dataDirectory);
        if (found is not null && dataDirectory is not null) VapourSynthRuntime.Prepare(found, dataDirectory);
        return found;
    }

    private static string? FindVsPipe(string? dataDirectory)
    {
        if (KnA.Core.Settings.AppEnv.Get("VSPIPE") is { } env && File.Exists(env)) return env;
        // VapourSynth portable bundled with KnA or installed by the component manager.
        var roots = new List<string> { Path.Combine(AppContext.BaseDirectory, "tools", "vapoursynth") };
        if (dataDirectory is not null) roots.Insert(0, Path.Combine(KnA.Core.Settings.AppPaths.Tools(dataDirectory), "vapoursynth"));
        foreach (var root in roots)
        {
            if (File.Exists(Path.Combine(root, ExeName("vspipe")))) return Path.Combine(root, ExeName("vspipe"));
            // R74+ (pip package inside a portable Python): Lib\site-packages\vapoursynth\vspipe.exe
            var inPackage = Path.Combine(root, "Lib", "site-packages", "vapoursynth", ExeName("vspipe"));
            if (File.Exists(inPackage)) return inPackage;
            // Linux/macOS: <root>/lib/python3.N/site-packages/vapoursynth/vspipe
            var lib = Path.Combine(root, "lib");
            if (!OperatingSystem.IsWindows() && Directory.Exists(lib))
                foreach (var py in Directory.EnumerateDirectories(lib, "python3.*").OrderByDescending(d => d.Length).ThenByDescending(d => d))
                    if (Path.Combine(py, "site-packages", "vapoursynth", "vspipe") is var p && File.Exists(p)) return p;
        }
        var found = SearchPath("vspipe").FirstOrDefault() ?? SearchPath("VSPipe").FirstOrDefault();
        if (found is not null) return found;
        if (OperatingSystem.IsWindows())
            foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) + "\\Programs" })
                foreach (var rel in new[] { "VapourSynth\\core\\vspipe.exe", "VapourSynth\\vspipe.exe" })
                    if (File.Exists(Path.Combine(root, rel))) return Path.Combine(root, rel);
        if (OperatingSystem.IsMacOS())
            foreach (var p in new[] { "/opt/homebrew/bin/vspipe", "/usr/local/bin/vspipe" })
                if (File.Exists(p)) return p;
        return null;
    }

    public static string? LocateTool(string[] names, string dataDirectory, string? extraDir = null)
    {
        var dirs = new List<string>();
        foreach (var n in names) dirs.Add(ManagedDir(dataDirectory, n.ToLowerInvariant()));
        if (extraDir is not null) dirs.Add(extraDir);
        // Programs shipped with an installed package or a Docker image: <program folder>/tools/<name>.
        foreach (var n in names) dirs.Add(Path.Combine(AppContext.BaseDirectory, "tools", n.ToLowerInvariant()));
        dirs.Add(AppContext.BaseDirectory);
        dirs.Add(Path.Combine(dataDirectory, "ffmpeg"));
        foreach (var n in names) dirs.Add(Path.Combine(dataDirectory, "tools", n.ToLowerInvariant()));   // portable copies of KnA ≤ 3.1.1
        if (OperatingSystem.IsMacOS()) dirs.AddRange(["/opt/homebrew/bin", "/usr/local/bin"]);
        foreach (var dir in dirs)
            foreach (var n in names)
                if (File.Exists(Path.Combine(dir, ExeName(n)))) return Path.Combine(dir, ExeName(n));
        return names.SelectMany(SearchPath).FirstOrDefault();
    }

    private static IEnumerable<string> SearchPath(string tool) => SearchPathExact(ExeName(tool));

    private static IEnumerable<string> SearchPathExact(string file)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string full;
            try { full = Path.Combine(dir.Trim('"'), file); }
            catch (ArgumentException) { continue; }
            if (File.Exists(full)) yield return full;
        }
    }
}
