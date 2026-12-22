using System.Buffers.Binary;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;

namespace KnA.Core.Tools;

/// <summary>
/// A foobar2000 found on this machine. KnA never ships foobar2000 (its licence allows only unmodified installers to be
/// redistributed, foobar2000.org/license): it finds the user's own.
/// </summary>
/// <param name="Folder">Install folder (Windows / Wine) or the <c>.app</c> bundle (macOS).</param>
/// <param name="Executable">foobar2000.exe, or the bundle's binary.</param>
/// <param name="Version">"2.26" and the like, read from the program's version resource / Info.plist; null when unreadable.</param>
/// <param name="Architecture">x86, x64, arm64 or macos: components must be built for it (2.0 release notes).</param>
/// <param name="Portable">A portable install keeps everything in its "profile" subfolder (1.6 release notes).</param>
/// <param name="Profile">The configuration folder, when known.</param>
/// <param name="Bundled">Components that came with foobar2000 (its "components" folder).</param>
/// <param name="UserComponents">Components the user installed (the profile's user-components folder for this architecture).</param>
/// <param name="Source">Where it was found: settings, registry, default folder, wine, applications.</param>
public sealed record Foobar2000Install(string Folder, string Executable, string? Version, string Architecture, bool Portable,
    string? Profile, IReadOnlyList<string> Bundled, IReadOnlyList<string> UserComponents, string Source)
{
    /// <summary>Formats this install reads beyond FFmpeg, through the user's input components (see <see cref="Foobar2000.ExtraFormats"/>).</summary>
    public IReadOnlyList<string> ExtraFormats => Foobar2000.ExtraFormatsOf([.. Bundled, .. UserComponents]);

    public int Major => Version is { } v && int.TryParse(v.Split('.')[0], out var m) ? m : 0;
}

/// <summary>
/// Finds foobar2000 (slice 7.F1). Checked against foobar2000.org/changelog (2026-12-19): 1.6 "New portable install
/// puts all configuration data in 'profile' subfolder of install folder"; 2.0 "For non-portable installs, profile
/// folder is now %appdata%\foobar2000-v2" and "64-bit foobar2000 requires 64-bit builds of components". The per-
/// architecture "user-components-x64" folder name comes from users' profile listings on hydrogenaudio, not from an
/// official page, so any "user-components*" folder is accepted when the expected one is missing.
/// </summary>
public static class Foobar2000
{
    /// <summary>Input components and the formats they add. Only well-known decoders; the full list is shown anyway.</summary>
    private static readonly (string Component, string Formats)[] Decoders =
    [
        ("foo_input_tak", "TAK"), ("foo_input_ofr", "OptimFROG"), ("foo_input_sacd", "SACD ISO / DSD"),
        ("foo_input_dsdiff", "DSDIFF"), ("foo_input_alac", "ALAC"), ("foo_input_monkey", "Monkey's Audio"),
        ("foo_input_tta", "TTA"), ("foo_input_shorten", "Shorten"), ("foo_input_la", "LA"),
        ("foo_input_spc", "SNES SPC"), ("foo_input_vgm", "VGM"), ("foo_gep", "game music (NSF, GBS, SPC…)"),
        ("foo_input_vgmstream", "game audio (vgmstream)"), ("foo_input_vgmstream64", "game audio (vgmstream)"),
        ("foo_openmpt54", "tracker modules (OpenMPT)"), ("foo_openmpt", "tracker modules (OpenMPT)"),
        ("foo_dumb", "tracker modules (DUMB)"), ("foo_midi", "MIDI"), ("foo_sid", "C64 SID"), ("foo_psf", "PSF"),
        ("foo_input_adplug", "AdLib"), ("foo_input_uade", "Amiga (UADE)"),
    ];

    public static IReadOnlyList<string> ExtraFormatsOf(IEnumerable<string> components)
    {
        var have = new HashSet<string>(components, StringComparer.OrdinalIgnoreCase);
        return [.. Decoders.Where(d => have.Contains(d.Component)).Select(d => d.Formats).Distinct()];
    }

