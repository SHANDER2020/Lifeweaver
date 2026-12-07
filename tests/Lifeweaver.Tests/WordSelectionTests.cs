using Lifeweaver.Ocr;

namespace Lifeweaver.Tests;

public class WordSelectionTests
{
    // "one two three" / "four five"
    static WordSelection New() => new(new OcrResult(
    [
        new("one", new Rectangle(0, 0, 40, 20), 0),
        new("two", new Rectangle(50, 0, 40, 20), 0),
        new("three", new Rectangle(100, 0, 40, 20), 0),
        new("four", new Rectangle(0, 30, 40, 20), 1),
        new("five", new Rectangle(50, 30, 40, 20), 1),
    ]));

    [Fact]
    public void Initially_Empty_CopiesAllText()
    {
        var s = New();
        Assert.True(s.IsEmpty);
        Assert.Equal(-1, s.First);
        Assert.False(s.Contains(0));
        Assert.Null(s.SelectedText);
        Assert.Equal("one two three\r\nfour five", s.CopyText);
    }

    [Fact]
    public void Click_SelectsOneWord()
    {
        var s = New();
        s.Click(1);
        Assert.Equal("two", s.SelectedText);
        Assert.Equal("two", s.CopyText);
        Assert.True(s.Contains(1));
        Assert.False(s.Contains(0));
    }

    [Fact]
    public void Extend_ForwardAndBackward_FromTheAnchor()
    {
        var s = New();
        s.Click(1);
        s.ExtendTo(3);
        Assert.Equal("two three\r\nfour", s.SelectedText);
        s.ExtendTo(0); // dragging back past the anchor
        Assert.Equal((0, 1), (s.First, s.Last));
        Assert.Equal("one two", s.SelectedText);
        Assert.Equal(1, s.Anchor);
    }

    [Fact]
    public void Extend_WithNothingSelected_StartsAtThatWord()
    {
        var s = New();
        s.ExtendTo(4);
        Assert.Equal("five", s.SelectedText);
    }

    [Fact]
    public void SelectLine_SelectsTheWholeLine_AndAnchorsAtItsStart()
    {
        var s = New();
        s.SelectLine(4);
        Assert.Equal("four five", s.SelectedText);
        s.SelectLine(1);
        Assert.Equal("one two three", s.SelectedText);
        s.ExtendTo(3); // shift+click after a double-click extends from the line start
        Assert.Equal("one two three\r\nfour", s.SelectedText);
    }

    [Fact]
    public void SelectAll_And_Clear()
    {
        var s = New();
        s.SelectAll();
        Assert.Equal("one two three\r\nfour five", s.SelectedText);
        s.Clear();
        Assert.True(s.IsEmpty);
    }

    [Fact]
    public void EmptyResult_SelectAllDoesNothing_BadIndexThrows()
    {
        var s = new WordSelection(OcrResult.Empty);
        s.SelectAll();
        Assert.True(s.IsEmpty);
        Assert.Equal("", s.CopyText);
        Assert.Throws<ArgumentOutOfRangeException>(() => s.Click(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => New().ExtendTo(5));
    }
}
