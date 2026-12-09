using System.Linq;
using GroupTasker.Domain.Entities;
using GroupTasker.Domain.Interfaces;
using GroupTasker.Domain.Logging;
using GroupTasker.Domain.ValueObjects;

namespace GroupTasker.Application.Services;

/// <summary>
/// Application service that orchestrates group operations across domain and infrastructure.
/// Thin: delegates validation to the domain entity, persistence to the repository,
/// icon work to the icon cache, and shell-side actions to <see cref="IShellGateway"/>.
/// </summary>
public sealed class GroupService
{
    private readonly IGroupRepository _repository;
    private readonly IIconCacheService _iconCache;
    private readonly IShortcutService _shortcutService;
    private readonly IConfigPathProvider _paths;
    private readonly IShellGateway _shell;
    private readonly ILogger _logger;

    // Serializes load-mutate-save sequences per group within this process.
    // (The repository lock only covers the file write; a cross-process
    // stale overwrite is additionally caught by its ModifiedAt guard.)
    private readonly Dictionary<Guid, SemaphoreSlim> _groupLocks = new();
    private readonly object _groupLocksGate = new();

    public GroupService(
        IGroupRepository repository,
        IIconCacheService iconCache,
        IShortcutService shortcutService,
        IConfigPathProvider paths,
        IShellGateway shell,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(iconCache);
        ArgumentNullException.ThrowIfNull(shortcutService);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(shell);

        _repository = repository;
        _iconCache = iconCache;
        _shortcutService = shortcutService;
        _paths = paths;
        _shell = shell;
        _logger = logger ?? NullLogger.Instance;
    }

    private SemaphoreSlim GetGroupLock(Guid groupId)
    {
        lock (_groupLocksGate)
        {
            if (!_groupLocks.TryGetValue(groupId, out var sem))
            {
                sem = new SemaphoreSlim(1, 1);
                _groupLocks[groupId] = sem;
            }
            return sem;
        }
    }

    public Task<IReadOnlyList<Group>> GetAllGroupsAsync(CancellationToken ct = default)
        => _repository.GetAllAsync(ct);

    public Task<Group?> GetGroupAsync(Guid id, CancellationToken ct = default)
        => _repository.GetByIdAsync(id, ct);

    public async Task<Group> CreateGroupAsync(string name, IEnumerable<Shortcut>? initialShortcuts = null, CancellationToken ct = default)
    {
        var group = new Group { Name = name };

        if (initialShortcuts is not null)
        {
            foreach (var s in initialShortcuts)
                group.AddShortcut(s);
        }

        await BuildIconsIfDirtyAsync(group, ct);
        await _repository.SaveAsync(group, ct);
        _logger.Information("Created group {GroupId} with name {GroupName} and {ShortcutCount} shortcuts", group.Id, group.Name, group.Shortcuts.Count);
        return group;
    }

    /// <summary>
    /// Persist a pre-built <see cref="Group"/> (with shortcuts + custom icon + accent
    /// already populated) in a single save. Use this when the caller needs full control
    /// over the entity before the first disk write.
    /// </summary>
    public async Task SaveNewGroupAsync(Group group, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(group);
        await BuildIconsIfDirtyAsync(group, ct);
        await _repository.SaveAsync(group, ct);
        _logger.Information("Created group {GroupId} with name {GroupName} and {ShortcutCount} shortcuts", group.Id, group.Name, group.Shortcuts.Count);
    }

