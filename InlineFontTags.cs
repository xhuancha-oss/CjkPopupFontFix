namespace CjkPopupFontFix;

// Godot 4.5 BBCode: [font=path], [font name=path], [font n=path],
// [dropcap font=path]. No parsing/allocation when no such tags are present.
internal static class InlineFontTags
{
    internal static List<string>? Read(string text)
    {
        int next = NextTag(text, 0);
        if (next < 0)
            return null;
        List<string>? paths = null;
        while (next >= 0 && (paths?.Count ?? 0) < 32)
        {
            int end = text.IndexOf(']', next);
            if (end < 0)
                break;
            if (end - next <= 1024)
            {
                var tag = text.AsSpan(next + 1, end - next - 1);
                string? path = null;
                if (tag.StartsWith("font=", StringComparison.OrdinalIgnoreCase))
                    path = tag[5..].Trim().Trim('"').Trim('\'').ToString();
                else if (tag.StartsWith("font ", StringComparison.OrdinalIgnoreCase))
                    path = Option(tag[5..], "name", "n");
                else if (tag.StartsWith("dropcap ", StringComparison.OrdinalIgnoreCase))
                    path = Option(tag[8..], "font", "font");
                if (path is not null &&
                    (path.StartsWith("res://", StringComparison.Ordinal) ||
                     path.StartsWith("user://", StringComparison.Ordinal) ||
                     path.StartsWith("uid://", StringComparison.Ordinal)))
                {
                    paths ??= [];
                    if (!paths.Contains(path))
                        paths.Add(path);
                }
            }
            next = NextTag(text, end + 1);
        }
        return paths;
    }

    private static int NextTag(string text, int start)
    {
        // Single forward scan. Size tags and repeated references do not
        // consume the 32 distinct-resource budget.
        while ((start = text.IndexOf('[', start)) >= 0)
        {
            var remaining = text.AsSpan(start);
            if (remaining.StartsWith("[font=", StringComparison.OrdinalIgnoreCase) ||
                remaining.StartsWith("[font ", StringComparison.OrdinalIgnoreCase) ||
                remaining.StartsWith("[dropcap ", StringComparison.OrdinalIgnoreCase))
                return start;
            start++;
        }
        return -1;
    }

    private static string? Option(ReadOnlySpan<char> options, string key, string abbreviation)
    {
        // Skip quoted unrelated values (e.g. otv="wght=200,wdth=400").
        int i = 0;
        while (i < options.Length)
        {
            while (i < options.Length && char.IsWhiteSpace(options[i])) i++;
            int start = i;
            while (i < options.Length && options[i] != '=' && !char.IsWhiteSpace(options[i])) i++;
            var name = options[start..i];
            while (i < options.Length && char.IsWhiteSpace(options[i])) i++;
            if (i >= options.Length || options[i] != '=')
                continue;
            i++;
            while (i < options.Length && char.IsWhiteSpace(options[i])) i++;
            char quote = i < options.Length && options[i] is '"' or '\'' ? options[i++] : '\0';
            int valueStart = i;
            while (i < options.Length &&
                   (quote != '\0' ? options[i] != quote : !char.IsWhiteSpace(options[i]))) i++;
            var value = options[valueStart..i];
            if (quote != '\0' && i < options.Length) i++;
            if (name.Equals(key, StringComparison.OrdinalIgnoreCase) ||
                name.Equals(abbreviation, StringComparison.OrdinalIgnoreCase))
                return value.ToString();
        }
        return null;
    }
}
