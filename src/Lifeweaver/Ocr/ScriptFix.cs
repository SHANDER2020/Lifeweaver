using System.Text;

namespace Lifeweaver.Ocr;

/// <summary>
/// Repairs Cyrillic/Latin look-alike mixing. The eslav model reads both scripts but often emits a look-alike from the
/// wrong script inside a word ("Вiдкрий фaйл", "GitНub"). Per word: decide the script from the letters that exist in
/// only one script, then map the look-alikes to it. Words made only of look-alikes follow the line's majority script,
/// except ALL-CAPS ones, which stay Latin ("MB", "OK").
/// </summary>
public static class ScriptFix
{
    static readonly Dictionary<char, char> LatinToCyrillic = new()
    {
        ['a'] = 'а', ['c'] = 'с', ['e'] = 'е', ['i'] = 'і', ['o'] = 'о', ['p'] = 'р', ['x'] = 'х', ['y'] = 'у',
        ['n'] = 'п', ['u'] = 'и', ['ï'] = 'ї', ['ë'] = 'ё',
        ['A'] = 'А', ['B'] = 'В', ['C'] = 'С', ['E'] = 'Е', ['H'] = 'Н', ['I'] = 'І', ['K'] = 'К', ['M'] = 'М',
        ['O'] = 'О', ['P'] = 'Р', ['T'] = 'Т', ['X'] = 'Х', ['Ï'] = 'Ї',
    };

    static readonly Dictionary<char, char> CyrillicToLatin = new()
    {
        ['а'] = 'a', ['с'] = 'c', ['е'] = 'e', ['і'] = 'i', ['о'] = 'o', ['р'] = 'p', ['х'] = 'x', ['у'] = 'y',
        ['п'] = 'n', ['и'] = 'u', ['ї'] = 'ï', ['ѕ'] = 's', ['ј'] = 'j',
        ['А'] = 'A', ['В'] = 'B', ['С'] = 'C', ['Е'] = 'E', ['Н'] = 'H', ['І'] = 'I', ['К'] = 'K', ['М'] = 'M',
        ['О'] = 'O', ['Р'] = 'P', ['Т'] = 'T', ['Х'] = 'X', ['Ѕ'] = 'S', ['Ј'] = 'J',
    };

    static bool IsCyrillic(char c) => c is >= 'Ѐ' and <= 'ӿ';
    static bool IsLatin(char c) => char.IsLetter(c) && c < 'ɐ';

    /// <summary>Counts of letters that exist only in Cyrillic / only in Latin.</summary>
    static (int Cyrillic, int Latin) Strong(string word)
    {
        int cyrillic = 0, latin = 0;
        foreach (char c in word)
        {
            if (IsCyrillic(c) && !CyrillicToLatin.ContainsKey(c)) cyrillic++;
            else if (IsLatin(c) && !LatinToCyrillic.ContainsKey(c)) latin++;
        }
        return (cyrillic, latin);
    }

    public static string FixLine(string line)
    {
        string[] words = line.Split(' ');
        int lineCyrillic = 0, lineLatin = 0;
        foreach (var w in words)
        {
            var (c, l) = Strong(w);
            lineCyrillic += c;
            lineLatin += l;
        }

        var sb = new StringBuilder(line.Length);
        for (int i = 0; i < words.Length; i++)
        {
            if (i > 0) sb.Append(' ');
            string w = words[i];
            var map = TargetMap(w, words, i, lineCyrillic, lineLatin);
            if (map is null)
            {
                sb.Append(w);
                continue;
            }
            bool toCyrillic = map == LatinToCyrillic;
            foreach (char ch in w)
            {
                char c = ch;
                if (map.TryGetValue(c, out var mapped)) c = mapped;
                // The model's own confusions inside clearly Latin words: "Wіnдоws" → Windows, "GitНub"/"Gitнub" → GitHub.
                else if (!toCyrillic && c == 'д') c = 'd';
                else if (!toCyrillic && c == 'н') c = 'h';
                // '3' inside a Cyrillic word is almost always 'з' (з'їв); standalone numbers are left alone.
                else if (toCyrillic && c == '3') c = 'з';
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    /// <summary>The map to apply to word <paramref name="i"/>, or null to leave it as it is.</summary>
    static Dictionary<char, char>? TargetMap(string w, string[] words, int i, int lineCyrillic, int lineLatin)
    {
        var (cy, la) = Strong(w);
        if (cy > 0 && cy >= 2 * la) return LatinToCyrillic;
        if (la > 0 && la >= 2 * cy) return CyrillicToLatin;
        if (cy != 0 || la != 0) return null; // both scripts clearly present: leave it

        bool anyCyrillic = w.Any(IsCyrillic), anyLatin = w.Any(IsLatin);
        if (anyCyrillic && anyLatin) // only look-alikes, from both scripts
        {
            bool allCaps = w.Count(char.IsLetter) >= 2 && w.Where(char.IsLetter).All(char.IsUpper);
            return allCaps || lineLatin > lineCyrillic ? CyrillicToLatin : LatinToCyrillic;
        }
        // A lone "y"/"i"/"a" next to a Ukrainian word is у/і/а.
        if (anyLatin && !anyCyrillic && w.Count(char.IsLetter) <= 2 && w.Any(char.IsLower) && NextToCyrillicWord(words, i))
            return LatinToCyrillic;
        return null;
    }

    static bool NextToCyrillicWord(string[] words, int i)
    {
        foreach (int j in (ReadOnlySpan<int>)[i - 1, i + 1])
        {
            if (j < 0 || j >= words.Length) continue;
            var (c, l) = Strong(words[j]);
            if (c > 0 && l == 0) return true;
        }
        return false;
    }
}