    /// <summary>
    /// The install to use: the folder from Settings when given (a portable copy, or an install somewhere else), else
    /// the first one found in the usual places.
    /// </summary>
    public static Foobar2000Install? Find(string? configured) =>
        configured is { Length: > 0 } ? Inspect(configured, "settings") : Candidates().Select(c => Inspect(c.Path, c.Source)).FirstOrDefault(i => i is not null);

    /// <summary>Usual places, by platform. Linux looks only into Wine's default prefix (said, not assumed to work).</summary>
    public static IEnumerable<(string Path, string Source)> Candidates()
    {
        if (Settings.AppEnv.Get("FOOBAR2000") is { } env) yield return (env, "environment");
        if (OperatingSystem.IsWindows())
        {
            foreach (var r in RegistryFolders()) yield return (r, "registry");
            foreach (var pf in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
                if (Environment.GetFolderPath(pf) is { Length: > 0 } root) yield return (Path.Combine(root, "foobar2000"), "default folder");
        }
        else if (OperatingSystem.IsMacOS())
        {
            yield return ("/Applications/foobar2000.app", "applications");
            yield return (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Applications", "foobar2000.app"), "applications");
        }
        else
        {
            var prefix = Environment.GetEnvironmentVariable("WINEPREFIX") is { Length: > 0 } p ? p
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".wine");
            yield return (Path.Combine(prefix, "drive_c", "Program Files", "foobar2000"), "wine");
            yield return (Path.Combine(prefix, "drive_c", "Program Files (x86)", "foobar2000"), "wine");
        }
    }

    /// <summary>Install folders recorded by installers under the Uninstall keys (machine and user, 64- and 32-bit views).</summary>
    [SupportedOSPlatform("windows")]
    private static IEnumerable<string> RegistryFolders()
    {
        var found = new List<string>();
        try
        {
            foreach (var hive in new[] { Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryHive.CurrentUser })
            foreach (var view in new[] { Microsoft.Win32.RegistryView.Registry64, Microsoft.Win32.RegistryView.Registry32 })
            {
                using var root = Microsoft.Win32.RegistryKey.OpenBaseKey(hive, view);
                using var un = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                if (un is null) continue;
                foreach (var name in un.GetSubKeyNames())
                {
                    using var k = un.OpenSubKey(name);
                    if (k?.GetValue("DisplayName") is not string dn || !dn.StartsWith("foobar2000", StringComparison.OrdinalIgnoreCase)) continue;
                    var folder = k.GetValue("InstallLocation") as string;
                    if (string.IsNullOrWhiteSpace(folder))
                        folder = (k.GetValue("DisplayIcon") ?? k.GetValue("UninstallString")) is string s ? Path.GetDirectoryName(s.Split(',')[0].Trim('"', ' ')) : null;
                    if (!string.IsNullOrWhiteSpace(folder) && !found.Contains(folder, StringComparer.OrdinalIgnoreCase)) found.Add(folder.Trim('"'));
                }
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return found;
    }

    /// <summary>Looks at one folder (or foobar2000.exe, or the .app bundle); null when no foobar2000 is there.</summary>
    public static Foobar2000Install? Inspect(string path, string source)
    {
        try
        {
            path = Path.GetFullPath(Environment.ExpandEnvironmentVariables(path.Trim().Trim('"')));
            if (File.Exists(path) && Path.GetFileName(path).Equals("foobar2000.exe", StringComparison.OrdinalIgnoreCase)) path = Path.GetDirectoryName(path)!;
            if (path.EndsWith(".app", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".app" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return InspectMac(path.TrimEnd(Path.DirectorySeparatorChar), source);
            var exe = Path.Combine(path, "foobar2000.exe");
            if (!File.Exists(exe)) return null;
            var arch = PeArchitecture(exe) ?? "x86";
            var version = PeVersion(exe);
            var portableProfile = Path.Combine(path, "profile");
            var portable = Directory.Exists(portableProfile) || File.Exists(Path.Combine(path, "portable_mode_enabled"));
            string? profile = portable ? portableProfile : null;
            if (!portable && OperatingSystem.IsWindows() && Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData) is { Length: > 0 } appData)
                profile = Path.Combine(appData, MajorOf(version) >= 2 ? "foobar2000-v2" : "foobar2000");
            var bundled = ComponentsIn(Path.Combine(path, "components"));
            var user = profile is not null ? UserComponents(profile, arch) : [];
            return new(path, exe, version, arch, portable, profile, bundled, user, source);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    private static Foobar2000Install? InspectMac(string app, string source)
    {
        var exe = Path.Combine(app, "Contents", "MacOS", "foobar2000");
        if (!File.Exists(exe)) return null;
        string? version = null;
        var plist = Path.Combine(app, "Contents", "Info.plist");
        if (File.Exists(plist) && Regex.Match(File.ReadAllText(plist), @"<key>CFBundleShortVersionString</key>\s*<string>([^<]+)</string>") is { Success: true } m)
            version = m.Groups[1].Value.Trim();
        // no official page says where foobar2000 for Mac keeps its profile; ~/Library/foobar2000-v2 with "user-components"
        // is what component authors document (github.com/Stwarf/foo_vis_projectm_mac) and what KnA's CI checks on a real one
        var profile = MacProfile();
        return new(app, exe, version, "macos", false, profile, [], profile is null ? [] : ComponentsIn(Path.Combine(profile, "user-components")), source);
    }

    /// <summary>foobar2000 for Mac's profile, once it has started at least once ($KNA_FOOBAR2000_PROFILE overrides it).</summary>
    private static string? MacProfile()
    {
        if (Settings.AppEnv.Get("FOOBAR2000_PROFILE") is { } env) return env;
        var library = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "foobar2000-v2");
        return Directory.Exists(library) ? library : null;
    }

    private static int MajorOf(string? version) => version is { } v && int.TryParse(v.Split('.')[0], out var m) ? m : 0;

    /// <summary>The profile's components for this architecture: user-components-x64 for x64, user-components for x86.</summary>
    private static IReadOnlyList<string> UserComponents(string profile, string arch)
    {
        if (!Directory.Exists(profile)) return [];
        var expected = Path.Combine(profile, arch == "x86" ? "user-components" : "user-components-" + arch);
        if (Directory.Exists(expected)) return ComponentsIn(expected);
        return [.. Directory.EnumerateDirectories(profile, "user-components*").SelectMany(ComponentsIn).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Component names in a folder: one subfolder per component (v2), loose foo_*.dll files (v1) or foo_*.component bundles (Mac).</summary>
    private static IReadOnlyList<string> ComponentsIn(string folder)
    {
        if (!Directory.Exists(folder)) return [];
        var names = Directory.EnumerateDirectories(folder).Select(d => d.EndsWith(".component", StringComparison.OrdinalIgnoreCase) ? Path.GetFileNameWithoutExtension(d) : Path.GetFileName(d))
            .Concat(Directory.EnumerateFiles(folder, "*.dll").Select(Path.GetFileNameWithoutExtension))
            .Where(n => n is { Length: > 0 } && n.StartsWith("foo_", StringComparison.OrdinalIgnoreCase));
        return [.. names.Select(n => n!).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>foo_kna's package shipped with KnA (Windows and macOS packages: tools/foo_kna), or $KNA_FOO_KNA.</summary>
    public static string? BundledCompanion()
    {
        if (Settings.AppEnv.Get("FOO_KNA") is { } env && File.Exists(env)) return env;
        var bundled = Path.Combine(AppContext.BaseDirectory, "tools", "foo_kna", "foo_kna.fb2k-component");
        return File.Exists(bundled) ? bundled : null;
    }

    /// <summary>
    /// Installs foo_kna into the profile's user-components folder for this build (what foobar2000 itself does with a
    /// .fb2k-component: one folder per component). foobar2000 must be closed, or the DLL in use could not be replaced
    /// and the new one would load only at the next start. <paramref name="knaProgram"/> (KnA's desktop program) is
    /// written next to it for the "Send to KnA" menu. Returns the DLL written; throws with the reason.
    /// </summary>
    public static string InstallCompanion(Foobar2000Install fb, string package, Func<bool>? running = null, string? knaProgram = null, IReadOnlyList<Music.MusicPreset>? presets = null)
    {
        if (fb.Profile is null) throw new InvalidOperationException(fb.Architecture == "macos"
            ? Localization.L.T("Start foobar2000 once, then close it: its profile folder does not exist yet.")
            : Localization.L.T("foobar2000's profile folder is not known on this system."));
        if ((running ?? IsRunning)()) throw new InvalidOperationException(Localization.L.T("Close foobar2000 first: its components can be changed only while it is closed."));
        using var zip = System.IO.Compression.ZipFile.OpenRead(package);
        if (fb.Architecture == "macos") return InstallMacBundle(fb, zip, knaProgram, presets);
        var entry = CompanionEntry(zip, fb)
                    ?? throw new InvalidOperationException(Localization.L.T("This foo_kna package has no {0} build.", fb.Architecture));
        var dll = CompanionDll(fb.Profile, fb);
        var folder = Path.GetDirectoryName(dll)!;
        Directory.CreateDirectory(folder);
        var tmp = dll + ".new";
        System.IO.Compression.ZipFileExtensions.ExtractToFile(entry, tmp, overwrite: true);
        File.Move(tmp, dll, overwrite: true);
        // "Send to KnA" (foobar2000's context menu) starts this program with the selected files
        var txt = Path.Combine(folder, "kna.txt");
        if (knaProgram is { Length: > 0 }) { File.WriteAllText(txt, knaProgram, new System.Text.UTF8Encoding(false)); UpdateMenu(fb, presets ?? []); }
        return dll;
    }

    /// <summary>The whole foo_kna.component bundle, unpacked beside the old one and swapped in.</summary>
    private static string InstallMacBundle(Foobar2000Install fb, System.IO.Compression.ZipArchive zip, string? knaProgram, IReadOnlyList<Music.MusicPreset>? presets)
    {
        const string prefix = "mac/foo_kna.component/";
        var dll = CompanionDll(fb.Profile!, fb);
        var folder = Path.Combine(fb.Profile!, "user-components");
        var bundle = Path.Combine(folder, "foo_kna.component");
        var fresh = Path.Combine(folder, ".foo_kna.new");
        var files = zip.Entries.Where(e => e.FullName.StartsWith(prefix, StringComparison.Ordinal) && e.Name.Length > 0).ToList();
        if (files.Count == 0) throw new InvalidOperationException(Localization.L.T("This foo_kna package has no {0} build.", fb.Architecture));
        if (Directory.Exists(fresh)) Directory.Delete(fresh, true);
        try
        {
            foreach (var e in files)
            {
                var to = Path.GetFullPath(Path.Combine(fresh, e.FullName[prefix.Length..]));
                if (!to.StartsWith(fresh + Path.DirectorySeparatorChar, StringComparison.Ordinal)) throw new InvalidDataException(e.FullName);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                System.IO.Compression.ZipFileExtensions.ExtractToFile(e, to);
            }
            if (Directory.Exists(bundle)) Directory.Delete(bundle, true);
            Directory.Move(fresh, bundle);
        }
        finally { if (Directory.Exists(fresh)) Directory.Delete(fresh, true); }
        // beside the bundle, not inside it: a file more would break its signature
        if (knaProgram is { Length: > 0 }) { File.WriteAllText(Path.Combine(folder, "foo_kna.txt"), knaProgram, new System.Text.UTF8Encoding(false)); UpdateMenu(fb, presets ?? []); }
        return dll;
    }

    /// <summary>
    /// KnA's music destinations and the saved music presets for foo_kna's "Send to KnA for" menu ("id, tab, name" lines), written next to it when
    /// "Send to KnA" is set up there and they changed (foobar2000 shows them from its next start). True when written.
    /// </summary>
    public static bool UpdateMenu(Foobar2000Install fb, IReadOnlyList<Music.MusicPreset> presets)
    {
        if (fb.Profile is null) return false;
        var folder = fb.Architecture == "macos" ? Path.Combine(fb.Profile, "user-components") : Path.GetDirectoryName(CompanionDll(fb.Profile, fb))!;
        var name = fb.Architecture == "macos" ? "foo_kna" : "kna";
        try
        {
            if (!File.Exists(Path.Combine(folder, name + ".txt"))) return false;
            var file = Path.Combine(folder, name + "-menu.txt");
            // one line each; "/" separates submenus in foobar2000's command names
            static string Plain(string s) => string.Join(' ', s.Split(['\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Replace(" / ", ", ").Replace('/', '-');
            var text = string.Concat(Music.MusicPresets.Destinations(presets).Select(d => d.Id + "\t" + Plain(d.DisplayName) + "\n"));
            if (File.Exists(file) && File.ReadAllText(file) == text) return false;
            File.WriteAllText(file, text, new System.Text.UTF8Encoding(false));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The package's layout: the 32-bit DLL at the root, "x64/" and "ARM64EC/" for the others; the Mac one has "mac/foo_kna.component".</summary>
    private static System.IO.Compression.ZipArchiveEntry? CompanionEntry(System.IO.Compression.ZipArchive zip, Foobar2000Install fb)
    {
        var name = fb.Architecture switch { "x86" => "foo_kna.dll", "x64" => "x64/foo_kna.dll", "macos" => "mac/foo_kna.component/Contents/MacOS/foo_kna", _ => "ARM64EC/foo_kna.dll" };
        return zip.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/').Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    private static string CompanionDll(string profile, Foobar2000Install fb) => fb.Architecture == "macos"
        ? Path.Combine(profile, "user-components", "foo_kna.component", "Contents", "MacOS", "foo_kna") :
        Path.Combine(profile, fb.Architecture == "x86" ? "user-components" : "user-components-" + fb.Architecture, "foo_kna", "foo_kna.dll");

    /// <summary>foo_kna is installed, but it is not the one of this KnA's package (compared by content).</summary>
    public static bool CompanionOutdated(Foobar2000Install fb, string package)
    {
        try
        {
            if (fb.Profile is null || CompanionDll(fb.Profile, fb) is var dll && !File.Exists(dll)) return false;
            using var zip = System.IO.Compression.ZipFile.OpenRead(package);
            if (CompanionEntry(zip, fb) is not { } entry) return false;
            using var ours = entry.Open();
            using var theirs = File.OpenRead(dll);
            return entry.Length != theirs.Length || !System.Security.Cryptography.SHA256.HashData(ours).AsSpan().SequenceEqual(System.Security.Cryptography.SHA256.HashData(theirs));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return false; }
    }

    private static bool IsRunning()
    {
        var all = System.Diagnostics.Process.GetProcessesByName("foobar2000");
        foreach (var p in all) p.Dispose();
        return all.Length > 0;
    }

    /// <summary>The PE header's machine type: 0x14C x86, 0x8664 x64 (also ARM64EC / ARM64X), 0xAA64 arm64.</summary>
    public static string? PeArchitecture(string exe)
    {
        Span<byte> head = stackalloc byte[4096];
        using var f = File.OpenRead(exe);
        var n = f.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        if (n < 0x40 || head[0] != 'M' || head[1] != 'Z') return null;
        var pe = BinaryPrimitives.ReadInt32LittleEndian(head[0x3C..]);
        if (pe < 0 || pe + 6 > n || head[pe] != 'P' || head[pe + 1] != 'E' || head[pe + 2] != 0 || head[pe + 3] != 0) return null;
        return BinaryPrimitives.ReadUInt16LittleEndian(head[(pe + 4)..]) switch
        {
            0x014C => "x86",
            0x8664 => "x64",
            0xAA64 => "arm64",
            _ => null,
        };
    }

    /// <summary>
    /// File version from the version resource's VS_FIXEDFILEINFO (signature 0xFEEF04BD), read directly so it works on
    /// every platform: "2.26" or "2.25.7" (trailing zero parts dropped).
    /// </summary>
    public static string? PeVersion(string exe)
    {
        var bytes = File.ReadAllBytes(exe);
        ReadOnlySpan<byte> sig = [0xBD, 0x04, 0xEF, 0xFE];
        var at = bytes.AsSpan().LastIndexOf(sig);
        if (at < 0 || at + 16 > bytes.Length) return null;
        var ms = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at + 8));
        var ls = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at + 12));
        int[] parts = [(int)(ms >> 16), (int)(ms & 0xFFFF), (int)(ls >> 16), (int)(ls & 0xFFFF)];
        var keep = 4;
        while (keep > 2 && parts[keep - 1] == 0) keep--;
        return parts[0] == 0 && parts[1] == 0 ? null : string.Join('.', parts.Take(keep));
    }
}
