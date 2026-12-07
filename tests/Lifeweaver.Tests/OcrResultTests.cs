using Lifeweaver.Ocr;

namespace Lifeweaver.Tests;

public class OcrResultTests
{
    /// <summary>Two lines: "one two three" at y 0–20 and "four five" at y 30–50, words 40 px wide with 10 px gaps.</summary>
    static OcrResult Sample() => new(
    [
        new("one", new Rectangle(0, 0, 40, 20), 0),
        new("two", new Rectangle(50, 0, 40, 20), 0),
        new("three", new Rectangle(100, 0, 40, 20), 0),
        new("four", new Rectangle(0, 30, 40, 20), 1),
        new("five", new Rectangle(50, 30, 40, 20), 1),
    ]);

    // ---------------------------------------------------------------- OcrResult

    [Fact]
    public void Text_SpacesWithinLines_CrlfBetweenLines()
    {
        var r = Sample();
        Assert.Equal("one two three\r\nfour five", r.Text);
        Assert.Equal("three\r\nfour", r.TextOf(2, 3));
        Assert.Equal("two", r.TextOf(1, 1));
        Assert.Equal("", OcrResult.Empty.Text);
        Assert.True(OcrResult.Empty.IsEmpty);
    }

    [Fact]
    public void TextOf_BadRange_Throws()
    {
        var r = Sample();
        Assert.Throws<ArgumentOutOfRangeException>(() => r.TextOf(3, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => r.TextOf(0, 5));
    }

    [Fact]
    public void Constructor_RejectsWordsOutOfReadingOrder() =>
        Assert.Throws<ArgumentException>(() => new OcrResult(
        [
            new("b", new Rectangle(0, 30, 10, 10), 1),
            new("a", new Rectangle(0, 0, 10, 10), 0),
        ]));

    [Theory]
    [InlineData(10, 10, 0)]
    [InlineData(55, 5, 1)]
    [InlineData(139, 19, 2)]
    [InlineData(45, 10, -1)]  // the gap between words
    [InlineData(10, 25, -1)]  // between the lines
    public void WordAt(int x, int y, int expected) => Assert.Equal(expected, Sample().WordAt(new Point(x, y)));

    [Theory]
    [InlineData(44, 10, 0)]    // gap on line 0, closer to "one"
    [InlineData(48, 10, 1)]    // gap, closer to "two"
    [InlineData(500, 10, 2)]   // right of the first line → its last word
    [InlineData(500, 40, 4)]   // right of the second line → its last word
    [InlineData(-30, 45, 3)]   // left of the second line
    [InlineData(70, 23, 1)]    // just under line 0 (3 px) beats line 1 (7 px)
    [InlineData(70, 28, 4)]    // just above line 1
    [InlineData(10, -100, 0)]  // above everything
    [InlineData(10, 500, 3)]   // below everything
    public void NearestWord(int x, int y, int expected) => Assert.Equal(expected, Sample().NearestWord(new Point(x, y)));

    [Fact]
    public void NearestWord_NoWords_IsMinusOne() => Assert.Equal(-1, OcrResult.Empty.NearestWord(Point.Empty));

    [Fact]
    public void LineRange_And_Lines()
    {
        var r = Sample();
        Assert.Equal((0, 2), r.LineRange(1));
        Assert.Equal((3, 4), r.LineRange(3));
        Assert.Equal([(0, 2), (3, 4)], r.Lines().ToList());
        Assert.Equal(new Rectangle(0, 0, 140, 50), r.Bounds(0, 4));
    }

    [Fact]
    public void Offset_MovesEveryBox_KeepsTextAndLines()
    {
        var moved = Sample().Offset(100, 200);
        Assert.Equal(new Rectangle(150, 200, 40, 20), moved.Words[1].Bounds);
        Assert.Equal(Sample().Text, moved.Text);
        Assert.Equal(1, moved.Words[4].Line);
    }

    // ---------------------------------------------------------------- WordBoxes

    [Fact]
    public void Split_FromTimeSteps_WithMarginsAndMidpoints()
    {
        // "ab cd" over 20 steps of a 200 px crop (10 px per step): a b at steps 2–3 and 4, c d at 10 and 12–13.
        var line = new LineResult("ab cd", 1f, [(2, 3), (4, 4), (7, 7), (10, 10), (12, 13)], 20);
        var words = WordBoxes.Split(line, 1000, 200);
        Assert.Equal(2, words.Count);
        Assert.Equal(("ab", 1000 + 5, 1000 + 65), words[0]);   // 20 − 15 … 50 + 15
        Assert.Equal(("cd", 1000 + 85, 1000 + 155), words[1]); // 100 − 15 … 140 + 15
    }

    [Fact]
    public void Split_CloseWords_MeetInTheMiddle_AndStayInsideTheCrop()
    {
        // "a b": a at step 0, b at step 2 of 3 steps over 30 px: the margins overlap and run past both edges.
        var line = new LineResult("a b", 1f, [(0, 0), (1, 1), (2, 2)], 3);
        var words = WordBoxes.Split(line, 0, 30);
        Assert.Equal(0, words[0].Left);
        Assert.Equal(30, words[1].Right);
        Assert.Equal(words[0].Right, words[1].Left); // (25 + 5) / 2 = 15 for both
        Assert.Equal(15, words[0].Right);
    }

    [Fact]
    public void Split_WithoutSteps_SharesTheWidthByCharacters()
    {
        var words = WordBoxes.Split(new LineResult("ab cde", 1f), 10, 60);
        Assert.Equal([("ab", 10, 30), ("cde", 40, 70)], words);
    }

    [Fact]
    public void Split_BlankText_NoWords() => Assert.Empty(WordBoxes.Split(new LineResult("", 0f), 0, 50));

    [Fact]
    public void CtcDecode_KeepsTheStepsOfEveryCharacter()
    {
        string[] table = ["", "a", "b", " "];
        // steps: space, a, a, blank, space, b, space
        int[] best = [3, 1, 1, 0, 3, 2, 3];
        var probs = new float[best.Length * table.Length];
        for (int t = 0; t < best.Length; t++) probs[t * table.Length + best[t]] = 1f;

        var r = TextRecognizer.CtcDecode(probs, best.Length, table.Length, table);
        Assert.Equal("a b", r.Text);
        Assert.Equal(7, r.StepCount);
        Assert.Equal([(1, 2), (4, 4), (5, 5)], r.Spans!);
    }

    // ---------------------------------------------------------------- engine result

    [Fact]
    public void BuildResult_ReadingOrder_LineBoxHeight_ScriptFixPerWord()
    {
        // Two boxes on one row (given right first) and one below; a blank box is dropped.
        Rectangle[] boxes =
        [
            new(200, 2, 100, 20),  // "Gitнub repo" (taller row neighbour: line spans 0–22)
            new(0, 0, 100, 20),    // "Відкрий файл"
            new(0, 40, 100, 20),   // "кінець"
            new(0, 80, 50, 20),    // blank
        ];
        LineResult[] read =
        [
            new("Gitнub repo", 1f),
            new("Відкрий файл", 1f),
            new("кінець", 1f),
            new(" ", 0f),
        ];

        var r = OcrEngine.BuildResult(boxes, read);
        Assert.Equal(["Відкрий", "файл", "Github", "repo", "кінець"], r.Words.Select(w => w.Text));
        Assert.Equal([0, 0, 0, 0, 1], r.Words.Select(w => w.Line));
        Assert.All(r.Words.Take(4), w => Assert.Equal((0, 22), (w.Bounds.Top, w.Bounds.Bottom)));
        Assert.Equal(new Rectangle(0, 40, 100, 20), r.Words[4].Bounds);
        Assert.Equal("Відкрий файл Github repo\r\nкінець", r.Text);
        Assert.True(r.Words[1].Bounds.Right <= r.Words[2].Bounds.Left);
    }

    [Fact]
    public void BuildResult_Nothing_IsEmpty() =>
        Assert.True(OcrEngine.BuildResult([new Rectangle(0, 0, 9, 9)], [new LineResult("", 0f)]).IsEmpty);

    [Fact]
    public void OrderLines_RowsTopToBottom_LeftToRight()
    {
        Rectangle[] boxes = [new(100, 0, 50, 20), new(0, 40, 50, 20), new(0, 2, 50, 20)];
        Assert.Equal([[2, 0], [1]], Layout.OrderLines(boxes));
    }

    [Fact]
    public void SeparateLines_StackedOverlappingLines_MeetInTheMiddle_ColumnsUntouched()
    {
        Rectangle[] lines =
        [
            new(0, 0, 100, 24),    // overlaps the next line by 6 px
            new(10, 18, 80, 24),
            new(200, 10, 80, 24),  // a column beside them: no horizontal overlap
            new(0, 60, 100, 20),   // apart from the rest
        ];
        Assert.Equal([(0, 21), (21, 42), (10, 34), (60, 80)], OcrEngine.SeparateLines(lines));
    }

    [Fact]
    public void BuildResult_AdjacentLines_NeverOverlap()
    {
        Rectangle[] boxes = [new(0, 0, 100, 24), new(0, 18, 100, 24)];
        var r = OcrEngine.BuildResult(boxes, [new LineResult("upper", 1f), new LineResult("lower", 1f)]);
        Assert.Equal(r.Words[0].Bounds.Bottom, r.Words[1].Bounds.Top);
        Assert.Equal(1, r.WordAt(new Point(50, 22)));
        Assert.Equal(0, r.WordAt(new Point(50, 20)));
    }
}
