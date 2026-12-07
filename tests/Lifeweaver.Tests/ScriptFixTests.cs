using Lifeweaver.Ocr;

namespace Lifeweaver.Tests;

public class ScriptFixTests
{
    [Theory]
    [InlineData("Вiдкрий фaйл", "Відкрий файл")]                 // Latin i, a inside Ukrainian words
    [InlineData("GitНиb", "GitHub")]                              // Cyrillic Н, и inside an English word
    [InlineData("Gitнub", "Github")]                              // the model's н-for-h confusion
    [InlineData("Wіnдоws", "Windows")]                            // і, д, о inside an English word
    [InlineData("Завантажено 45 MB", "Завантажено 45 MB")]        // all-caps look-alike words stay Latin
    [InlineData("OK", "OK")]
    [InlineData("з'ї3в", "з'їзв")]                                // 3 inside a Cyrillic word is з
    [InlineData("версія 3", "версія 3")]                          // a standalone number is left alone
    [InlineData("файл y папці", "файл у папці")]                  // a lone Latin y next to Ukrainian words
    [InlineData("The quick brown fox", "The quick brown fox")]
    [InlineData("Співробітник", "Співробітник")]
    public void FixLine(string input, string expected) => Assert.Equal(expected, ScriptFix.FixLine(input));

    [Fact]
    public void FixLine_LookAlikeOnlyWord_FollowsTheLineMajority()
    {
        // "ВОХ" mixes Cyrillic В and Latin O, X: only look-alikes, all caps → Latin.
        Assert.Equal("BOX shipped", ScriptFix.FixLine("ВOX shipped"));
        // Lower-case look-alike mix in a Ukrainian line → Cyrillic.
        Assert.Equal("мій рух", ScriptFix.FixLine("мій pух"));
    }

    [Fact]
    public void FixLine_KeepsSpacingAndPunctuation() =>
        Assert.Equal("Відкрий  файл, будь ласка!", ScriptFix.FixLine("Вiдкрий  фaйл, будь ласка!"));
}
