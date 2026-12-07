using Lifeweaver.Ocr;

namespace Lifeweaver.Tests;

public class OcrLayoutTests
{
    static (Rectangle, string) W(int x, int y, int w, string text, int h = 20) => (new Rectangle(x, y, w, h), text);

    [Fact]
    public void GroupRows_OverlappingBoxesShareARow_RowsTopDown()
    {
        Rectangle[] boxes =
        [
            new(200, 52, 80, 20), // row 2
            new(10, 10, 60, 20),  // row 1
            new(90, 14, 60, 18),  // row 1, a little lower
            new(10, 50, 70, 22),  // row 2
        ];
        var rows = Layout.GroupRows(boxes, b => b);
        Assert.Equal(2, rows.Count);
        Assert.Equal([boxes[1], boxes[2]], rows[0].OrderBy(b => b.X));
        Assert.Equal([boxes[3], boxes[0]], rows[1].OrderBy(b => b.X));
    }

    [Fact]
    public void GroupRows_LessThanHalfOverlap_SeparateRows()
    {
        Rectangle[] boxes = [new(0, 0, 50, 20), new(60, 12, 50, 20)]; // 8 px of 20 overlap
        Assert.Equal(2, Layout.GroupRows(boxes, b => b).Count);
    }

    [Fact]
    public void BuildLines_ReadingOrder_WordsJoinedBySpace()
    {
        var lines = Layout.BuildLines([W(120, 40, 60, "line"), W(10, 40, 100, "Second"), W(70, 10, 50, "world"), W(10, 10, 50, "Hello")]);
        Assert.Equal(["Hello world", "Second line"], lines);
    }

    [Fact]
    public void BuildLines_SkipsBlankTexts()
    {
        var lines = Layout.BuildLines([W(10, 10, 50, "Hello"), W(70, 10, 50, "  "), W(10, 40, 50, "")]);
        Assert.Equal(["Hello"], lines);
    }

    [Fact]
    public void BuildLines_MenuWithShortcutColumn_StaysOneLinePerRow()
    {
        var lines = Layout.BuildLines(
        [
            W(10, 10, 80, "Відкрити..."), W(300, 10, 50, "Ctrl+O"),
            W(10, 40, 70, "Зберегти"), W(300, 40, 50, "Ctrl+S"),
            W(10, 70, 50, "Вихід"), W(300, 70, 50, "Alt+F4"),
        ]);
        Assert.Equal(["Відкрити... Ctrl+O", "Зберегти Ctrl+S", "Вихід Alt+F4"], lines);
    }

    [Fact]
    public void BuildLines_SidebarNotRowAligned_IsReadAsItsOwnBlock()
    {
        var lines = Layout.BuildLines(
        [
            W(10, 10, 60, "Inbox"), W(10, 60, 60, "Sent"),                         // sidebar, sparse rows
            W(200, 20, 200, "First message"), W(200, 45, 200, "Second message"),   // content, other row grid
            W(200, 70, 200, "Third message"), W(200, 95, 200, "Fourth message"),
        ]);
        Assert.Equal(["Inbox", "Sent", "First message", "Second message", "Third message", "Fourth message"], lines);
    }

    // ---------------------------------------------------------------- script choice per row

    static Func<string, IReadOnlyList<LineResult>?> Results(Dictionary<string, LineResult[]> byModel, List<string>? asked = null) =>
        model =>
        {
            asked?.Add(model);
            return byModel.TryGetValue(model, out var r) ? r : null;
        };

    static readonly Rectangle[] OneBox = [new(0, 0, 400, 20)];

    [Fact]
    public void DecideRow_Cyrillic_StaysEslav_WithoutRunningOtherModels()
    {
        var asked = new List<string>();
        var choice = ScriptPolicy.DecideRow(OneBox, Results(new() { ["eslav"] = [new("Відкрий файл settings.json", 0.97f)] }, asked));
        Assert.Equal(ScriptPolicy.Eslav, choice);
        Assert.Equal(["eslav"], asked);
    }

    [Fact]
    public void DecideRow_ConfidentAsciiEnglish_StaysEslav()
    {
        var asked = new List<string>();
        var choice = ScriptPolicy.DecideRow(OneBox, Results(new() { ["eslav"] = [new("The quick brown fox jumps over", 0.99f)] }, asked));
        Assert.Equal(ScriptPolicy.Eslav, choice);
        Assert.DoesNotContain("latin", asked);
    }

    [Fact]
    public void DecideRow_LatinDiacritics_GoToLatin()
    {
        var choice = ScriptPolicy.DecideRow(OneBox, Results(new()
        {
            ["eslav"] = [new("Grofere Ubungen fur Backer", 0.90f)],
            ["latin"] = [new("Größere Übungen für Bäcker", 0.93f)],
        }));
        Assert.Equal(ScriptPolicy.Latin, choice);
    }

    [Fact]
    public void DecideRow_LatinClearlyLessConfident_StaysEslav()
    {
        var choice = ScriptPolicy.DecideRow(OneBox, Results(new()
        {
            ["eslav"] = [new("Settings saved", 0.94f)],
            ["latin"] = [new("Sett1ngs saveb", 0.70f)],
        }));
        Assert.Equal(ScriptPolicy.Eslav, choice);
    }

    [Fact]
    public void DecideRow_EslavReadsNothing_ChineseWithCjk_GoesToCh()
    {
        var choice = ScriptPolicy.DecideRow(OneBox, Results(new()
        {
            ["eslav"] = [new("", 0f)],
            ["ch"] = [new("今天天气很好", 0.95f)],
        }));
        Assert.Equal(ScriptPolicy.Chinese, choice);
    }
}
