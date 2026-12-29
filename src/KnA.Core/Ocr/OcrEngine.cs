using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using KnA.Core.Localization;
using KnA.Core.Processing;
using KnA.Core.Tools;

namespace KnA.Core.Ocr;

/// <summary>How the subtitle pictures are read.</summary>
public sealed record OcrOptions
{
    /// <summary>"tesseract" or "paddleocr".</summary>
    public string Engine { get; init; } = "tesseract";
    /// <summary>Engine language code; null = from the track language.</summary>
    public string? Language { get; init; }
    /// <summary>Find italic lines from the slant of the letters (Tesseract 4/5 no longer reports font styles).</summary>
    public bool DetectItalic { get; init; } = true;
    /// <summary>Apply the usual OCR fixes (| → I, spaces before punctuation, dialogue dashes…).</summary>
    public bool FixCommonErrors { get; init; } = true;
}

/// <summary>One subtitle of an OCR session: its picture, the text read and what the user changed.</summary>
public sealed class OcrLine(int index, SubtitleImage image)
{
    public int Index { get; } = index;
    public SubtitleImage Image { get; } = image;
    public TimeSpan Start { get; set; } = image.Start;
    public TimeSpan End { get; set; } = image.End;
    public string Text { get; set; } = "";
    /// <summary>0–100 (mean of the words), -1 = not read yet.</summary>
    public double Confidence { get; set; } = -1;
    public bool Italic { get; set; }
    public bool Forced => Image.Forced;
    /// <summary>Changed by hand: a new OCR pass leaves it alone.</summary>
    public bool Edited { get; set; }
}

/// <summary>
/// Reads subtitle pictures with Tesseract 5 (LSTM models, confidence per word from its TSV output) or PaddleOCR
/// (PP-OCRv5, the standalone build Subtitle Edit uses), several pictures per process and several processes at once.
/// </summary>
public sealed partial class OcrEngine(string dataDirectory, string? tesseract)
{
    public string DisplayName(OcrOptions o) => o.Engine == "paddleocr" ? "PaddleOCR" : "Tesseract";

    public string LanguageFor(OcrOptions o, string? trackLanguage) =>
        o.Language ?? (o.Engine == "paddleocr" ? PaddleOcr.Language(trackLanguage) : SubtitleOcr.TesseractLanguage(trackLanguage));

