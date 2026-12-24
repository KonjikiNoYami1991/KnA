using KnA.Core.Music;
using KnA.Core.Tools;

namespace KnA.Core.Tests;

/// <summary>Converter presets as a real foobar2000 2.26.4 saved them (KnA's CI, 2026-12-24).</summary>
public sealed class FoobarPresetTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("kna-fbpreset-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private const string CommandLine = "F2B9BA60-9610-4A47-A3EC-2AB67A7E76FC";

    private static string Ini(string hex, string extra = "", string id = CommandLine, string pattern = "%title%") =>
        $"encodingID={id}\r\n" + (hex.Length > 0 ? $"encodingParams={Convert.ToBase64String(Convert.FromHexString(hex))}\r\n" : "")
        + $"fileNamePattern={pattern}\r\noutputFolder={{ask}}\r\nifExists=ask\r\ndecodePostProcess=1\r\ntransferPictures=1\r\ntransferReplayGain=0\r\ntransferTags=1\r\n{extra}";

    [Theory]
    [InlineData("0136206CD29A574588E35F63BDE6AED705000000", "FLAC 5", 0)]
    [InlineData("E53F0D380FDC7C448028AF4089AB65BD", "ALAC", 0)]
    [InlineData("1652D0D54E605B49B34626553E2D4AF50201", "MP3 V2", 0)]
    [InlineData("1652D0D54E605B49B34626553E2D4AF5FF01", "MP3 320k", 0)]
    [InlineData("F03CFC0971CB7141BA9C680D77C0A048000000004000000000000000", "AAC 128k", 1)]
    [InlineData("F03CFC0971CB7141BA9C680D77C0A048030000008000000000000000", "AAC 128k", 0)]
    [InlineData("F03CFC0971CB7141BA9C680D77C0A048030000002000000001000000", "AAC 32k", 1)]
    [InlineData("92DD85EF60C89F449A8CF900BB440500000000008000000000000000", "AAC 128k", 0)]
    [InlineData("92DD85EF60C89F449A8CF900BB440500040000008000000000000000", "AAC 128k", 1)]
    [InlineData("69F42902AE613949BFAAE0E6D1579090010000005000000000000000", "AAC 80k", 0)]
    [InlineData("2FB4303F2D9FB244916595491B09E11B35", "AAC 128k", 2)]
    [InlineData("2A366F451A42E741B618C5CFA5D579B400000000800000000000000000000000", "Opus 128k", 0)]
    [InlineData("2A366F451A42E741B618C5CFA5D579B400000000800000000200000000000000", "Opus 128k", 1)]
    [InlineData("B858168ABDB5F949911E9192613967E40100000000000000000040010000", "WavPack", 0)]
    [InlineData("B858168ABDB5F949911E9192613967E40100000000000000010040010000", "WavPack", 1)]
    [InlineData("0FAB41A0BFAA2B4CBB02A6DEA9F1BF46F4010000", "Vorbis q5", 0)]
    [InlineData("75EA9BB9456D5F4CB7B6D99A4BE8FD68D0070000", "FLAC 8", 1)]
    [InlineData("8C4992AFCF5E33448AB849885C71D1542000000000000000040000004F7075730B0000006F707573656E632E657865040000006F707573340000002D2D7175696574202D2D6269747261746520313238202D2D686172642D636272202D2D69676E6F72656C656E677468202D202564800000000C00000043425220313238206B62707300000000", "Opus 128k", 1)]
    public void The_encoders_blocks_are_read(string hex, string label, int notes)
    {
        var p = FoobarPresets.Parse("x", Ini(hex));
        Assert.Null(p.Problem);
        Assert.Equal(label, p.Settings!.Label);
        Assert.Equal(notes, p.Notes.Count);
    }

    [Theory]
    [InlineData("32B0FE4E73A6E845B5B4D1BE9A638A88F4010000")]            // Musepack
    [InlineData("0136206CD29A574588E35F63BDE6AED7")]                    // a block cut short
    [InlineData("0136206CD29A574588E35F63BDE6AED7FFFFFF7F")]            // a level that does not exist
    [InlineData("0136206CD29A574588E35F63BDE6")]
    [InlineData("00000000000000000000000000000000")]
    [InlineData("8C4992AFCF5E33448AB849885C71D1542000000000000000FFFFFF7F")]
    public void What_is_not_understood_is_refused_never_guessed(string hex)
    {
        var p = FoobarPresets.Parse("x", Ini(hex));
        Assert.Null(p.Settings);
        Assert.NotNull(p.Problem);
    }

    [Fact]
    public void Depth_pictures_dsp_gain_and_the_rest()
    {
        var p = FoobarPresets.Parse("x", Ini("0136206CD29A574588E35F63BDE6AED705000000",
            "bitDepth=int16\r\ndither=lossy\r\ndspChain=AQAAACU6sRGCwvZBsfDOt+y86qgAAAAA\r\nreplayGainProcessing=gain\r\nreplayGainSource=album\r\n").Replace("transferPictures=1", "transferPictures=0"));
        Assert.Equal(new MusicSettings
        {
            FlacLevel = 5, MaxBitDepth = 16, Cover = MusicCover.None, NameTemplate = "{title}", Normalize = MusicNormalize.Album,
            Foobar2000Dsp = "chain:AQAAACU6sRGCwvZBsfDOt+y86qgAAAAA",
        }, p.Settings);
        Assert.Equal(2, p.Notes.Count);

        var image = FoobarPresets.Parse("x", Ini("0136206CD29A574588E35F63BDE6AED705000000", "grouping=all\r\n", pattern: "Image").Replace("{ask}", @"C:\Out"));
        Assert.Contains(image.Notes, n => n.Contains(@"C:\Out"));
        Assert.Equal(2, image.Notes.Count);
        Assert.Equal(MusicFormat.Wav, FoobarPresets.Parse("x", "\uFEFF" + Ini("", id: "1E0FBBB1-A82E-4752-B408-6BCF3F509802")).Settings!.Format);
    }

    [Theory]
    [InlineData("%title%", "{title}")]
    [InlineData("[%tracknumber%. ]%title%", "{track}. {title}")]
    [InlineData(@"%album artist%\[%date% - ]%album%\[%discnumber%-]%tracknumber% - %title%", "{albumartist}/{year} - {album}/{disc}{track} - {title}")]
    [InlineData(@"$year(%date%)\$num(%tracknumber%,2) '%'%title%", "{year}/{track} %{title}")]
    [InlineData("%discnumber%.%tracknumber% %title%", "{disc}{track} {title}")]
    [InlineData("%filename%", null)]
    [InlineData("%codec% %title%", null, "%codec%")]
    [InlineData("$if(%album%,%album%,x)", null, "$if")]
    public void Name_patterns(string pattern, string? template, string? unknown = null) =>
        Assert.Equal((template, unknown), FoobarPresets.Template(pattern));

    [Theory]
    [InlineData("lame.exe", "-S --noreplaygain -V 0 - %d", "MP3 V0")]
    [InlineData(@"C:\enc\lame.exe", "-b 192 - %d", "MP3 192k")]
    [InlineData("lame", "--preset insane - %d", "MP3 320k")]
    [InlineData("qaac64.exe", "--tvbr 109 --quality 2 - -o %d", "AAC 224k")]
    [InlineData("qaac.exe", "-v256 - -o %d", "AAC 256k")]
    [InlineData("fdkaac.exe", "-m 5 -I - -o %d", "AAC 192k")]
    [InlineData("flac.exe", "-s --ignore-chunk-sizes -8 - -o %d", "FLAC 8")]
    [InlineData("oggenc2.exe", "-q 6.5 - -o %d", "Vorbis q6.5")]
    public void Known_command_lines(string program, string arguments, string label) =>
        Assert.Equal(label, FoobarPresets.CommandLine(program, arguments, []).Label);

    [Fact]
    public void An_unknown_command_line_is_refused() =>
        Assert.Throws<NotSupportedException>(() => FoobarPresets.CommandLine("mpcenc.exe", "--standard - %d", []));

    [Fact]
    public void Listed_from_the_profile_and_imported_once()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_dir, "converter presets")).FullName;
        File.WriteAllText(Path.Combine(folder, "[default].ini"), Ini("", id: "1E0FBBB1-A82E-4752-B408-6BCF3F509802"));
        File.WriteAllText(Path.Combine(folder, "Car.ini"), Ini("1652D0D54E605B49B34626553E2D4AF50201"));
        File.WriteAllText(Path.Combine(folder, "Old.ini"), Ini("32B0FE4E73A6E845B5B4D1BE9A638A88F4010000"));
        var fb = new Foobar2000Install(_dir, "", "2.26", "x64", true, _dir, [], [], "settings");
        var found = FoobarPresets.List(fb);
        Assert.Equal(3, found.Count);

        // a preset of KnA's with that name stays as it is
        var (mine, _) = MusicPresets.Save([], "car", new MusicSettings());
        var (list, added) = FoobarPresets.Import(mine, found, ["Car", "Old"]);
        Assert.Equal((1, "Car (2)"), (added, list[^1].Name));
        Assert.Equal(mine[0], list[0]);
        Assert.Equal(0, FoobarPresets.Import(list, found, ["Car"]).Added);
        Assert.Equal(2, FoobarPresets.Import([], found, null).Added);
        Assert.Empty(FoobarPresets.List(null));
    }
}
