using System.Text.Json.Serialization;

namespace GroupTasker.Domain.Entities;

/// <summary>
/// Aggregate root representing a named group of shortcuts that can be pinned to the taskbar.
/// </summary>
public sealed class Group
{
    private string _name = "New Group";

    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>
    /// Display name. Control characters and double-quotes are rejected so the name is
    /// safe to use in inter-process protocols (see <c>SingleInstanceService</c>), in
    /// shortcut file names, and embedded in <c>.lnk</c> arguments.
    /// </summary>
    public string Name
    {
        get => _name;
        set => _name = ValidateName(value);
    }

    public string? IconPath { get; set; }

    /// <summary>User-provided custom icon path (.ico or .png). When set, overrides the auto-generated composite icon.</summary>
    public string? CustomIconPath { get; set; }

    /// <summary>Accent colour for the flyout border, as a hex string (e.g. "#4A9EFF"). Null = default dark grey.</summary>
    public string? AccentColor { get; set; }

    /// <summary>
    /// Show the type-to-filter search box at the top of this group's flyout.
    /// Defaults to false — the flyout is icon-first and the box is optional.
    /// </summary>
    public bool ShowSearchBox { get; set; }

    private List<Shortcut> _shortcuts = [];

    /// <summary>
    /// Shortcuts belonging to this group. Round-trips via <see cref="JsonIncludeAttribute"/>
    /// so the deserializer can populate the collection on init-only entities.
    /// The setter coalesces a JSON null to an empty list and drops null
    /// elements, so a malformed file/import can never leave a poisoned
    /// group whose every later load throws NullReferenceException.
    /// </summary>
    [JsonInclude]
    public List<Shortcut> Shortcuts
    {
        get => _shortcuts;
        // internal (not private) so the STJ source generators in
        // Infrastructure/Application can see the setter under trimming.
        internal set => _shortcuts = value?.Where(s => s is not null).ToList() ?? [];
    }

    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
    public DateTime ModifiedAt { get; set; } = DateTime.UtcNow;
    public bool IconCacheDirty { get; set; } = true;

    // --- Domain logic ---

    public void AddShortcut(Shortcut shortcut)
    {
        ArgumentNullException.ThrowIfNull(shortcut);
        // Same instance twice would share one SortOrder slot; duplicate Ids
        // break RemoveShortcut (removes both) and the Id-keyed icon cache.
        if (Shortcuts.Contains(shortcut))
            throw new ArgumentException("This shortcut instance is already in the group.", nameof(shortcut));
        if (Shortcuts.Any(s => s.Id == shortcut.Id))
            throw new ArgumentException($"A shortcut with Id {shortcut.Id} is already in the group.", nameof(shortcut));

        Shortcuts.Add(shortcut);
        shortcut.SortOrder = Shortcuts.Count - 1;
        MarkModified();
    }

    public bool RemoveShortcut(Guid shortcutId)
    {
        var removed = Shortcuts.RemoveAll(s => s.Id == shortcutId) > 0;
        if (removed)
        {
            // Renumber to keep SortOrder dense.
            for (var i = 0; i < Shortcuts.Count; i++)
                Shortcuts[i].SortOrder = i;
            MarkModified();
        }
        return removed;
    }

    /// <returns>True when the shortcut actually moved (a no-op move to the
    /// same index must not mark modified / dirty or trigger a save).</returns>
    public bool ReorderShortcut(Guid shortcutId, int newIndex)
    {
        var currentIndex = Shortcuts.FindIndex(s => s.Id == shortcutId);
        if (currentIndex < 0) return false;

        // After removal the list has Count-1 items; clamping to that range
        // allows moving to the very end.
        var target = Math.Clamp(newIndex, 0, Shortcuts.Count - 1);
        if (target == currentIndex) return false;

        var shortcut = Shortcuts[currentIndex];
        Shortcuts.RemoveAt(currentIndex);
        Shortcuts.Insert(target, shortcut);

        for (var i = 0; i < Shortcuts.Count; i++)
            Shortcuts[i].SortOrder = i;

        MarkModified();
        return true;
    }

    /// <summary>
    /// Replace the entire shortcut collection in one step. Used by the editor when the user
    /// reshuffles or removes multiple shortcuts at once. Maintains <see cref="MarkModified"/>
    /// semantics — callers should not mutate <see cref="Shortcuts"/> directly.
    /// </summary>
    public void ReplaceShortcuts(IEnumerable<Shortcut> shortcuts)
    {
        ArgumentNullException.ThrowIfNull(shortcuts);
        // Materialize first: enumerating the live list (self-reference),
        // a throwing enumerable, or null elements must not leave a
        // partially replaced collection behind.
        var materialized = shortcuts.ToList();
        if (materialized.Any(s => s is null))
            throw new ArgumentException("Shortcuts cannot contain null entries.", nameof(shortcuts));
        if (materialized.GroupBy(s => s.Id).Any(g => g.Key == Guid.Empty || g.Count() > 1))
            throw new ArgumentException("Shortcuts cannot contain empty or duplicate Ids.", nameof(shortcuts));

        Shortcuts.Clear();
        for (var i = 0; i < materialized.Count; i++)
        {
            materialized[i].SortOrder = i;
            Shortcuts.Add(materialized[i]);
        }
        MarkModified();
    }

    public void MarkIconCacheClean() => IconCacheDirty = false;

    private void MarkModified()
    {
        ModifiedAt = DateTime.UtcNow;
        IconCacheDirty = true;
    }

    /// <summary>Maximum group name length. The name becomes a file-name component
    /// (plus ".{Id}.lnk" suffix), so it must stay well under NTFS's 255-char limit.</summary>
    public const int MaxNameLength = 100;

    private static string ValidateName(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var trimmed = value.Trim();
        if (trimmed.Length == 0)
            throw new ArgumentException("Group name cannot be empty.", nameof(value));
        if (trimmed.Length > MaxNameLength)
            throw new ArgumentException($"Group name cannot exceed {MaxNameLength} characters.", nameof(value));
        // A trailing backslash escapes the closing quote of the .lnk
        // argument ("Foo\") under Windows command-line parsing.
        if (trimmed.EndsWith('\\') || trimmed.EndsWith('/'))
            throw new ArgumentException("Group name cannot end with a path separator.", nameof(value));

        foreach (var c in trimmed)
        {
            if (char.IsControl(c))
                throw new ArgumentException("Group name cannot contain control characters.", nameof(value));
            if (c == '"')
                throw new ArgumentException("Group name cannot contain double-quote characters.", nameof(value));
        }

        return trimmed;
    }
}