    public async Task DeleteGroupAsync(Guid id, CancellationToken ct = default)
    {
        var sem = GetGroupLock(id);
        await sem.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await DeleteGroupLockedAsync(id, ct);
        }
        finally { sem.Release(); }
    }

    private async Task DeleteGroupLockedAsync(Guid id, CancellationToken ct)
    {
        var group = await _repository.GetByIdAsync(id, ct)
            ?? throw new InvalidOperationException($"Group {id} not found.");

        // The repository owns the group folder (and its per-group write
        // lock); deleting it here first bypassed that lock and made the
        // repository result meaningless.
        var deleted = await _repository.DeleteAsync(id, ct);
        if (!deleted)
            _logger.Error("Repository reported group {GroupId} ({GroupName}) was not deleted", group.Id, group.Name);

        // Best-effort: remove the pinned launcher link so it does not
        // linger pointing at a deleted group ("(not found)" flyouts).
        try
        {
            var linkPath = Path.Combine(_paths.ShortcutFolder,
                $"{Domain.FileNameSanitizer.Sanitize(group.Name)}.{group.Id:N}.lnk");
            if (File.Exists(linkPath)) File.Delete(linkPath);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Failed to delete launcher link for group {GroupId}", group.Id);
        }

        _logger.Information("Deleted group {GroupId} ({GroupName})", group.Id, group.Name);
    }

    public async Task AddShortcutAsync(Guid groupId, string sourcePath, CancellationToken ct = default)
    {
        var sem = GetGroupLock(groupId);
        await sem.WaitAsync(ct).ConfigureAwait(false);
        try { await AddShortcutLockedAsync(groupId, sourcePath, ct); }
        finally { sem.Release(); }
    }

    private async Task AddShortcutLockedAsync(Guid groupId, string sourcePath, CancellationToken ct)
    {
        var group = await _repository.GetByIdAsync(groupId, ct)
            ?? throw new InvalidOperationException($"Group {groupId} not found.");

        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);

        var resolved = _shortcutService.Resolve(sourcePath);
        group.AddShortcut(resolved);

        // Refresh icons (incl. the composite) before saving: the domain
        // marks the cache dirty on add, but nothing rebuilt the composite,
        // so the taskbar icon kept showing the pre-add artwork.
        await BuildIconsIfDirtyAsync(group, ct);

        await _repository.SaveAsync(group, ct);
        _logger.Information("Added shortcut {SourcePath} to group {GroupId} ({GroupName})", resolved.SourcePath, group.Id, group.Name);
    }

    public async Task RemoveShortcutAsync(Guid groupId, Guid shortcutId, CancellationToken ct = default)
    {
        var sem = GetGroupLock(groupId);
        await sem.WaitAsync(ct).ConfigureAwait(false);
        try { await RemoveShortcutLockedAsync(groupId, shortcutId, ct); }
        finally { sem.Release(); }
    }

    private async Task RemoveShortcutLockedAsync(Guid groupId, Guid shortcutId, CancellationToken ct)
    {
        var group = await _repository.GetByIdAsync(groupId, ct)
            ?? throw new InvalidOperationException($"Group {groupId} not found.");

        if (group.RemoveShortcut(shortcutId))
        {
            await BuildIconsIfDirtyAsync(group, ct);
            await _repository.SaveAsync(group, ct);
        }
    }

    public async Task ReorderShortcutAsync(Guid groupId, Guid shortcutId, int newIndex, CancellationToken ct = default)
    {
        var sem = GetGroupLock(groupId);
        await sem.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var group = await _repository.GetByIdAsync(groupId, ct)
                ?? throw new InvalidOperationException($"Group {groupId} not found.");

            // No-op moves (same index / unknown shortcut) must not save.
            if (!group.ReorderShortcut(shortcutId, newIndex))
                return;

            await BuildIconsIfDirtyAsync(group, ct);
            await _repository.SaveAsync(group, ct);
        }
        finally { sem.Release(); }
    }

    public async Task RebuildIconCacheAsync(Guid groupId, CancellationToken ct = default)
    {
        var sem = GetGroupLock(groupId);
        await sem.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var group = await _repository.GetByIdAsync(groupId, ct)
                ?? throw new InvalidOperationException($"Group {groupId} not found.");

            var groupPath = _paths.GetGroupPath(group.Id);
            await _iconCache.RebuildCacheAsync(group, groupPath, ct);
            group.MarkIconCacheClean();
            await _repository.SaveAsync(group, ct);
        }
        finally { sem.Release(); }
    }

    /// <summary>
    /// Save an existing group with its full shortcut list. Builds icons only if
    /// <see cref="Group.IconCacheDirty"/> is set, so renames and reorders are cheap.
    /// </summary>
    public async Task SaveGroupAsync(Group group, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(group);
        var sem = GetGroupLock(group.Id);
        await sem.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await BuildIconsIfDirtyAsync(group, ct);
            await _repository.SaveAsync(group, ct);
        }
        finally { sem.Release(); }
    }

    /// <summary>
    /// Rebuilds the group icon, creates a .lnk launcher shortcut, and attempts to
    /// pin it to the Windows taskbar. The caller (UI) is responsible for any
    /// follow-up such as opening the shortcut folder in Explorer.
    /// </summary>
    public async Task<PinResult> PinGroupToTaskbarAsync(Guid groupId, CancellationToken ct = default)
    {
        var sem = GetGroupLock(groupId);
        await sem.WaitAsync(ct).ConfigureAwait(false);
        try { return await PinGroupToTaskbarLockedAsync(groupId, ct); }
        finally { sem.Release(); }
    }

    private async Task<PinResult> PinGroupToTaskbarLockedAsync(Guid groupId, CancellationToken ct)
    {
        var group = await _repository.GetByIdAsync(groupId, ct)
            ?? throw new InvalidOperationException($"Group {groupId} not found.");

        string? launcherLinkPath = null;
        try
        {
            await BuildIconsIfDirtyAsync(group, ct);
            await _repository.SaveAsync(group, ct);

            launcherLinkPath = _shortcutService.CreateGroupLauncherLink(group, group.IconPath!);
            var pinned = _shortcutService.PinToTaskbar(group, launcherLinkPath);

            // Revealing the folder is cosmetic: its failure must not turn a
            // successful pin into a reported failure (and lose the path).
            try
            {
                var shortcutDir = Path.GetDirectoryName(launcherLinkPath);
                if (shortcutDir is not null)
                    _shell.RevealInFileManager(shortcutDir);
            }
            catch (Exception revealEx)
            {
                _logger.Error(revealEx, "Pinned group {GroupId} but failed to reveal the shortcut folder", group.Id);
            }

            var outcome = pinned ? PinOutcome.Pinned : PinOutcome.ShortcutCreatedManualPinRequired;
            _logger.Information("Pinned group {GroupId} ({GroupName}): {Outcome}", group.Id, group.Name, outcome);
            return new PinResult(outcome, launcherLinkPath);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Failed to pin group {GroupId} ({GroupName}) to taskbar", group.Id, group.Name);
            return new PinResult(PinOutcome.Failed, launcherLinkPath ?? string.Empty, ex.Message);
        }
    }

    private async Task BuildIconsIfDirtyAsync(Group group, CancellationToken ct)
    {
        var groupPath = _paths.GetGroupPath(group.Id);

        // Per-shortcut icons. Always run the extraction pipeline:
        // GetIconPathAsync re-extracts from the source and rewrites the
        // cache only when the bytes changed, so an exe that was updated or
        // recoloured since the cache was written is picked up here.
        // Fingerprint the cached files first so a changed per-shortcut
        // icon forces a composite rebuild even when IconCacheDirty is
        // false (the reported "taskbar icon never changes colour" bug).
        var before = new Dictionary<Guid, byte[]?>();
        foreach (var shortcut in group.Shortcuts)
            before[shortcut.Id] = ReadFileBytesOrNull(shortcut.IconPath);

        foreach (var shortcut in group.Shortcuts)
        {
            shortcut.IconPath = await _iconCache.GetIconPathAsync(shortcut, groupPath, ct);
        }

        var iconsChanged = group.Shortcuts.Any(s =>
            !BytesEqual(before[s.Id], ReadFileBytesOrNull(s.IconPath)));

        if (!group.IconCacheDirty && !iconsChanged && group.IconPath is not null && File.Exists(group.IconPath))
            return;

        group.IconPath = await _iconCache.BuildGroupIconAsync(group, groupPath, ct);
        group.MarkIconCacheClean();
    }

    private static byte[]? ReadFileBytesOrNull(string? path)
    {
        try { return path is not null && File.Exists(path) ? File.ReadAllBytes(path) : null; }
        catch { return null; }
    }

    private static bool BytesEqual(byte[]? a, byte[]? b)
    {
        if (a is null || b is null) return a is null && b is null;
        return a.AsSpan().SequenceEqual(b);
    }

    /// <summary>Export all groups to a single JSON file at the given path.</summary>
    public async Task ExportGroupsAsync(string filePath, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        var groups = await _repository.GetAllAsync(ct);
        var json = System.Text.Json.JsonSerializer.Serialize(groups, new System.Text.Json.JsonSerializerOptions
        {
            WriteIndented = true,
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
        });

        // Atomic: a cancelled/truncated write must not destroy a previous
        // good backup at the same path.
        var tmpPath = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(tmpPath, json, ct);
            File.Move(tmpPath, filePath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { /* best effort */ }
        }

        _logger.Information("Exported {Count} groups to {FilePath}", groups.Count, filePath);
    }

    /// <summary>Import groups from a JSON file. Overwrites existing groups with the same Id.</summary>
    public async Task<int> ImportGroupsAsync(string filePath, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        var json = await File.ReadAllTextAsync(filePath, ct);
        var groups = System.Text.Json.JsonSerializer.Deserialize<List<Group>>(json, new System.Text.Json.JsonSerializerOptions
        {
            // Accept both PascalCase (export) and camelCase (repository
            // files / hand-edited backups). Without this, camelCase input
            // silently deserializes to default groups with no shortcuts
            // and the corruption is persisted as a "successful" import.
            PropertyNameCaseInsensitive = true,
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
        });

        if (groups is null) return 0;

        // Validate (and renormalize) everything before the first save so a
        // malformed backup fails loudly instead of persisting poisoned
        // groups that crash every later load.
        ValidateImportedGroups(groups);

        foreach (var group in groups)
        {
            // Icons/IconPaths in the backup belong to the machine that
            // exported them; force a rebuild against local targets.
            group.IconCacheDirty = true;
            // Import intentionally overwrites: stamp now so the repository's
            // stale-write guard does not reject older backups.
            group.ModifiedAt = DateTime.UtcNow;
            await BuildIconsIfDirtyAsync(group, ct);
            await _repository.SaveAsync(group, ct);
        }

        _logger.Information("Imported {Count} groups from {FilePath}", groups.Count, filePath);
        return groups.Count;
    }

    private static void ValidateImportedGroups(List<Group> groups)
    {
        var seenGroupIds = new HashSet<Guid>();
        for (var gi = 0; gi < groups.Count; gi++)
        {
            var group = groups[gi]
                ?? throw new InvalidDataException($"Import failed: entry {gi + 1} is null.");

            if (group.Id == Guid.Empty)
                throw new InvalidDataException($"Import failed: group '{group.Name}' has an empty Id.");
            if (!seenGroupIds.Add(group.Id))
                throw new InvalidDataException($"Import failed: duplicate group Id {group.Id} ('{group.Name}').");

            var seenShortcutIds = new HashSet<Guid>();
            for (var si = 0; si < group.Shortcuts.Count; si++)
            {
                var shortcut = group.Shortcuts[si]
                    ?? throw new InvalidDataException($"Import failed: group '{group.Name}' shortcut {si + 1} is null.");
                if (shortcut.Id == Guid.Empty)
                    throw new InvalidDataException($"Import failed: group '{group.Name}' shortcut {si + 1} has an empty Id.");
                if (!seenShortcutIds.Add(shortcut.Id))
                    throw new InvalidDataException($"Import failed: group '{group.Name}' has duplicate shortcut Id {shortcut.Id}.");
                if (!Enum.IsDefined(shortcut.Type))
                    throw new InvalidDataException($"Import failed: group '{group.Name}' shortcut '{shortcut.DisplayName}' has an undefined Type value {(int)shortcut.Type}.");
                if (string.IsNullOrWhiteSpace(shortcut.SourcePath))
                    throw new InvalidDataException($"Import failed: group '{group.Name}' shortcut '{shortcut.DisplayName}' has an empty SourcePath.");

                shortcut.SortOrder = si;
            }
        }
    }
}
