using Lifeweaver.Ocr;

namespace Lifeweaver.Tests;

/// <summary>The model-free parts of the pipeline: CTC decoding, the detector's input sizes and box post-process, image ops.</summary>
public class OcrPipelineTests
{
    // ---------------------------------------------------------------- CTC

    static readonly string[] Table = ["", "a", "b", " "]; // blank, dictionary, space

    /// <summary>One time step per class index, with probability <paramref name="p"/> on it and the rest spread evenly.</summary>
    static float[] Steps(float p, params int[] best)
    {
        var probs = new float[best.Length * Table.Length];
        for (int t = 0; t < best.Length; t++)
            for (int c = 0; c < Table.Length; c++)
                probs[t * Table.Length + c] = c == best[t] ? p : (1 - p) / (Table.Length - 1);
        return probs;
    }

    [Fact]
    public void CtcDecode_CollapsesRepeats_BlankSeparatesDoubles()
    {
        var r = TextRecognizer.CtcDecode(Steps(0.9f, 1, 1, 0, 1, 2, 2, 0), 7, Table.Length, Table);
        Assert.Equal("aab", r.Text);
        Assert.Equal(0.9f, r.Confidence, 4);
    }

    [Fact]
    public void CtcDecode_OnlyBlanks_IsEmptyWithZeroConfidence()
    {
        var r = TextRecognizer.CtcDecode(Steps(0.99f, 0, 0, 0), 3, Table.Length, Table);
        Assert.Equal("", r.Text);
        Assert.Equal(0f, r.Confidence);
    }

    [Fact]
    public void CtcDecode_TrimsSpaces_ConfidenceIsMeanOverEmitted()
    {
        var probs = Steps(0.6f, 3, 1, 0, 3, 2, 3).ToArray();
        // make the 'b' step more confident
        for (int c = 0; c < Table.Length; c++) probs[4 * Table.Length + c] = c == 2 ? 1f : 0f;
        var r = TextRecognizer.CtcDecode(probs, 6, Table.Length, Table);
        Assert.Equal("a b", r.Text);
        Assert.Equal((0.6f * 4 + 1f) / 5, r.Confidence, 4); // five emitted symbols: space, a, space, b, space
    }

    [Theory]
    [InlineData("a\nb\n")]
    [InlineData("a\r\nb\r\n")]
    [InlineData("a\nb")]
    public void Classes_BlankThenDictionaryThenSpace(string dictionary) =>
        Assert.Equal(["", "a", "b", " "], TextRecognizer.Classes(dictionary));

    // ---------------------------------------------------------------- detector sizes

    [Theory]
    [InlineData(600, 200, 1f, 608, 192)]
    [InlineData(600, 200, 2f, 1216, 384)]
    [InlineData(1920, 1080, 1f, 1920, 1088)]
    [InlineData(4000, 1000, 1f, 2048, 512)]   // fitted to MaxSide
    [InlineData(10, 5, 1f, 32, 32)]           // never below 32
    [InlineData(3000, 3000, 2f, 4000, 4000)]  // 2× capped at MaxSideCap
    public void InputSize_FitsAndRoundsTo32(int w, int h, float scale, int ew, int eh) =>
        Assert.Equal(new Size(ew, eh), TextDetector.InputSize(w, h, scale));

    [Fact]
    public void NeedsUpscale_NoBoxesOrSmallText_OnlyWhenTheDoubledInputFits()
    {
        var small = new Size(608, 192);
        Assert.True(TextDetector.NeedsUpscale([], small));
        Assert.True(TextDetector.NeedsUpscale([new(0, 0, 100, 20), new(0, 30, 100, 18), new(0, 60, 100, 40)], small)); // median 20
        Assert.False(TextDetector.NeedsUpscale([new(0, 0, 100, 30), new(0, 40, 100, 28), new(0, 80, 100, 20)], small)); // median 28
        Assert.False(TextDetector.NeedsUpscale([], new Size(1920, 1088))); // 2× would exceed UpscaleMaxSide
        Assert.True(TextDetector.NeedsUpscale([], new Size(1280, 320)));   // exactly UpscaleMaxSide at 2×
    }

