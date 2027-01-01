using System.Diagnostics;
using System.Globalization;
using KnA.Core.Processing;

namespace KnA.Core.Queue;

/// <summary>
/// The pictures the encoders are compared on: three scenes drawn here, the same on every computer, with what makes a film hard
/// to encode and a test card does not have: grain that changes at every frame, dark gradients, natural texture (as much
/// of every size, as in photographs), outlines that cover and uncover what is behind them, movements of less than a pixel.
/// Drawn and not filmed: nothing to download, nobody's rights, but a real film can behave differently, and KnA says so.
/// </summary>
public sealed class QualityClip
{
    /// <summary>To be raised when the pictures change: what was measured on others cannot be compared.</summary>
    public const int Version = 1;
    public const int Scenes = 3, SceneFrames = 32, Frames = Scenes * SceneFrames, Rate = 24;

    private const int Size = 1024, Mask = Size - 1;
    private readonly int _width, _height;
    private readonly float[] _texture, _soft, _grain;

    public QualityClip(int width = 1920, int height = 1080)
    {
        (_width, _height) = (width, height);
        _texture = Octaves(1, 4, 9);
        _soft = Octaves(2, 2, 4);
        _grain = Grain(3);
    }

    /// <summary>Smooth noise of every size added up, each half as strong as the one twice as large; it repeats at its edges. About -1…1.</summary>
    private static float[] Octaves(int seed, int first, int last)
    {
        var random = new Random(seed);
        var sum = new float[Size * Size];
        float weight = 1;
        for (int o = first; o <= last; o++, weight *= 0.62f)
        {
            int cells = 1 << o, step = Size / cells;
            var grid = new float[cells * cells];
            for (int i = 0; i < grid.Length; i++) grid[i] = (float)(random.NextDouble() * 2 - 1);
            float w = weight;
            Parallel.For(0, Size, y =>
            {
                int gy = y / step, gy1 = (gy + 1) % cells;
                float fy = Smooth((y % step + 0.5f) / step);
                for (int x = 0; x < Size; x++)
                {
                    int gx = x / step, gx1 = (gx + 1) % cells;
                    float fx = Smooth((x % step + 0.5f) / step);
                    float top = grid[gy * cells + gx] * (1 - fx) + grid[gy * cells + gx1] * fx, bottom = grid[gy1 * cells + gx] * (1 - fx) + grid[gy1 * cells + gx1] * fx;
                    sum[y * Size + x] += w * (top * (1 - fy) + bottom * fy);
                }
            });
        }
        return sum;
    }

    private static float Smooth(float t) => t * t * (3 - 2 * t);

    /// <summary>Film grain is not one pixel wide: random values, each mixed with its neighbours. Strength 1.</summary>
    private static float[] Grain(int seed)
    {
        var random = new Random(seed);
        var white = new float[Size * Size];
        for (int i = 0; i < white.Length; i++) white[i] = (float)(random.NextDouble() + random.NextDouble() + random.NextDouble() + random.NextDouble() - 2) * 1.73f;
        var soft = new float[white.Length];
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
                soft[y * Size + x] = 0.8f * white[y * Size + x] + 0.3f * (white[y * Size + ((x + 1) & Mask)] + white[y * Size + ((x - 1) & Mask)]
                    + white[((y + 1) & Mask) * Size + x] + white[((y - 1) & Mask) * Size + x]);
        return soft;
    }

    /// <summary>The value between four points, so that a picture moves by fractions of a pixel.</summary>
    private static float At(float[] map, float x, float y)
    {
        int ix = (int)MathF.Floor(x), iy = (int)MathF.Floor(y);
        float fx = x - ix, fy = y - iy;
        int x0 = ix & Mask, x1 = (ix + 1) & Mask, y0 = (iy & Mask) * Size, y1 = ((iy + 1) & Mask) * Size;
        return (map[y0 + x0] * (1 - fx) + map[y0 + x1] * fx) * (1 - fy) + (map[y1 + x0] * (1 - fx) + map[y1 + x1] * fx) * fy;
    }

    /// <summary>0…1 across an outline about two pixels wide.</summary>
    private static float Edge(float value, float sharpness) => Math.Clamp(value * sharpness + 0.5f, 0, 1);

    /// <summary>One picture as planar YUV 4:2:0, 8 bit, limited range.</summary>
    public void Draw(int frame, byte[] yuv)
    {
        int scene = frame / SceneFrames, t = frame % SceneFrames;
        var random = new Random(1000 + frame);
        int gx = random.Next(Size), gy = random.Next(Size);
        // Sizes are those of a 1080p picture, whatever the one that is drawn.
        float scale = 1080f / _height;
        Parallel.For(0, _height, y =>
        {
            for (int x = 0; x < _width; x++)
            {
                float luma = Luma(scene, t, x * scale, y * scale, out float grain);
                yuv[y * _width + x] = (byte)Math.Clamp(luma + grain * _grain[((y + gy) & Mask) * Size + ((x + gx) & Mask)] + 0.5f, 16, 235);
            }
        });
        int cw = _width / 2, ch = _height / 2, u = _width * _height, v = u + cw * ch;
        Parallel.For(0, ch, y =>
        {
            for (int x = 0; x < cw; x++)
            {
                var (cu, cv) = Chroma(scene, t, x * 2 * scale, y * 2 * scale);
                yuv[u + y * cw + x] = (byte)Math.Clamp(cu + 0.5f, 16, 240);
                yuv[v + y * cw + x] = (byte)Math.Clamp(cv + 0.5f, 16, 240);
            }
        });
    }

