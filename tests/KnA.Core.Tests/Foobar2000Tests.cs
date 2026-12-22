using KnA.Core.Tools;
using Xunit;

namespace KnA.Core.Tests;

public class Foobar2000Tests
{
    /// <summary>A minimal PE file: MZ header, PE signature with the machine type, then a VS_FIXEDFILEINFO.</summary>
    private static byte[] FakeExe(ushort machine, int major, int minor, int build = 0, int rev = 0)
    {
        var b = new byte[1024];
        b[0] = (byte)'M'; b[1] = (byte)'Z';
        BitConverter.GetBytes(0x80).CopyTo(b, 0x3C);
        b[0x80] = (byte)'P'; b[0x81] = (byte)'E';
        BitConverter.GetBytes(machine).CopyTo(b, 0x84);
        var at = 0x200;
        BitConverter.GetBytes(0xFEEF04BDu).CopyTo(b, at);
        BitConverter.GetBytes(0x00010000u).CopyTo(b, at + 4);
        BitConverter.GetBytes((uint)(major << 16 | minor)).CopyTo(b, at + 8);
        BitConverter.GetBytes((uint)(build << 16 | rev)).CopyTo(b, at + 12);
        return b;
    }

    private static string Temp()
    {
        var d = Path.Combine(Path.GetTempPath(), "kna-fb2k-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    [Fact]
    public void A_portable_x64_install_is_found_with_its_version_and_the_users_components()
    {
        var dir = Temp();
        try
        {
            File.WriteAllBytes(Path.Combine(dir, "foobar2000.exe"), FakeExe(0x8664, 2, 25, 7));
            Directory.CreateDirectory(Path.Combine(dir, "components"));
            File.WriteAllText(Path.Combine(dir, "components", "foo_input_std.dll"), "");
            File.WriteAllText(Path.Combine(dir, "components", "not_a_component.dll"), "");
            Directory.CreateDirectory(Path.Combine(dir, "profile", "user-components-x64", "foo_input_tak"));
            Directory.CreateDirectory(Path.Combine(dir, "profile", "user-components-x64", "foo_input_sacd"));
            Directory.CreateDirectory(Path.Combine(dir, "profile", "user-components", "foo_old_x86_only"));

            var fb = Foobar2000.Find(Path.Combine(dir, "foobar2000.exe"));

            Assert.NotNull(fb);
            Assert.Equal(dir, fb.Folder);
            Assert.Equal("2.25.7", fb.Version);
            Assert.Equal(2, fb.Major);
            Assert.Equal("x64", fb.Architecture);
            Assert.True(fb.Portable);
            Assert.Equal(Path.Combine(dir, "profile"), fb.Profile);
            Assert.Equal(["foo_input_std"], fb.Bundled);
            Assert.Equal(["foo_input_sacd", "foo_input_tak"], fb.UserComponents); // the x86-only folder is not this build's
            Assert.Equal(["TAK", "SACD ISO / DSD"], fb.ExtraFormats);
            Assert.Equal("settings", fb.Source);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_32_bit_v1_install_reads_loose_dlls_and_a_missing_one_is_null()
    {
        var dir = Temp();
        try
        {
            Assert.Null(Foobar2000.Find(dir));
            File.WriteAllBytes(Path.Combine(dir, "foobar2000.exe"), FakeExe(0x014C, 1, 6, 17));
            Directory.CreateDirectory(Path.Combine(dir, "profile", "user-components"));
            File.WriteAllText(Path.Combine(dir, "profile", "user-components", "foo_openmpt54.dll"), "");

            var fb = Foobar2000.Inspect(dir, "registry");

            Assert.NotNull(fb);
            Assert.Equal("1.6.17", fb.Version);
            Assert.Equal("x86", fb.Architecture);
            Assert.Equal(["foo_openmpt54"], fb.UserComponents);
            Assert.Equal(["tracker modules (OpenMPT)"], fb.ExtraFormats);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_mac_bundle_gives_its_version_from_info_plist()
    {
        var dir = Temp();
        try
        {
            var app = Path.Combine(dir, "foobar2000.app");
            Directory.CreateDirectory(Path.Combine(app, "Contents", "MacOS"));
            File.WriteAllText(Path.Combine(app, "Contents", "MacOS", "foobar2000"), "");
            File.WriteAllText(Path.Combine(app, "Contents", "Info.plist"),
                "<plist><dict><key>CFBundleShortVersionString</key>\n  <string>2.26</string></dict></plist>");

            var fb = Foobar2000.Inspect(app, "applications");

            Assert.NotNull(fb);
            Assert.Equal("2.26", fb.Version);
            Assert.Equal("macos", fb.Architecture);
            Assert.Empty(fb.UserComponents);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void On_a_mac_the_whole_bundle_is_installed_and_replaced()
    {
        var dir = Temp();
        try
        {
            var app = Path.Combine(dir, "foobar2000.app");
            Directory.CreateDirectory(Path.Combine(app, "Contents", "MacOS"));
            File.WriteAllText(Path.Combine(app, "Contents", "MacOS", "foobar2000"), "");
            var profile = Path.Combine(dir, "foobar2000-v2");
            var bundle = Path.Combine(profile, "user-components", "foo_kna.component");
            Directory.CreateDirectory(Path.Combine(bundle, "Contents"));
            File.WriteAllText(Path.Combine(bundle, "Contents", "old"), "");
            var package = Path.Combine(dir, "foo_kna.fb2k-component");
            using (var zip = System.IO.Compression.ZipFile.Open(package, System.IO.Compression.ZipArchiveMode.Create))
            {
                using (var w = new StreamWriter(zip.CreateEntry("mac/foo_kna.component/Contents/Info.plist").Open())) w.Write("plist");
                using (var w = new StreamWriter(zip.CreateEntry("mac/foo_kna.component/Contents/MacOS/foo_kna").Open())) w.Write("macho");
            }
            var fb = Foobar2000.Inspect(app, "applications")! with { Profile = profile };

            var installed = Foobar2000.InstallCompanion(fb, package, () => false, "/Applications/KnA.app/Contents/MacOS/KnA");

            Assert.Equal(Path.Combine(bundle, "Contents", "MacOS", "foo_kna"), installed);
            Assert.Equal("macho", File.ReadAllText(installed));
            Assert.False(File.Exists(Path.Combine(bundle, "Contents", "old")));
            Assert.Equal("/Applications/KnA.app/Contents/MacOS/KnA", File.ReadAllText(Path.Combine(profile, "user-components", "foo_kna.txt")));
            Assert.False(Foobar2000.CompanionOutdated(fb, package));
            Assert.True(File.Exists(Path.Combine(profile, "user-components", "foo_kna-menu.txt")));
            Assert.Equal(3, Directory.GetFileSystemEntries(Path.Combine(profile, "user-components")).Length);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Not_an_executable_gives_no_architecture_or_version()
    {
        var dir = Temp();
        try
        {
            var f = Path.Combine(dir, "x.exe");
            File.WriteAllText(f, "hello");
            Assert.Null(Foobar2000.PeArchitecture(f));
            Assert.Null(Foobar2000.PeVersion(f));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Foo_kna_is_installed_into_the_profile_for_this_build_and_only_while_foobar2000_is_closed()
    {
        var dir = Temp();
        try
        {
            File.WriteAllBytes(Path.Combine(dir, "foobar2000.exe"), FakeExe(0x8664, 2, 26));
            Directory.CreateDirectory(Path.Combine(dir, "profile"));
            var package = Path.Combine(dir, "foo_kna.fb2k-component");
            using (var zip = System.IO.Compression.ZipFile.Open(package, System.IO.Compression.ZipArchiveMode.Create))
            {
                using (var w = new StreamWriter(zip.CreateEntry("foo_kna.dll").Open())) w.Write("x86");
                using (var w = new StreamWriter(zip.CreateEntry("x64/foo_kna.dll").Open())) w.Write("x64");
            }
            var fb = Foobar2000.Inspect(dir, "settings")!;

            var ex = Assert.Throws<InvalidOperationException>(() => Foobar2000.InstallCompanion(fb, package, () => true));
            Assert.Contains("Close foobar2000", ex.Message);

            var dll = Foobar2000.InstallCompanion(fb, package, () => false, @"C:\KnA\KnA.exe");
            Assert.Equal(@"C:\KnA\KnA.exe", File.ReadAllText(Path.Combine(Path.GetDirectoryName(dll)!, "kna.txt")));
            // the "Send to KnA for" menu: one "id, tab, name" line per destination, no "/" in a name
            var menu = Path.Combine(Path.GetDirectoryName(dll)!, "kna-menu.txt");
            var lines = File.ReadAllLines(menu).Select(l => l.Split('\t')).ToList();
            Assert.Equal(KnA.Core.Settings.QuickMode.MusicDestinations.Select(d => d.Id), lines.Select(l => l[0]));
            Assert.All(lines, l => Assert.True(l.Length == 2 && l[1].Length > 0 && !l[1].Contains('/')));
            Assert.False(Foobar2000.UpdateMenu(fb, []));   // nothing changed
            var gym = KnA.Core.Music.MusicPresets.Save([], "Gym / car", new()).List;   // a saved preset is listed too
            Assert.True(Foobar2000.UpdateMenu(fb, gym));
            Assert.Equal($"{gym[0].Id}\tGym, car", File.ReadAllLines(menu)[^1]);
            File.WriteAllText(menu, "old");
            Assert.True(Foobar2000.UpdateMenu(fb, []));
            Assert.Equal(Path.Combine(dir, "profile", "user-components-x64", "foo_kna", "foo_kna.dll"), dll);
            Assert.Equal("x64", File.ReadAllText(dll));
            Assert.False(Foobar2000.CompanionOutdated(fb, package));
            File.WriteAllText(dll, "old");
            Assert.True(Foobar2000.CompanionOutdated(fb, package));
            Assert.Contains("foo_kna", Foobar2000.Inspect(dir, "settings")!.UserComponents);
        }
        finally { Directory.Delete(dir, true); }
    }
}