    /// <summary>Reads every line not edited by hand; <paramref name="progress"/> counts finished lines.</summary>
    public async Task RecognizeAsync(IReadOnlyList<OcrLine> lines, OcrOptions o, string workDir, IProgress<int>? progress, Action<string>? log, CancellationToken ct)
    {
        var todo = lines.Where(l => !l.Edited).ToList();
        if (todo.Count == 0) return;
        Directory.CreateDirectory(workDir);
        try
        {
            if (o.Engine == "paddleocr") await PaddleOcr.RecognizeAsync(dataDirectory, todo, o.Language ?? "en", workDir, progress, ct);
            else await TesseractAsync(todo, o, workDir, progress, log, ct);
            foreach (var l in todo)
            {
                if (o.FixCommonErrors) l.Text = SubtitleOcr.Clean(l.Text);
                if (o.DetectItalic && l.Text.Length > 0) l.Italic = Italic.IsItalic(l.Image);
            }
        }
        finally
        {
            try { Directory.Delete(workDir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private async Task TesseractAsync(List<OcrLine> todo, OcrOptions o, string dir, IProgress<int>? progress, Action<string>? log, CancellationToken ct)
    {
        var exe = tesseract is { Length: > 0 } ? tesseract : throw new InvalidOperationException(L.T("OCR needs Tesseract: install it in Settings → Components (Linux: apt install tesseract-ocr; macOS: brew install tesseract)."));
        var lang = o.Language ?? "eng";
        // "ita+eng": every model of the combination must be there
        string? models = null;
        foreach (var part in lang.Split('+'))
        {
            var found = SubtitleOcr.FindModel(dataDirectory, exe, part);
            if (found is null)
            {
                log?.Invoke(L.T("OCR: downloading the {0} language model…", part));
                found = await SubtitleOcr.DownloadModelAsync(dataDirectory, part, best: true, null, ct);
            }
            models ??= found;
            if (!File.Exists(Path.Combine(models, part + ".traineddata")))
                File.Copy(Path.Combine(found, part + ".traineddata"), Path.Combine(SubtitleOcr.ModelFolder(dataDirectory), part + ".traineddata"), true);
        }
        var files = new string[todo.Count];
        Parallel.For(0, todo.Count, new ParallelOptions { CancellationToken = ct }, i =>
        {
            files[i] = Path.Combine(dir, $"{i:D5}.png");
            var (w, h, gray) = SubtitleOcr.Prepare(todo[i].Image);
            PngWriter.WriteGray(files[i], w, h, gray);
        });
        int workers = Math.Clamp(Environment.ProcessorCount / 2, 1, 8);
        int per = Math.Max(1, Math.Min(200, (todo.Count + workers - 1) / workers));
        int done = 0;
        var chunks = Enumerable.Range(0, (todo.Count + per - 1) / per).Select(c => (Start: c * per, Count: Math.Min(per, todo.Count - c * per)));
        await Parallel.ForEachAsync(chunks, new ParallelOptions { MaxDegreeOfParallelism = workers, CancellationToken = ct }, async (chunk, token) =>
        {
            var list = Path.Combine(dir, $"list-{chunk.Start}.txt");
            await File.WriteAllLinesAsync(list, files.Skip(chunk.Start).Take(chunk.Count), token);
            // --psm 6: one block of text (a subtitle); --oem 1: LSTM; TSV: words with their confidence, page = picture. Asked
            // with its variable: the usual "tsv" is a file of tessdata/configs, which KnA's packages and downloaded models do
            // not have, and without it Tesseract writes plain text and no error.
            var r = await ProcessRunner.RunAsync(exe, [list, "stdout", "-l", lang, "--psm", "6", "--oem", "1", "--tessdata-dir", models!, "-c", "tessedit_create_tsv=1"],
                timeout: TimeSpan.FromHours(2), ct: token);
            if (r.ExitCode != 0 && string.IsNullOrWhiteSpace(r.StdOut))
                throw new InvalidOperationException("Tesseract: " + (r.StdErr.Trim() is { Length: > 0 } e ? e : $"exit {r.ExitCode}"));
            foreach (var (page, text, conf) in ParseTsv(r.StdOut))
                if (page >= 1 && page <= chunk.Count)
                {
                    var line = todo[chunk.Start + page - 1];
                    line.Text = text;
                    line.Confidence = conf;
                }
            progress?.Report(Interlocked.Add(ref done, chunk.Count));
        });
    }

    /// <summary>Tesseract TSV → (page, text with line breaks, mean word confidence) per page.</summary>
    public static IEnumerable<(int Page, string Text, double Confidence)> ParseTsv(string tsv)
    {
        var pages = new SortedDictionary<int, List<(int Block, int Par, int Line, string Word, double Conf)>>();
        foreach (var raw in tsv.Split('\n'))
        {
            var c = raw.TrimEnd('\r').Split('\t');
            if (c.Length < 12 || c[0] != "5") continue;   // level 5 = word
            if (!int.TryParse(c[1], out var page)) continue;
            double.TryParse(c[10], NumberStyles.Float, CultureInfo.InvariantCulture, out var conf);
            var word = c[11];
            if (word.Trim().Length == 0) continue;
            if (!pages.TryGetValue(page, out var words)) pages[page] = words = [];
            words.Add((int.Parse(c[2], CultureInfo.InvariantCulture), int.Parse(c[3], CultureInfo.InvariantCulture), int.Parse(c[4], CultureInfo.InvariantCulture), word, conf));
        }
        foreach (var (page, words) in pages)
        {
            var text = string.Join('\n', words.GroupBy(w => (w.Block, w.Par, w.Line)).Select(g => string.Join(' ', g.Select(w => w.Word))));
            yield return (page, text, words.Count > 0 ? words.Average(w => Math.Max(0, w.Conf)) : 0);
        }
    }
}

/// <summary>
/// Italics from the picture: the letters are sheared back by a range of slopes and the slope that makes the
/// vertical strokes sharpest (highest column-projection energy) is the slant of the text. Upright text peaks
/// at 0, italic type at 0.15–0.35 (9–19°). Tesseract 4/5 dropped font-style detection; this does not need it.
/// </summary>
public static class Italic
{
    public static double Slant(SubtitleImage img)
    {
        int w = img.Width, h = img.Height;
        if (w < 8 || h < 8) return 0;
        // text fill: bright and opaque (the outline is dark, the background transparent)
        var ink = new List<(int X, int Y)>();
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int s = (y * w + x) * 4;
                double luma = (0.2126 * img.Rgba[s] + 0.7152 * img.Rgba[s + 1] + 0.0722 * img.Rgba[s + 2]) / 255.0;
                if (luma * img.Rgba[s + 3] / 255.0 > 0.5) ink.Add((x, y));
            }
        if (ink.Count < 40) return 0;
        int pad = h;   // shear shifts by at most ~0.5 h
        double best = 0, bestScore = double.MinValue, upright = 0;
        var cols = new int[w + 2 * pad];
        for (double t = -0.15; t <= 0.45001; t += 0.025)
        {
            Array.Clear(cols);
            foreach (var (x, y) in ink)
            {
                int nx = x + pad + (int)Math.Round(t * (y - h / 2.0));   // straighten a right-leaning slant
                if (nx >= 0 && nx < cols.Length) cols[nx]++;
            }
            double score = 0;
            foreach (var c in cols) score += (double)c * c;
            if (Math.Abs(t) < 0.001) upright = score;
            if (score > bestScore) { bestScore = score; best = t; }
        }
        return bestScore > upright * 1.04 ? best : 0;
    }

    public static bool IsItalic(SubtitleImage img) => Slant(img) >= 0.12;
}

/// <summary>
/// PaddleOCR 3.7 (PP-OCRv6; PP-OCRv5 for the scripts v6 does not read) through the standalone build Subtitle Edit uses
/// (timminator/PaddleOCR-Standalone, whose version now follows PaddleOCR's): the pictures are written to a folder and
/// read in one run, which leaves a "&lt;picture&gt;_res.json" with the text boxes and their scores (--save_path).
/// The console output is not read: the engine writes it in the system's code page and drops what does not fit in it.
/// </summary>
public static class PaddleOcr
{
    public const string Version = "v3.7.0";
    private const string Base = "https://github.com/timminator/PaddleOCR-Standalone/releases/download/" + Version + "/";
    public static readonly string[] WindowsCpu = [Base + "PaddleOCR-CPU-" + Version + ".7z"];
    public static readonly string[] WindowsGpu = [Base + "PaddleOCR-GPU-" + Version + "-CUDA-12.9.7z"];
    public static readonly string[] LinuxCpu = [Base + "PaddleOCR-CPU-" + Version + "-Linux.7z"];
    public static readonly string[] LinuxGpu = [Base + "PaddleOCR-GPU-" + Version + "-CUDA-12.9-Linux.7z.001", Base + "PaddleOCR-GPU-" + Version + "-CUDA-12.9-Linux.7z.002"];
    public static readonly string[] Models = [Base + "PaddleOCR.PP-OCRv6.support.files.VideOCR.7z"];
    private const string V6Det = "PP-OCRv6_medium_det", V6Rec = "PP-OCRv6_medium_rec";

    public static string Folder(string dataDirectory) => Path.Combine(Settings.AppPaths.Tools(dataDirectory), "paddleocr");
    public static string ModelFolder(string dataDirectory) => Path.Combine(Folder(dataDirectory), "models");

    public static string? Locate(string dataDirectory)
    {
        var dir = Folder(dataDirectory);
        if (!Directory.Exists(dir)) return null;
        return Directory.EnumerateFiles(dir, OperatingSystem.IsWindows() ? "paddleocr.exe" : "paddleocr.bin", SearchOption.AllDirectories)
            .FirstOrDefault(f => !f.Contains(Path.DirectorySeparatorChar + "models" + Path.DirectorySeparatorChar, StringComparison.Ordinal));
    }

    /// <summary>The models of this version (those of PP-OCRv5 alone, from KnA before 3.3, are downloaded again).</summary>
    public static bool ModelsInstalled(string dataDirectory) =>
        Directory.Exists(Path.Combine(ModelFolder(dataDirectory), "det", V6Det)) && Directory.Exists(Path.Combine(ModelFolder(dataDirectory), "rec", V6Rec));

    // The script groups of PaddleOCR 3.7 (paddleocr/_utils/langs.py).
    private static readonly string[] Latin = ["af", "az", "bs", "ca", "cs", "cy", "da", "de", "es", "et", "eu", "fi", "fr", "ga", "gl", "hr", "hu", "id",
        "is", "it", "ku", "la", "lb", "lt", "lv", "mi", "ms", "mt", "nl", "no", "oc", "pl", "pt", "qu", "rm", "ro", "rs_latin", "sk", "sl", "sq", "sv", "sw",
        "tl", "tr", "uz", "vi", "french", "german"];
    private static readonly string[] Arabic = ["ar", "bal", "fa", "ps", "sd", "ug", "ur"];
    private static readonly string[] Eslav = ["ru", "be", "uk"];
    private static readonly string[] Cyrillic = ["rs_cyrillic", "bg", "mn", "ba", "cv", "kk", "ky", "mk", "mo", "tg", "tt", "udm"];
    private static readonly string[] Devanagari = ["hi", "mr", "ne", "bh", "mai", "bho", "sa"];
    private static readonly string[] OwnModel = ["el", "ta", "te", "th"];

    /// <summary>Detection and recognition model of a language: one PP-OCRv6 pair for Chinese, Japanese, English and the Latin
    /// alphabet, a PP-OCRv5 model per script for the others (v6 has none), PP-OCRv3 for Georgian.</summary>
    public static (string Det, string Rec) ModelsFor(string lang)
    {
        if (lang is "ch" or "chinese_cht" or "en" or "japan" || Latin.Contains(lang)) return (V6Det, V6Rec);
        if (lang == "ka") return ("PP-OCRv3_mobile_det", "ka_PP-OCRv3_mobile_rec");
        var script = Arabic.Contains(lang) ? "arabic" : Eslav.Contains(lang) ? "eslav" : Cyrillic.Contains(lang) ? "cyrillic"
            : Devanagari.Contains(lang) ? "devanagari" : lang == "korean" || OwnModel.Contains(lang) ? lang : null;
        return script is null ? (V6Det, V6Rec) : ("PP-OCRv5_server_det", script + "_PP-OCRv5_mobile_rec");
    }

    /// <summary>Track language → PaddleOCR language code.</summary>
    public static string Language(string? language) => SubtitleOcr.TesseractLanguage(language) switch
    {
        "eng" => "en", "ita" => "it", "fra" => "french", "deu" => "german", "spa" => "es", "por" => "pt", "nld" => "nl", "pol" => "pl",
        "ces" => "cs", "slk" => "sk", "hun" => "hu", "ron" => "ro", "tur" => "tr", "swe" => "sv", "dan" => "da", "nor" => "no", "fin" => "fi",
        "rus" => "ru", "ukr" => "uk", "jpn" => "japan", "chi_sim" => "ch", "kor" => "korean", "ara" => "ar", "fas" => "fa", "hrv" => "hr",
        "slv" => "sl", "vie" => "vi", "ind" => "id", "est" => "et", "lav" => "lv", "lit" => "lt",
        "ell" => "el", "tha" => "th", "bul" => "bg", "srp" => "rs_cyrillic", "hin" => "hi", "cat" => "ca", "msa" => "ms", "isl" => "is", "gle" => "ga",
        _ => "en",
    };

    public static async Task RecognizeAsync(string dataDirectory, List<OcrLine> todo, string lang, string dir, IProgress<int>? progress, CancellationToken ct)
    {
        var exe = Locate(dataDirectory) ?? throw new InvalidOperationException(L.T("PaddleOCR is not installed: Settings → Components → PaddleOCR."));
        if (!ModelsInstalled(dataDirectory)) throw new InvalidOperationException(L.T("The PaddleOCR models are not installed: Settings → Components → PaddleOCR models."));
        var models = ModelFolder(dataDirectory);
        var (det, rec) = ModelsFor(lang);
        var input = Path.Combine(dir, "paddle");
        var output = Path.Combine(dir, "paddle-out");
        foreach (var d in new[] { input, output })
        {
            if (Directory.Exists(d)) Directory.Delete(d, true);   // nothing of an earlier reading
            Directory.CreateDirectory(d);
        }
        for (int i = 0; i < todo.Count; i++)
        {
            var file = Path.Combine(input, $"{i:D5}.png");
            var (w, h, gray) = Prepare(todo[i].Image);
            PngWriter.WriteGray(file, w, h, gray);
        }
        // Subtitles are never upside down: the text line orientation model stays off (it turned right lines over: Korean read as noise).
        var psi = ProcessRunner.CreateStartInfo(exe, ["ocr", "-i", input, "--use_textline_orientation", "false", "--use_doc_orientation_classify", "false",
            "--use_doc_unwarping", "false", "--lang", lang,
            "--text_detection_model_dir", Path.Combine(models, "det", det), "--text_detection_model_name", det,
            "--text_recognition_model_dir", Path.Combine(models, "rec", rec), "--text_recognition_model_name", rec,
            "--save_path", output], dir);
        psi.Environment["PADDLE_PDX_DISABLE_MODEL_SOURCE_CHECK"] = "True";   // the models are here: no look at the network
        // the annotated picture --save_path also writes needs a font, downloaded unless one is given (paddlex/utils/fonts.py)
        if (AnyFont(exe) is { } font) psi.Environment["PADDLE_PDX_LOCAL_FONT_FILE_PATH"] = font;
        using var p = new System.Diagnostics.Process { StartInfo = psi };
        var err = new System.Text.StringBuilder();
        p.OutputDataReceived += (_, _) => { };
        p.ErrorDataReceived += (_, e) => { if (e.Data is { Length: > 0 } d) { if (err.Length > 8000) err.Remove(0, 4000); err.AppendLine(d); } };
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        using (ct.Register(() => ProcessControl.KillTree(p)))
        {
            var exited = p.WaitForExitAsync(CancellationToken.None);
            while (await Task.WhenAny(exited, Task.Delay(500, CancellationToken.None)) != exited)
                progress?.Report(Directory.EnumerateFiles(output, "*_res.json").Count());
            await exited;
        }
        ct.ThrowIfCancellationRequested();
        string LastError() => err.ToString().Trim().Split('\n').LastOrDefault()?.Trim() is { Length: > 0 } l ? l : "exit " + p.ExitCode;
        if (p.ExitCode != 0) throw new InvalidOperationException("PaddleOCR: " + LastError());
        for (int i = 0; i < todo.Count; i++)
        {
            var file = Path.Combine(output, $"{i:D5}_res.json");
            // a picture without text has its file too: a missing one was not read, and a silent empty line would hide it
            if (!File.Exists(file)) throw new InvalidOperationException("PaddleOCR: " + L.T("{0} of {1} pictures were read.", i, todo.Count) + " " + LastError());
            (todo[i].Text, todo[i].Confidence) = Layout(ParseResult(await File.ReadAllTextAsync(file, ct)), rightToLeft: Arabic.Contains(lang));
        }
        progress?.Report(todo.Count);
    }

    /// <summary>PaddleOCR likes light text on dark: the letters keep their brightness, everything else is black.</summary>
    private static (int, int, byte[]) Prepare(SubtitleImage img)
    {
        const int margin = 20;
        int w = img.Width + 2 * margin, h = img.Height + 2 * margin;
        var gray = new byte[w * h];
        for (int y = 0; y < img.Height; y++)
            for (int x = 0; x < img.Width; x++)
            {
                int s = (y * img.Width + x) * 4;
                double luma = 0.2126 * img.Rgba[s] + 0.7152 * img.Rgba[s + 1] + 0.0722 * img.Rgba[s + 2];
                gray[(y + margin) * w + x + margin] = (byte)Math.Clamp((int)(luma * img.Rgba[s + 3] / 255.0), 0, 255);
            }
        return (w, h, gray);
    }

    /// <summary>A font for the engine's annotated picture (thrown away): one of its own, else one of the system.</summary>
    private static string? AnyFont(string exe)
    {
        try
        {
            var own = Path.Combine(Path.GetDirectoryName(exe)!, "cv2", "qt", "fonts", "DejaVuSans.ttf");
            if (File.Exists(own)) return own;
            var arial = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "arial.ttf");
            if (File.Exists(arial)) return arial;
            return Directory.EnumerateFiles(Path.GetDirectoryName(exe)!, "*.ttf", SearchOption.AllDirectories).FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public readonly record struct Box(double X, double Y, double Height, string Text, double Score);

    /// <summary>The text boxes of a "_res.json" (rec_texts, rec_scores, rec_polys: four corners from the top left).</summary>
    public static List<Box> ParseResult(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var boxes = new List<Box>();
        if (!doc.RootElement.TryGetProperty("rec_texts", out var texts)) return boxes;
        var scores = doc.RootElement.GetProperty("rec_scores");
        var polys = doc.RootElement.GetProperty("rec_polys");
        for (int i = 0; i < texts.GetArrayLength(); i++)
        {
            var text = texts[i].GetString()?.Trim();
            if (string.IsNullOrEmpty(text)) continue;
            var ys = polys[i].EnumerateArray().Select(c => c[1].GetDouble()).ToList();
            boxes.Add(new Box(polys[i].EnumerateArray().Min(c => c[0].GetDouble()), (ys.Min() + ys.Max()) / 2, ys.Max() - ys.Min(), text, scores[i].GetDouble()));
        }
        return boxes;
    }

    /// <summary>Boxes → lines (by vertical position), words in reading order (from the right in Arabic script).</summary>
    public static (string Text, double Confidence) Layout(IReadOnlyCollection<Box> boxes, bool rightToLeft)
    {
        if (boxes.Count == 0) return ("", 0);
        double height = boxes.Average(b => b.Height);
        var lines = new List<List<Box>>();
        foreach (var b in boxes.OrderBy(b => b.Y))
            if (lines.Count > 0 && Math.Abs(lines[^1][0].Y - b.Y) < height * 0.6) lines[^1].Add(b); else lines.Add([b]);
        return (string.Join('\n', lines.Select(l => string.Join(' ', (rightToLeft ? l.OrderByDescending(b => b.X) : l.OrderBy(b => b.X)).Select(b => b.Text)))),
            boxes.Average(b => b.Score) * 100);
    }
}
