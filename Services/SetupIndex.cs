using System.Collections.Concurrent;

namespace DenonRemote.Services;

/// <summary>One screen of a receiver's setup menu. The key is whatever the browser
/// opens it with (a ConfigGroup or an AspGroup - both records, so equal by value).</summary>
public sealed record SetupItem(object Key, string Section, string Label);

/// <summary>A setting as words: what it is called and what it is set to.</summary>
public sealed record SetupFact(string Label, string Value);

/// <summary>A screen that answers a search: by its own name, or through these settings.</summary>
public sealed record SetupMatch(SetupItem Item, IReadOnlyList<SetupFact> Facts);

/// <summary>
/// What the setup screens of one receiver contain, as far as they have been read.
/// The setup tab needs two things no single screen can tell it: which screens this
/// unit does not have (the menu the receiver publishes describes its whole model
/// family), and where a setting lives when all you know is its name. Both come from
/// reading every screen once, in the background, and remembering the answers.
/// </summary>
public sealed class SetupIndex
{
    private readonly Dictionary<object, IReadOnlyList<SetupFact>> _facts = [];
    private readonly SemaphoreSlim _filling = new(1, 1);

    public event Action? Changed;

    /// <summary>True while the background read is going, so the page can say so.</summary>
    public bool Filling { get; private set; }

    public int Known
    {
        get { lock (_facts) return _facts.Count; }
    }

    /// <summary>Records what a screen holds. An empty list is a screen this unit lacks.</summary>
    public void Set(object key, IReadOnlyList<SetupFact> facts)
    {
        lock (_facts) _facts[key] = facts;
        Changed?.Invoke();
    }

    public bool IsKnown(object key)
    {
        lock (_facts) return _facts.ContainsKey(key);
    }

    /// <summary>Read, and nothing there. A screen not read yet is not absent.</summary>
    public bool IsAbsent(object key)
    {
        lock (_facts) return _facts.TryGetValue(key, out var facts) && facts.Count == 0;
    }

    /// <summary>
    /// Screens matching every word of the query, in menu order. A screen whose own
    /// name matches comes back whole (no facts listed); otherwise with the settings
    /// that matched. Screens the unit lacks are left out unless asked for.
    /// </summary>
    public IReadOnlyList<SetupMatch> Search(IReadOnlyList<SetupItem> items, string query, bool includeAbsent = false)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0) return [];

        var matches = new List<SetupMatch>();
        foreach (var item in items)
        {
            IReadOnlyList<SetupFact>? facts;
            lock (_facts) _facts.TryGetValue(item.Key, out facts);

            if (facts is { Count: 0 } && !includeAbsent) continue;

            var name = item.Section + " " + item.Label;
            if (Has(name, words))
            {
                matches.Add(new SetupMatch(item, []));
                continue;
            }

            var found = facts?.Where(f => Has($"{name} {f.Label} {f.Value}", words)).ToList();
            if (found is { Count: > 0 }) matches.Add(new SetupMatch(item, found));
        }

        return matches;

        static bool Has(string text, string[] words) =>
            words.All(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Reads every screen not read yet, one at a time - a receiver's web server is a
    /// small thing, and the person may be opening a screen of their own meanwhile.
    /// A screen that fails to read is left unknown rather than called absent.
    /// </summary>
    public async Task FillAsync(
        IReadOnlyList<SetupItem> items, Func<SetupItem, Task<IReadOnlyList<SetupFact>?>> read, CancellationToken ct = default)
    {
        await _filling.WaitAsync(ct);
        Filling = true;
        try
        {
            foreach (var item in items)
            {
                if (ct.IsCancellationRequested) return;
                if (IsKnown(item.Key)) continue;

                try
                {
                    if (await read(item) is { } facts) Set(item.Key, facts);
                }
                catch (Exception)
                {
                    // Unknown is the honest state for a screen that would not read.
                }
            }
        }
        finally
        {
            Filling = false;
            _filling.Release();
            Changed?.Invoke();
        }
    }
}

/// <summary>One index per receiver for as long as the app runs, so the setup tab does
/// not read the whole menu again every time it is opened.</summary>
public sealed class SetupIndexCache
{
    private readonly ConcurrentDictionary<string, SetupIndex> _indexes = new(StringComparer.OrdinalIgnoreCase);

    public SetupIndex For(string host) => _indexes.GetOrAdd(host, _ => new SetupIndex());
}
