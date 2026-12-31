using KnA.Core.Localization;
using KnA.Core.Tools;

namespace KnA.Core.Encoding;

/// <summary>
/// A job that names a graphics card which does not answer on this machine (a preset made on another computer, a watched
/// folder after a driver update, a card that was taken out) goes on by itself: on another card that makes the same codec
/// at the same bit depth, else on the processor, and says so. Asked by the user (2026-12-28): no job left standing; the
/// price, a processor much slower than a card, is said in the same line. Only when nothing here makes the codec does the
/// job stop with the reason, as before.
/// </summary>
public static class EncoderFallback
{
    /// <summary>The settings the job really runs with, and what to tell (null when the chosen encoder answers).</summary>
    public static (JobSettings Settings, ValidationIssue? Said) Apply(JobSettings s, FfmpegCapabilities? caps)
    {
        var p = s.ProfileDefinition;
        if (caps is not { IsCurrent: true } || !p.EncodesVideo || p.IsRemux || !p.AllowsHardware
            || s.Backend == EncoderBackend.Software || s.BackendUnavailable) return (s, null);
        var codec = s.EffectiveCodec;
        bool ten = s.EffectiveTenBit;
        // Never tested here (an encoder this FFmpeg does not know) is not "does not answer": nothing to conclude.
        if (caps.Resolve(codec, s.Backend, ten) is not null || caps.Find(codec, s.Backend) is not { } failed) return (s, null);
        // FFmpeg refuses the depth, rigaya's encoder of the same card makes it, and it is the one this job uses.
        if (ten && caps.RigayaOnly(codec, s.Backend) is not null && RigayaEncoders.Wanted(s, caps: caps)) return (s, null);
        EncoderBackend? other = VideoEncoders.GpuOrder.Where(b => b != s.Backend && caps.IsUsable(codec, b, ten)).Cast<EncoderBackend?>().FirstOrDefault()
                                ?? (caps.IsUsable(codec, EncoderBackend.Software, ten) ? EncoderBackend.Software : null);
        if (other is not { } backend) return (s, null);

        var kept = Portable(s.Encoder);
        bool dropped = kept != s.Encoder with { Program = EncoderProgram.Auto } || !string.IsNullOrWhiteSpace(s.VideoFilters.Gpu);
        var text = L.T("{0} does not answer on this machine ({1}): the video is encoded with {2} instead, so the job goes on.",
            s.Backend.Display(), failed.Compiled ? failed.Error ?? failed.Error10 ?? "?" : L.T("not in this FFmpeg build"), backend.Display());
        if (backend == EncoderBackend.Software) text += " " + L.T("On the processor it can take much longer.");
        if (dropped) text += " " + L.T("The parameters and GPU filters set by hand for that encoder are left out.");
        return (s with { Backend = backend, Encoder = kept, VideoFilters = s.VideoFilters with { Gpu = null } }, new ValidationIssue(false, text));
    }

    /// <summary>
    /// What of the hand-set parameters means the same for every encoder: a bitrate or a size to keep, the keyframe
    /// distance, the B-frames. A quality number, a speed, a tune, a lookahead and extra options are written in one
    /// encoder's own scale and names (AMD's quality even grows the other way): the quality level takes their place.
    /// </summary>
    private static EncoderOverrides Portable(EncoderOverrides o) => new()
    {
        RateControl = o.RateControl is RateControl.Bitrate or RateControl.TargetSize ? o.RateControl : RateControl.Auto,
        BitrateKbps = o.RateControl == RateControl.Bitrate ? o.BitrateKbps : null,
        MaxBitrateKbps = o.RateControl is RateControl.Bitrate or RateControl.TargetSize ? o.MaxBitrateKbps : null,
        TargetSizeMB = o.RateControl == RateControl.TargetSize ? o.TargetSizeMB : null,
        KeyframeSeconds = o.KeyframeSeconds,
        BFrames = o.BFrames,
    };
}
