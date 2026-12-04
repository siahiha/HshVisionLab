namespace HshDetectionEngin.Plate;

internal static class PlateTextValidation
{
    public const int MinimumLatinLength = 4;
    public const int MaximumLatinLength = 10;

    public static string? GetTextRejectionReason(string text, int glyphCount, bool usesLatinAlphabet, bool canAcceptText)
    {
        if (canAcceptText && IsValid(text, usesLatinAlphabet)) return null;
        int minimumLength = usesLatinAlphabet ? MinimumLatinLength : 8;
        return !canAcceptText || glyphCount < minimumLength || text.Length < minimumLength
            ? "IncompleteText"
            : "InvalidTextFormat";
    }

    public static bool IsValid(string text, bool usesLatinAlphabet)
    {
        if (!usesLatinAlphabet) return PersianPlate.IsValidIranianPlate(text);

        // This decoder covers multiple countries without a single plate layout.
        return text.Length is >= MinimumLatinLength and <= MaximumLatinLength &&
            text.All(character => char.IsAsciiDigit(character) || char.IsAsciiLetterUpper(character)) &&
            text.Any(char.IsAsciiDigit);
    }
}
