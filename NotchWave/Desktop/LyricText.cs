using System.Globalization;

namespace NotchWave.Desktop;

internal static class LyricText
{
    public static int[] RevealBoundaries(string text)
    {
        // .NET 8 preserves emoji and combining marks, but separates some Hindi
        // consonant conjuncts at the virama. Keep those syllables together too.
        return StringInfo.ParseCombiningCharacters(text).Where(index =>
        {
            if (index == 0) return true;
            int previous = index - 1;
            while (previous >= 0 && text[previous] == '\u200D') previous--;
            bool consonant = text[index] is >= '\u0915' and <= '\u0939'
                or >= '\u0958' and <= '\u095F';
            return !(consonant && previous >= 0 && text[previous] == '\u094D');
        }).ToArray();
    }
}
