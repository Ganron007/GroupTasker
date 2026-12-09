using System.Text.Json;
using System.Text.Json.Serialization;
using GroupTasker.Domain.Entities;
using GroupTasker.Domain.Interfaces;
using GroupTasker.Domain.Logging;

namespace GroupTasker.Infrastructure.Data;

/// <summary>
/// JSON file-based persistence for groups. Each group is stored as a separate
/// JSON file under <c>{ConfigRoot}/groups/{id}/group.json</c>.
/// Writes are atomic (tmp file + <see cref="File.Move(string,string,bool)"/>) and
/// per-group writes are serialised by a key lock so concurrent saves can't corrupt the file.
/// </summary>
public sealed class JsonGroupRepository : IGroupRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        // Write enums as string names going forward (so a future ordinal reshuffle
        // can't silently re-classify existing entries). Reads still accept the legacy
        // integer form via JsonStringEnumConverter's default allowIntegerValues=true,
        // so existing group.json files continue to deserialise correctly.
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly IConfigPathProvider _paths;
    private readonly ILogger _logger;
    private readonly Dictionary<Guid, SemaphoreSlim> _writeLocks = new();
    private readonly object _writeLocksGate = new();

    public JsonGroupRepository(IConfigPathProvider paths, ILogger? logger = null)
    {
        _paths = paths;
        _logger = logger ?? NullLogger.Instance;
    }

    public async Task<IReadOnlyList<Group>> GetAllAsync(CancellationToken ct = default)
    {
        var groupsDir = Path.Combine(_paths.ConfigRoot, "groups");
        if (!Directory.Exists(groupsDir))
            return Array.Empty<Group>();

        var groups = new List<Group>();
        foreach (var dir in Directory.GetDirectories(groupsDir))
        {
            ct.ThrowIfCancellationRequested();
            var file = Path.Combine(dir, "group.json");
            if (!File.Exists(file)) continue;

            var group = await ReadGroupAsync(file, ct).ConfigureAwait(false);
            if (group is not null) groups.Add(group);
        }

        return groups.OrderBy(g => g.CreatedAt).ToList();
    }

    public Task<Group?> GetByIdAsync(Guid id, CancellationToken ct = default)
        => ReadGroupAsync(GetGroupFilePath(id), ct);

    public async Task SaveAsync(Group group, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(group);
        // ModifiedAt is the domain's responsibility (Group.MarkModified). The repository
        // must NOT bump timestamps — that used to make a round-trip non-idempotent.

        var dir = GetGroupDir(group.Id);
        var finalPath = Path.Combine(dir, "group.json");

        var sem = GetLockFor(group.Id);
        await sem.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Optimistic concurrency (cross-process backstop): refuse to
            // overwrite a file newer than the copy being saved — that
            // means another process saved first and this write is stale.
            // Mutating operations bump ModifiedAt, so a legitimate save of
            // a loaded-then-edited group is always newer than stored.
            if (File.Exists(finalPath))
            {
                try
                {
                    var existingJson = await File.ReadAllTextAsync(finalPath, ct).ConfigureAwait(false);
                    var existing = JsonSerializer.Deserialize<Group>(existingJson, JsonOptions);
                    if (existing is not null && existing.ModifiedAt > group.ModifiedAt)
                    {
                        throw new InvalidOperationException(
                            $"Group {group.Id} was changed by another process (stored ModifiedAt {existing.ModifiedAt:o} is newer than {group.ModifiedAt:o}). Reload and retry.");
                    }
                }
                catch (InvalidOperationException) { throw; }
                catch (OperationCanceledException) { throw; }
                catch { /* unreadable/corrupt stored file: overwrite below */ }
            }

            // CreateDirectory inside the lock: a concurrent DeleteAsync used
            // to be able to remove the directory between creation and lock.
            Directory.CreateDirectory(dir);
            // Unique tmp name per write: the per-group lock is process-local,
            // so two processes saving the same group must not share one .tmp.
            var tmpPath = finalPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var json = JsonSerializer.Serialize(group, JsonOptions);
                await File.WriteAllTextAsync(tmpPath, json, ct).ConfigureAwait(false);
                // Atomic swap so partial writes can never leave a half-written group.json behind.
                File.Move(tmpPath, finalPath, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { /* best effort */ }
            }
        }
        finally
        {
            sem.Release();
        }
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken ct = default)
    {
        // Take the same per-group lock as SaveAsync: previously delete ran
        // unlocked, so a save in flight could resurrect the group, fail on
        // the disappearing directory, or race File.Move.
        var sem = GetLockFor(id);
        await sem.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            var dir = GetGroupDir(id);
            if (!Directory.Exists(dir)) return false;

            Directory.Delete(dir, recursive: true);
            return true;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.Error(ex, "Failed to delete group {GroupId}", id);
            return false;
        }
        finally
        {
            sem.Release();
        }
    }

    private async Task<Group?> ReadGroupAsync(string file, CancellationToken ct)
    {
        if (!File.Exists(file)) return null;

        // Retry sharing violations: a concurrent save in another process
        // can briefly hold the file; returning null here would silently
        // make the group vanish from every list.
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var json = await File.ReadAllTextAsync(file, ct).ConfigureAwait(false);
                return JsonSerializer.Deserialize<Group>(json, JsonOptions);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && attempt < 2)
            {
                await Task.Delay(30 * (attempt + 1), ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "Failed to read group from {FilePath}", file);
                return null;
            }
        }
    }

    private SemaphoreSlim GetLockFor(Guid id)
    {
        lock (_writeLocksGate)
        {
            if (!_writeLocks.TryGetValue(id, out var sem))
            {
                sem = new SemaphoreSlim(1, 1);
                _writeLocks[id] = sem;
            }
            return sem;
        }
    }

    private string GetGroupDir(Guid id) => _paths.GetGroupPath(id);
    private string GetGroupFilePath(Guid id) => Path.Combine(GetGroupDir(id), "group.json");
}
