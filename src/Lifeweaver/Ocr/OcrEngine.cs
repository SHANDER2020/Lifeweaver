using System.Reflection;
using System.Runtime.CompilerServices;
using Lifeweaver.App;
using Microsoft.ML.OnnxRuntime;

namespace Lifeweaver.Ocr;

/// <summary>Turns an image into text. Not thread-safe: <see cref="OcrService"/> serialises the calls.</summary>
public interface IOcrEngine : IDisposable
{
    /// <summary>The words in <paramref name="image"/> with their boxes, in reading order; empty if there are none.</summary>
    OcrResult Recognize(BgrImage image, CancellationToken cancel = default);
}

/// <summary>
/// The PP-OCRv5 pipeline: detect text lines, read each visual row with the eslav recognizer (adding the latin or ch
/// one only for rows that need it, see <see cref="ScriptPolicy"/>), put the lines in reading order (<see cref="Layout"/>)
/// and repair look-alike letters (<see cref="ScriptFix"/>).
/// </summary>
public sealed class OcrEngine : IOcrEngine
{
    /// <summary>The resource-only assembly holding the models and the native library (see its csproj).</summary>
    const string PayloadAssembly = "Lifeweaver.OcrData";
    const int Threads = 4;

    readonly TextDetector _detector;
    readonly Dictionary<string, TextRecognizer> _recognizers;

    OcrEngine(TextDetector detector, IEnumerable<TextRecognizer> recognizers)
    {
        _detector = detector;
        _recognizers = recognizers.ToDictionary(r => r.Name);
    }

