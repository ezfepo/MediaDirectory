namespace MediaDirectory;

/// <summary>
/// Fields of the CSV files (run log, preview list, near-duplicate reports and log, compression log), which use ';'
/// between fields. A free text (a reason, a detail, an error) never carries a ';' of its own: it becomes a ',', so
/// the only ';' in a line are the separators. A field with ',', ';', a quote or a line break is quoted.
/// </summary>
internal static class CsvField
{
    public const char Separator = ';';

    /// <summary>A value as it is (a file name, a path), quoted when it needs it.</summary>
    public static string Of(string value) =>
        value.IndexOfAny([';', ',', '"', '\n', '\r']) >= 0 ? Quoted(value) : value;

    /// <summary>A free text with commas instead of semicolons, quoted when it needs it.</summary>
    public static string Text(string value) => Of(Clean(value));

    /// <summary>The text with commas instead of semicolons.</summary>
    public static string Clean(string value) => value.Replace("; ", ", ").Replace(';', ',');

    /// <summary>The fields of one line: separated by ';', a quoted field may hold ';' and doubled quotes.</summary>
    public static string[] Split(string line)
    {
        List<string> fields = [];
        var field = new System.Text.StringBuilder();
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else if (c == '"')
                {
                    quoted = false;
                }
                else
                {
                    field.Append(c);
                }
            }
            else if (c == '"')
            {
                quoted = true;
            }
            else if (c == Separator)
            {
                fields.Add(field.ToString());
                field.Clear();
            }
            else
            {
                field.Append(c);
            }
        }

        fields.Add(field.ToString());
        return [.. fields];
    }

    /// <summary>Always quoted, quotes inside doubled.</summary>
    public static string Quoted(string value) => $"\"{value.Replace("\"", "\"\"")}\"";
}
