namespace DenonRemote.Models;

/// <summary>
/// Turns a row of a HEOS-generation setup document into words: what the setting is
/// called, what it is set to, and what it may be set to.
///
/// The receiver answers in XML tags and numeric codes. Three sources put words on
/// them, best first: the receiver's own list of alternatives where the document
/// carries one; the table in <see cref="AjaxLabels"/>, taken from the receiver's
/// setup UI; and failing both, the tag itself read as the phrase it abbreviates
/// ("HDMIAudioOut" is "HDMI Audio Out"). A code nobody has words for stays a code -
/// guessing that 1 means On is how a remote ends up lying.
/// </summary>
public static class SetupWords
{
    /// <summary>Tags that say nothing by themselves: the group they sit in is the name.</summary>
    private static readonly HashSet<string> GenericLeaves = new(StringComparer.Ordinal)
        { "Value", "Enable", "Source", "Item", "List", "Param" };

    /// <summary>
    /// Values the receiver's UI keeps for its own bookkeeping - how many subwoofers the
    /// model could have, how long a name may be, whether headphones are plugged in.
    /// They are facts about the document rather than settings, and listing them
    /// among the settings was most of what made a screen look raw.
    /// </summary>
    private static readonly HashSet<string> InternalTags = new(StringComparer.Ordinal)
    {
        "CharacterMax", "SupportISFMode", "LipSyncDisplay", "Inserted", "LRBypass", "Setup",
        "MsecMax", "Step", "M2FConvertRatio",
    };

    /// <summary>SubwooferType describes the model; Contents repeats a table's columns.</summary>
    private static readonly HashSet<string> InternalGroups = new(StringComparer.Ordinal) { "SubwooferType", "Contents" };

    public static bool IsInternal(ConfigRow row) =>
        InternalTags.Contains(row.Name)
        || row.Path.Any(InternalGroups.Contains)
        // A List with no rows of its own is the UI's note of which choices to offer.
        || (row.Index is null && row.Path.Contains("List"));

    /// <summary>
    /// The tag the table knows this row by. A switch group's Enable is filed under
    /// the group - Firmware's AllowUpdate, not one of three things called Enable.
    /// </summary>
    private static string Tag(ConfigGroup group, ConfigRow row)
    {
        if (!GenericLeaves.Contains(row.Name) || row.Path.Count == 0) return row.Name;

        // The group first: Graphic EQ has an Enable of its own and another under
        // Headphone, and the one under Headphone is the headphone's.
        return AjaxLabels.For(group.Section, group.Type, row.Path[^1]) is not null ? row.Path[^1] : row.Name;
    }

    /// <summary>
    /// What a screen has to show. The receiver answers for screens it does not have
    /// too - HDMI Scaler comes back as a lone "1" on a unit with no scaler - so a
    /// single bare code nobody has words for is taken as nothing there, the way an
    /// empty document always was.
    /// </summary>
    public static IReadOnlyList<ConfigRow> Meaningful(ConfigGroup group, IReadOnlyList<ConfigRow> rows, string? root)
    {
        if (rows.Count != 1 || rows[0].Name != root || rows[0].Path.Count > 0) return rows;
        return Display(group, rows[0]) != rows[0].Value ? rows : [];
    }

    /// <summary>True when the table has a name for this row, rather than the tag read aloud.</summary>
    public static bool IsNamed(ConfigGroup group, ConfigRow row) =>
        AjaxLabels.For(group.Section, group.Type, Tag(group, row), row.Index) is not null;

    public static string Label(ConfigGroup group, ConfigRow row) =>
        AjaxLabels.Label(group.Section, group.Type, Tag(group, row), row.Index, Readable(row.Label, group.Label));

    /// <summary>
    /// A document path as a phrase: "PassThroughSource · Source" is "Pass Through
    /// Source", "Audio · SoundMode" is "Audio · Sound Mode", and a bare "Value" is
    /// whatever the screen is called.
    /// </summary>
    public static string Readable(string path, string screen)
    {
        var parts = path.Split(" · ", StringSplitOptions.RemoveEmptyEntries).ToList();

        // The leaf may carry the row's own index ("Speaker 2"): the number stays with it.
        while (parts.Count > 1 && GenericLeaves.Contains(parts[^1].Split(' ')[0]))
        {
            var number = parts[^1].Contains(' ') ? parts[^1][parts[^1].IndexOf(' ')..] : "";
            parts.RemoveAt(parts.Count - 1);
            parts[^1] += number;
        }

        if (parts.Count == 1 && GenericLeaves.Contains(parts[0].Split(' ')[0]))
            return screen + (parts[0].Contains(' ') ? parts[0][parts[0].IndexOf(' ')..] : "");

        return string.Join(" · ", parts.Select(Spaced));
    }

    /// <summary>"HDMIAudioOut" as "HDMI Audio Out", "Eq63Hz" as "Eq 63 Hz".</summary>
    public static string Spaced(string tag)
    {
        var text = new System.Text.StringBuilder(tag.Length + 4);
        for (var i = 0; i < tag.Length; i++)
        {
            var c = tag[i];
            if (i > 0 && tag[i - 1] != ' ' && c != ' ')
            {
                var before = tag[i - 1];
                var startsWord =
                    (char.IsUpper(c) && (char.IsLower(before) || char.IsDigit(before)))
                    || (char.IsUpper(c) && char.IsUpper(before) && i + 1 < tag.Length && char.IsLower(tag[i + 1]))
                    || (char.IsDigit(c) && char.IsLetter(before));
                if (startsWord) text.Append(' ');
            }
            text.Append(c == '_' ? ' ' : c);
        }
        return text.ToString();
    }

    /// <summary>What the row is set to, in words where there are words.</summary>
    public static string Display(ConfigGroup group, ConfigRow row)
    {
        if (row.Value.Length == 0) return "—";
        // The table before the document's own list: where both know the code, the
        // table has the word and the document often only repeats the code.
        var known = AjaxLabels.Value(group.Section, group.Type, Tag(group, row), row.Value, row.Index);
        return known != row.Value ? known
            : row.Options.FirstOrDefault(o => o.Code == row.Value)?.Text ?? row.Value;
    }

    /// <summary>
    /// What this row may be set to. The receiver's own list of codes wins; the table
    /// supplies the words for them, per row where rows differ. And a dropdown must be
    /// able to show where the receiver actually is: some rows sit on a code the
    /// receiver leaves off its own list - TV Audio's HDMI input is one - and a select
    /// whose value matches no option renders blank, which reads as broken.
    /// </summary>
    public static IReadOnlyList<ConfigChoice> Choices(ConfigGroup group, ConfigRow row)
    {
        var choices = Offered(group, row);
        if (choices.Count == 0 || row.Value.Length == 0) return choices;
        if (choices.Any(c => c.Code == row.Value)) return choices;

        var word = AjaxLabels.Value(group.Section, group.Type, Tag(group, row), row.Value, row.Index);
        return choices.Prepend(new ConfigChoice(row.Value, word)).ToList();
    }

    private static IReadOnlyList<ConfigChoice> Offered(ConfigGroup group, ConfigRow row)
    {
        var known = AjaxLabels.Choices(group.Section, group.Type, Tag(group, row), row.Index);
        if (row.Options.Count == 0) return known.Select(c => new ConfigChoice(c.Key, c.Value)).ToList();
        if (known.Count == 0) return row.Options;

        // Codes from the document, words from the table.
        var words = known.ToDictionary(k => k.Key, k => k.Value);
        return row.Options
            .Select(o => new ConfigChoice(o.Code, words.TryGetValue(o.Code, out var text) ? text : o.Text))
            .ToList();
    }
}
