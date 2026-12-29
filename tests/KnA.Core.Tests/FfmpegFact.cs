using System.Runtime.CompilerServices;
using KnA.Core.Tools;

namespace KnA.Core.Tests;

/// <summary>A test that needs the machine's FFmpeg: without it the run says "skipped", never "passed".</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class FfmpegFactAttribute : FactAttribute
{
    private static readonly bool Found = FfmpegLocator.Locate(null, Path.GetTempPath()) is not null;

    public FfmpegFactAttribute([CallerFilePath] string? file = null, [CallerLineNumber] int line = -1) : base(file, line)
    {
        if (!Found) Skip = "FFmpeg is not installed here.";
    }
}