    private float Luma(int scene, int t, float x, float y, out float grain)
    {
        switch (scene)
        {
            case 0:
            {
                // Night: a faint light that moves over a wall, dark shapes in front of it, grain.
                grain = 1.1f;
                float dx = (x - 700 - 6 * t) / 900, dy = (y - 420) / 700;
                float wall = 20 + 48 / (1 + 2.5f * (dx * dx + dy * dy)) + 11 * At(_texture, x * 0.5f + 0.35f * t, y * 0.5f);
                float shape = Edge(At(_soft, x * 0.45f - 0.8f * t, y * 0.45f + 300) - 0.35f, 45);
                return wall * (1 - shape) + (20 + 4 * At(_texture, x - 1.6f * t, y)) * shape;
            }
            case 1:
            {
                // Daylight, the camera follows something: a detailed background, shapes nearer to it that move faster.
                grain = 1.1f;
                float back = 124 + 42 * At(_texture, x * 0.8f + 4.3f * t, y * 0.8f + 0.6f * t);
                float shape = Edge(At(_soft, x * 0.6f + 9.7f * t + 200, y * 0.6f) - 0.3f, 40);
                float near = 98 + 46 * At(_texture, y * 0.9f + 77, x * 0.9f + 14.5f * t);
                return back * (1 - shape) + near * shape;
            }
            default:
            {
                // A face close to the camera: soft shading, fine lines, the picture slowly grows and turns.
                grain = 0.9f;
                float zoom = 1 - 0.0022f * t, turn = 0.0011f * t, cx = (x - 960) * zoom, cy = (y - 540) * zoom;
                float rx = cx - turn * cy, ry = cy + turn * cx;
                float skin = 150 + 42 * At(_soft, rx * 0.3f + 100, ry * 0.3f + 500) + 9 * At(_texture, rx * 1.1f + 40, ry * 1.1f);
                float lines = At(_texture, rx * 1.9f + 30 * At(_soft, rx * 0.2f, ry * 0.2f), ry * 0.12f);
                float hair = Edge(At(_soft, rx * 0.35f + 400, ry * 0.35f + 120) - 0.25f, 30);
                return skin * (1 - hair) + (62 + 52 * lines) * hair;
            }
        }
    }

    private (float U, float V) Chroma(int scene, int t, float x, float y) => scene switch
    {
        0 => (134 + 5 * At(_soft, x * 0.3f + 0.3f * t, y * 0.3f), 124 + 5 * At(_soft, y * 0.3f, x * 0.3f)),
        1 => (122 + 10 * At(_texture, x * 0.8f + 4.3f * t + 300, y * 0.8f + 0.6f * t), 130 + 9 * At(_soft, x * 0.6f + 9.7f * t + 200, y * 0.6f)),
        _ => (114 + 8 * At(_soft, x * 0.3f, y * 0.3f), 146 + 8 * At(_soft, x * 0.3f + 100, y * 0.3f + 500)),
    };

    /// <summary>
    /// Writes the clip as H.264 of very high quality, which every card's decoder reads. What is lost here does not matter: the
    /// encodes are compared with this file, not with the drawing.
    /// </summary>
    public async Task WriteAsync(string ffmpeg, string path, CancellationToken ct)
    {
        string size = string.Create(CultureInfo.InvariantCulture, $"{_width}x{_height}");
        var psi = ProcessRunner.CreateStartInfo(ffmpeg, ["-hide_banner", "-v", "error", "-y", "-f", "rawvideo", "-pix_fmt", "yuv420p", "-video_size", size,
            "-framerate", Rate.ToString(CultureInfo.InvariantCulture), "-i", "pipe:0", "-c:v", "libx264", "-preset", "veryfast", "-crf", "10",
            "-color_primaries", "bt709", "-color_trc", "bt709", "-colorspace", "bt709", "-color_range", "tv", path]);
        psi.RedirectStandardInput = true;
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("FFmpeg");
        using var kill = ct.Register(() => ProcessControl.KillTree(p));
        var errors = p.StandardError.ReadToEndAsync(CancellationToken.None);
        var output = p.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var picture = new byte[_width * _height * 3 / 2];
        try
        {
            for (int i = 0; i < Frames; i++)
            {
                Draw(i, picture);
                await p.StandardInput.BaseStream.WriteAsync(picture, ct);
            }
            p.StandardInput.Close();
        }
        // FFmpeg gave up: its own message says why.
        catch (IOException) when (!ct.IsCancellationRequested) { }
        await p.WaitForExitAsync(ct);
        await output;
        if (p.ExitCode != 0) throw new InvalidOperationException((await errors).Trim() is { Length: > 0 } why ? why : $"FFmpeg exit {p.ExitCode}");
    }
}