    /// <summary>Loads the engine with ONNX Runtime extracted to the folder <see cref="OcrNative.ChooseDirectory"/> picks for this process.</summary>
    public static OcrEngine Load()
    {
        string exeDirectory = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
        string directory = OcrNative.ChooseDirectory(Elevation.IsElevated(), exeDirectory,
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))
            ?? throw new InvalidOperationException($"Elevated, but not running from Program Files ({exeDirectory}): ONNX Runtime is not loaded from a user-writable folder.");
        return Load(directory);
    }

    /// <summary>Loads the engine with ONNX Runtime extracted to <paramref name="nativeDirectory"/>.</summary>
    public static OcrEngine Load(string nativeDirectory)
    {
        OcrNative.EnsureLoaded(nativeDirectory, () => ReadPayload(OcrNative.FileName));
        return CreateSessions();
    }

    // Kept apart from Load so nothing touches ONNX Runtime before the native library is in place.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static OcrEngine CreateSessions()
    {
        using var options = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            IntraOpNumThreads = Threads,
            InterOpNumThreads = 1,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            EnableMemoryPattern = false, // input shapes change every run: patterns are never reused
            EnableCpuMemArena = false,   // the arena would keep the peak allocation; without it memory goes back after each run
        };
        var created = new List<IDisposable>();
        try
        {
            InferenceSession Session(string resource)
            {
                var session = new InferenceSession(ReadPayload(resource), options);
                created.Add(session);
                return session;
            }
            var detector = new TextDetector(Session("det.onnx"));
            created[^1] = detector;
            var recognizers = new List<TextRecognizer>();
            foreach (var name in (string[])[ScriptPolicy.Eslav, ScriptPolicy.Latin, ScriptPolicy.Chinese])
            {
                var recognizer = new TextRecognizer(name, Session($"rec-{name}.onnx"));
                created[^1] = recognizer;
                recognizers.Add(recognizer);
            }
            return new OcrEngine(detector, recognizers);
        }
        catch
        {
            foreach (var d in created) d.Dispose();
            throw;
        }
    }

    static byte[] ReadPayload(string resource)
    {
        var assembly = Assembly.Load(new AssemblyName(PayloadAssembly));
        using var stream = assembly.GetManifestResourceStream(resource)
            ?? throw new FileNotFoundException($"Resource {resource} is missing from {PayloadAssembly}.");
        var bytes = GC.AllocateUninitializedArray<byte>(checked((int)stream.Length));
        stream.ReadExactly(bytes);
        return bytes;
    }

    public OcrResult Recognize(BgrImage image, CancellationToken cancel = default)
    {
        var boxes = _detector.Detect(image, cancel);
        var crops = boxes.Select(image.Crop).ToList();
        // Per model, the result for each box once that model has read it.
        var results = new Dictionary<string, LineResult?[]>();
        var read = new LineResult[boxes.Count];

        foreach (var row in Layout.GroupRows(Enumerable.Range(0, boxes.Count), i => boxes[i]))
        {
            IReadOnlyList<LineResult>? Read(string model)
            {
                if (!_recognizers.TryGetValue(model, out var recognizer)) return null;
                if (!results.TryGetValue(model, out var byBox)) results[model] = byBox = new LineResult?[boxes.Count];
                var todo = row.Where(i => byBox[i] is null).ToList();
                var lines = recognizer.Recognize(todo.Select(i => crops[i]).ToList(), cancel);
                for (int k = 0; k < todo.Count; k++) byBox[todo[k]] = lines[k];
                return row.Select(i => byBox[i]!.Value).ToList();
            }

            string chosen = ScriptPolicy.DecideRow(row.Select(i => boxes[i]).ToList(), Read);
            foreach (int i in row) read[i] = results[chosen][i]!.Value;
        }
        return BuildResult(boxes, read);
    }

    /// <summary>
    /// Words in reading order from the boxes and what was read in them: boxes ordered by <see cref="Layout"/>, split
    /// into words at spaces (<see cref="WordBoxes"/>), words as tall as their line, look-alikes fixed per line.
    /// </summary>
    public static OcrResult BuildResult(IReadOnlyList<Rectangle> boxes, IReadOnlyList<LineResult> read)
    {
        var kept = Enumerable.Range(0, boxes.Count).Where(i => !string.IsNullOrWhiteSpace(read[i].Text)).ToList();
        var lines = Layout.OrderLines(kept.Select(i => boxes[i]).ToList()).Select(l => l.Select(k => kept[k]).ToList()).ToList();
        var spans = SeparateLines(lines.Select(l => Rectangle.FromLTRB(
            l.Min(i => boxes[i].Left), l.Min(i => boxes[i].Top), l.Max(i => boxes[i].Right), l.Max(i => boxes[i].Bottom))).ToList());
        var words = new List<OcrWord>();
        int lineNo = 0;
        for (int n = 0; n < lines.Count; n++)
        {
            var members = lines[n];
            var (top, bottom) = spans[n];
            var split = members.SelectMany(i => WordBoxes.Split(read[i], boxes[i].X, boxes[i].Width)).ToList();
            if (split.Count == 0) continue;
            // ScriptFix maps character for character and keeps the spaces, so the fixed line splits into the same words.
            string[] fixedWords = ScriptFix.FixLine(string.Join(" ", split.Select(w => w.Text))).Split(' ');
            for (int k = 0; k < split.Count; k++)
            {
                string text = fixedWords.Length == split.Count ? fixedWords[k] : split[k].Text;
                words.Add(new OcrWord(text, Rectangle.FromLTRB(split[k].Left, top, split[k].Right, bottom), lineNo));
            }
            lineNo++;
        }
        return new OcrResult(words);
    }

    /// <summary>
    /// The vertical span of every line box, cut back so that lines stacked over each other (overlapping
    /// horizontally) never overlap vertically: where two do, both end at the middle of their overlap.
    /// Lines side by side (columns) keep their spans.
    /// </summary>
    public static List<(int Top, int Bottom)> SeparateLines(IReadOnlyList<Rectangle> lines)
    {
        var spans = lines.Select(l => (Top: l.Top, Bottom: l.Bottom)).ToList();
        for (int a = 0; a < lines.Count; a++)
            for (int b = 0; b < lines.Count; b++)
            {
                Rectangle upper = lines[a], lower = lines[b];
                if (a == b || upper.Left >= lower.Right || lower.Left >= upper.Right) continue; // not stacked
                if (upper.Top + upper.Bottom > lower.Top + lower.Bottom || upper.Top + upper.Bottom == lower.Top + lower.Bottom && a > b) continue;
                if (upper.Bottom <= lower.Top) continue; // already apart
                int middle = (upper.Bottom + lower.Top) / 2;
                spans[a] = (spans[a].Top, Math.Min(spans[a].Bottom, middle));
                spans[b] = (Math.Max(spans[b].Top, middle), spans[b].Bottom);
            }
        // A line squeezed from both sides keeps at least one pixel.
        return spans.Select(s => (s.Top, Math.Max(s.Bottom, s.Top + 1))).ToList();
    }

    public void Dispose()
    {
        _detector.Dispose();
        foreach (var r in _recognizers.Values) r.Dispose();
    }
}
