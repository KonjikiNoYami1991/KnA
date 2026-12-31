// Makes src/KnA.Core/Queue/Check/check.wmv, the VC-1 clip of the hardware check: FFmpeg reads VC-1 but has no encoder for it, Windows has one.
// Windows only; a console project with TargetFramework net10.0-windows10.0.19041.0 and ImplicitUsings. The source:
//   ffmpeg -f lavfi -i testsrc2=size=640x360:rate=24:duration=2 -c:v libx264 -crf 10 -pix_fmt yuv420p in.mp4
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;
var src = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(args[0]));
var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(Path.GetFullPath(args[0]))!);
var dst = await folder.CreateFileAsync("vc1.wmv", CreationCollisionOption.ReplaceExisting);
var p = MediaEncodingProfile.CreateWmv(VideoEncodingQuality.Vga);
Console.WriteLine($"default subtype {p.Video.Subtype}");
p.Video.Subtype = "WVC1"; p.Video.Width = 640; p.Video.Height = 360; p.Video.Bitrate = 500000;
p.Video.FrameRate.Numerator = 24; p.Video.FrameRate.Denominator = 1;
p.Audio = null;
var t = new MediaTranscoder { HardwareAccelerationEnabled = false };
var r = await t.PrepareFileTranscodeAsync(src, dst, p);
Console.WriteLine($"can {r.CanTranscode} {r.FailureReason}");
if (!r.CanTranscode) return 1;
await r.TranscodeAsync();
return 0;
