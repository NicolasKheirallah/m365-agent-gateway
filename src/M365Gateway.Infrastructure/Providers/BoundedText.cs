namespace M365Gateway.Infrastructure.Providers;

/// <summary>Cuts tool output text at a character cap without splitting a UTF-16 surrogate pair.</summary>
internal static class BoundedText
{
    /// <summary>Returns the text unchanged when it fits the cap; otherwise its prefix of at most that many characters, marked truncated.</summary>
    public static (string Text, bool Truncated) CutAtCharacters(string text, int maxCharacters)
    {
        if (text.Length <= maxCharacters)
        {
            return (text, false);
        }
        var cut = maxCharacters;
        if (char.IsHighSurrogate(text[cut - 1])) cut--;
        return (text[..cut], true);
    }
}