    // ---------------------------------------------------------------- detector post-process

    static float[] Map(int w, int h, params (Rectangle R, float P)[] blobs)
    {
        var map = new float[w * h];
        foreach (var (r, p) in blobs)
            for (int y = r.Top; y < r.Bottom; y++)
                for (int x = r.Left; x < r.Right; x++) map[y * w + x] = p;
        return map;
    }

    [Fact]
    public void Boxes_GrowsByUnclipDistance_AndScalesToTheSource()
    {
        // 40 × 10 blob: grow = 40 * 10 * 1.5 / (2 * 50) = 6 px on every side.
        var map = Map(100, 40, (new Rectangle(10, 10, 40, 10), 0.9f));
        Assert.Equal([Rectangle.FromLTRB(4, 4, 56, 26)], TextDetector.Boxes(map, 100, 40, 100, 40));
        Assert.Equal([Rectangle.FromLTRB(8, 8, 112, 52)], TextDetector.Boxes(map, 100, 40, 200, 80));
    }

    [Fact]
    public void Boxes_ClampedToTheSource()
    {
        var map = Map(100, 40, (new Rectangle(0, 0, 40, 10), 0.9f));
        Assert.Equal([Rectangle.FromLTRB(0, 0, 46, 16)], TextDetector.Boxes(map, 100, 40, 100, 40));
    }

    [Fact]
    public void Boxes_DropLowScoreAndThinBlobs_KeepSeparateComponents()
    {
        var map = Map(200, 60,
            (new Rectangle(10, 5, 40, 10), 0.9f),   // kept
            (new Rectangle(100, 5, 40, 10), 0.5f),  // above the pixel threshold, below the box score: dropped
            (new Rectangle(10, 40, 60, 2), 0.95f),  // 2 px thin: dropped
            (new Rectangle(100, 35, 50, 12), 0.8f)); // kept
        var boxes = TextDetector.Boxes(map, 200, 60, 200, 60);
        Assert.Equal(2, boxes.Count);
        Assert.Contains(boxes, b => b.Contains(new Rectangle(10, 5, 40, 10)));
        Assert.Contains(boxes, b => b.Contains(new Rectangle(100, 35, 50, 12)));
    }

    [Fact]
    public void Boxes_DiagonalPixelsAreOneComponent()
    {
        // Two blobs touching only at a corner, on a background just under the pixel threshold (keeps the box score up).
        var map = Map(50, 50, (new Rectangle(0, 0, 50, 50), 0.29f), (new Rectangle(5, 5, 10, 5), 1f), (new Rectangle(15, 10, 10, 5), 1f));
        Assert.Single(TextDetector.Boxes(map, 50, 50, 50, 50));
    }

    // ---------------------------------------------------------------- image ops

    [Fact]
    public void BgrImage_FromBitmap_IsBgrOrderAndCropsTheRegion()
    {
        using var bmp = new Bitmap(4, 3, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        bmp.SetPixel(2, 1, Color.FromArgb(255, 10, 20, 30));
        var img = BgrImage.FromBitmap(bmp, new Rectangle(1, 1, 2, 2));
        Assert.Equal((2, 2), (img.Width, img.Height));
        Assert.Equal(new byte[] { 30, 20, 10 }, img.Data[3..6]); // pixel (1, 0) of the crop = (2, 1) of the bitmap
    }

    [Fact]
    public void BgrImage_ResizeKeepsFlatColour_ShrinkHalvesFirst()
    {
        var img = new BgrImage(64, 16);
        for (int i = 0; i < img.Data.Length; i += 3) (img.Data[i], img.Data[i + 1], img.Data[i + 2]) = (200, 100, 50);
        var big = img.Resize(100, 30);
        var small = img.Shrink(10, 3);
        Assert.Equal((100, 30), (big.Width, big.Height));
        Assert.Equal((10, 3), (small.Width, small.Height));
        Assert.All(new[] { big, small }, i => Assert.Equal(new byte[] { 200, 100, 50 }, i.Data[^3..]));
    }
}
