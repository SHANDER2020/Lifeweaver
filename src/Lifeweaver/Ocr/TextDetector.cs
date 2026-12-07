using Microsoft.ML.OnnxRuntime;

namespace Lifeweaver.Ocr;

/// <summary>
/// PP-OCRv5 DB text detector: finds text lines as axis-aligned boxes (screen text is not rotated), with an
/// OpenCV-free post-process. Small text is detected again at 2× (see <see cref="Detect"/>).
/// </summary>
public sealed class TextDetector : IDisposable
{
    /// <summary>Longer side of the network input at 1×.</summary>
    public const int MaxSide = 2048;
    /// <summary>Absolute cap on the longer input side (time and memory guard).</summary>
    public const int MaxSideCap = 4000;
    /// <summary>Median box height (source px) below which the image is detected again at 2×.</summary>
    public const int SmallTextPx = 26;
    /// <summary>The 2× pass runs only if its input stays within this side (full screenshots stay at 1×).</summary>
    public const int UpscaleMaxSide = 2560;
    public const float Thresh = 0.3f, BoxThresh = 0.6f, UnclipRatio = 1.5f;
    const int MaxCandidates = 1000;

    // ImageNet statistics, applied to the B, G, R planes in that order (as PaddleOCR's det config does).
    static readonly float[] Mean = [0.485f, 0.456f, 0.406f];
    static readonly float[] Std = [0.229f, 0.224f, 0.225f];

    readonly InferenceSession _session;
    readonly string _input, _output;
    // A field, not a temporary: a RunOptions finalized while the native Run still uses it crashes the process.
    readonly RunOptions _runOptions = new();

    public TextDetector(InferenceSession session)
    {
        _session = session;
        _input = session.InputMetadata.Keys.First();
        _output = session.OutputMetadata.Keys.First();
    }

    /// <summary>
    /// Text boxes in <paramref name="image"/> coordinates. Detects at 1× (longer side at most <see cref="MaxSide"/>);
    /// if that finds nothing or mostly small text, detects again at 2× (where DB separates small lines better).
    /// Large text is not upscaled: DB then splits it into word fragments.
    /// </summary>
    public List<Rectangle> Detect(BgrImage image, CancellationToken cancel = default)
    {
        var boxes = DetectAt(image, 1f);
        if (NeedsUpscale(boxes, InputSize(image.Width, image.Height, 1f)))
        {
            cancel.ThrowIfCancellationRequested();
            boxes = DetectAt(image, 2f);
        }
        return boxes;
    }

    /// <summary>Whether to run the 2× pass after the 1× pass found <paramref name="boxes"/> with input size <paramref name="input"/>.</summary>
    public static bool NeedsUpscale(IReadOnlyList<Rectangle> boxes, Size input)
    {
        if (2 * Math.Max(input.Width, input.Height) > UpscaleMaxSide) return false;
        if (boxes.Count == 0) return true;
        var heights = boxes.Select(b => b.Height).Order().ToList();
        return heights[heights.Count / 2] < SmallTextPx;
    }

    /// <summary>Network input size for a <paramref name="w"/> × <paramref name="h"/> image at <paramref name="scale"/>:
    /// fitted to <see cref="MaxSide"/> (never enlarged at 1×), then scaled, capped and rounded to multiples of 32.</summary>
    public static Size InputSize(int w, int h, float scale)
    {
        int longer = Math.Max(w, h);
        float ratio = (longer > MaxSide ? (float)MaxSide / longer : 1f) * scale;
        if (longer * ratio > MaxSideCap) ratio = (float)MaxSideCap / longer;
        return new Size(RoundTo32(w * ratio), RoundTo32(h * ratio));
    }

    static int RoundTo32(float v) => Math.Max(32, (int)Math.Round(v / 32) * 32);

    List<Rectangle> DetectAt(BgrImage image, float scale)
    {
        var size = InputSize(image.Width, image.Height, scale);
        int w = size.Width, h = size.Height, plane = w * h;
        var resized = image.Resize(w, h);
        var input = new float[3 * plane];
        for (int c = 0; c < 3; c++)
        {
            float mul = 1f / (255f * Std[c]), sub = Mean[c] / Std[c];
            byte[] d = resized.Data;
            int offset = c * plane;
            for (int i = 0; i < plane; i++) input[offset + i] = d[i * 3 + c] * mul - sub;
        }

        using var value = OrtValue.CreateTensorValueFromMemory(input, [1, 3, h, w]);
        using var outputs = _session.Run(_runOptions, [_input], [value], [_output]);
        return Boxes(outputs[0].GetTensorDataAsSpan<float>(), w, h, image.Width, image.Height);
    }

    /// <summary>
    /// DB post-process of the <paramref name="w"/> × <paramref name="h"/> probability map: threshold, 8-connected
    /// components, mean-probability box score, then the box grown by area × ratio / perimeter (what pyclipper's unclip
    /// does for a rectangle) and scaled to the <paramref name="sourceW"/> × <paramref name="sourceH"/> image.
    /// </summary>
    public static List<Rectangle> Boxes(ReadOnlySpan<float> prob, int w, int h, int sourceW, int sourceH)
    {
        if (prob.Length < w * h) throw new ArgumentException("The probability map is smaller than its size.", nameof(prob));
        var map = new byte[w * h]; // 0 background, 1 text, 2 visited
        for (int i = 0; i < map.Length; i++) map[i] = prob[i] > Thresh ? (byte)1 : (byte)0;

        var result = new List<Rectangle>();
        var stack = new Stack<int>();
        float sx = (float)sourceW / w, sy = (float)sourceH / h;
        for (int start = 0; start < map.Length && result.Count < MaxCandidates; start++)
        {
            if (map[start] != 1) continue;
            int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
            map[start] = 2;
            stack.Push(start);
            while (stack.Count > 0)
            {
                int p = stack.Pop(), px = p % w, py = p / w;
                minX = Math.Min(minX, px); maxX = Math.Max(maxX, px);
                minY = Math.Min(minY, py); maxY = Math.Max(maxY, py);
                for (int dy = -1; dy <= 1; dy++)
                {
                    int ny = py + dy;
                    if ((uint)ny >= (uint)h) continue;
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int nx = px + dx;
                        if ((uint)nx >= (uint)w) continue;
                        int q = ny * w + nx;
                        if (map[q] == 1) { map[q] = 2; stack.Push(q); }
                    }
                }
            }

            int bw = maxX - minX + 1, bh = maxY - minY + 1;
            if (Math.Min(bw, bh) < 3) continue;
            double sum = 0;
            for (int y = minY; y <= maxY; y++)
                for (int x = minX; x <= maxX; x++) sum += prob[y * w + x];
            if (sum / (bw * bh) < BoxThresh) continue;

            float grow = bw * bh * UnclipRatio / (2f * (bw + bh));
            float x0 = minX - grow, y0 = minY - grow, x1 = maxX + 1 + grow, y1 = maxY + 1 + grow;
            int left = Math.Clamp((int)Math.Floor(x0 * sx), 0, sourceW - 1), top = Math.Clamp((int)Math.Floor(y0 * sy), 0, sourceH - 1);
            int right = Math.Clamp((int)Math.Ceiling(x1 * sx), 1, sourceW), bottom = Math.Clamp((int)Math.Ceiling(y1 * sy), 1, sourceH);
            if (right - left < 3 || bottom - top < 3) continue;
            result.Add(Rectangle.FromLTRB(left, top, right, bottom));
        }
        return result;
    }

    public void Dispose()
    {
        _session.Dispose();
        _runOptions.Dispose();
    }
}
