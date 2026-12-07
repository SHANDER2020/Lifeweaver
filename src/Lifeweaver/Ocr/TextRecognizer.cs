using System.Text;
using Microsoft.ML.OnnxRuntime;

namespace Lifeweaver.Ocr;

/// <summary>
/// One recognized line crop: the text and the mean probability of its emitted characters. <paramref name="Spans"/>
/// holds, per character of <paramref name="Text"/>, the first and last CTC time step of its run, out of
/// <paramref name="StepCount"/> steps across the crop's width (null when unknown); word boxes come from them.
/// </summary>
public readonly record struct LineResult(string Text, float Confidence, IReadOnlyList<(int Start, int End)>? Spans = null, int StepCount = 0);

/// <summary>
/// PP-OCRv5 CTC line recognizer for one script family. Input [1, 3, 48, W]: the crop scaled to height 48 (aspect
/// kept), BGR, x / 127.5 − 1; output [1, T, C] probabilities. Class 0 is the CTC blank, 1…N the dictionary
/// (stored in the model's metadata as <c>character</c>), N + 1 a space.
/// Crops run one at a time and unpadded: batching gives nothing on the CPU (cost is linear in total width) and
/// padding only adds work.
/// </summary>
public sealed class TextRecognizer : IDisposable
{
    public const int InputHeight = 48;

    readonly InferenceSession _session;
    readonly string _input, _output;
    readonly string[] _classes;
    // A field, not a temporary: a RunOptions finalized while the native Run still uses it crashes the process.
    readonly RunOptions _runOptions = new();

    public string Name { get; }

    public TextRecognizer(string name, InferenceSession session)
    {
        Name = name;
        _session = session;
        _input = session.InputMetadata.Keys.First();
        _output = session.OutputMetadata.Keys.First();
        if (!session.ModelMetadata.CustomMetadataMap.TryGetValue("character", out var dictionary))
            throw new InvalidOperationException($"Model {name} has no character dictionary.");
        _classes = Classes(dictionary);
        int count = session.OutputMetadata[_output].Dimensions[^1];
        if (count != _classes.Length)
            throw new InvalidOperationException($"Model {name}: {_classes.Length} dictionary classes, {count} outputs.");
    }

    /// <summary>Class table from the '\n'-separated dictionary: blank, the entries, space.</summary>
    public static string[] Classes(string dictionary)
    {
        var entries = dictionary.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        if (entries.Count > 0 && entries[^1].Length == 0) entries.RemoveAt(entries.Count - 1); // trailing newline
        return ["", .. entries, " "];
    }

    public LineResult[] Recognize(IReadOnlyList<BgrImage> crops, CancellationToken cancel = default)
    {
        var results = new LineResult[crops.Count];
        for (int i = 0; i < crops.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            results[i] = Recognize(crops[i]);
        }
        return results;
    }

    LineResult Recognize(BgrImage crop)
    {
        const int h = InputHeight;
        int w = Math.Max(1, (int)Math.Ceiling(h * (float)crop.Width / crop.Height));
        var resized = crop.Shrink(w, h);
        var input = new float[3 * h * w];
        byte[] d = resized.Data;
        for (int c = 0; c < 3; c++)
            for (int i = 0, plane = c * h * w; i < h * w; i++)
                input[plane + i] = d[i * 3 + c] / 127.5f - 1f;

        using var value = OrtValue.CreateTensorValueFromMemory(input, [1, 3, h, w]);
        using var outputs = _session.Run(_runOptions, [_input], [value], [_output]);
        var shape = outputs[0].GetTensorTypeAndShape().Shape; // [1, T, C]
        return CtcDecode(outputs[0].GetTensorDataAsSpan<float>(), (int)shape[1], (int)shape[2], _classes);
    }

    /// <summary>
    /// Greedy CTC: the best class per time step; repeats collapse and blanks (class 0) separate them. Confidence is
    /// the mean best probability over the emitted characters (0 when nothing was emitted). The text is trimmed; each
    /// remaining character keeps the time steps its run covered.
    /// </summary>
    public static LineResult CtcDecode(ReadOnlySpan<float> probs, int steps, int classes, IReadOnlyList<string> table)
    {
        var symbols = new List<(string Symbol, int Start, int End)>();
        int previous = -1;
        double sum = 0;
        for (int t = 0; t < steps; t++)
        {
            var row = probs.Slice(t * classes, classes);
            int best = 0;
            for (int c = 1; c < classes; c++)
                if (row[c] > row[best]) best = c;
            if (best != 0 && best != previous)
            {
                symbols.Add((table[best], t, t));
                sum += row[best];
            }
            else if (best != 0) symbols[^1] = symbols[^1] with { End = t }; // the run goes on
            previous = best;
        }
        float confidence = symbols.Count > 0 ? (float)(sum / symbols.Count) : 0f;

        int first = 0, last = symbols.Count;
        while (first < last && string.IsNullOrWhiteSpace(symbols[first].Symbol)) first++;
        while (last > first && string.IsNullOrWhiteSpace(symbols[last - 1].Symbol)) last--;
        var text = new StringBuilder();
        var spans = new List<(int, int)>();
        for (int i = first; i < last; i++)
        {
            text.Append(symbols[i].Symbol);
            foreach (char _ in symbols[i].Symbol) spans.Add((symbols[i].Start, symbols[i].End));
        }
        return new LineResult(text.ToString(), confidence, spans, steps);
    }

    public void Dispose()
    {
        _session.Dispose();
        _runOptions.Dispose();
    }
}
