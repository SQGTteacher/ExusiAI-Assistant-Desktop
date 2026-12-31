using System.IO;
using System.Text.Json;

namespace ExusiAI.FileViewer.Desktop;

internal sealed record RecentFileEntry(string Path, string DisplayName, DateTimeOffset LastOpenedUtc, bool Pinned = false);

internal sealed class RecentFilesStore
{
    private const int MaximumEntries = 12;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly string filePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ExusiAI",
        "FileViewer",
        "recent.json");

    public async Task<IReadOnlyList<RecentFileEntry>> LoadAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            var entries = await LoadCoreAsync(cancellationToken);
            var filtered = entries
                .Where(entry => File.Exists(entry.Path))
                .DistinctBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(entry => entry.Pinned)
                .ThenByDescending(entry => entry.LastOpenedUtc)
                .Take(MaximumEntries)
                .ToArray();

            if (filtered.Length != entries.Count)
                await SaveCoreAsync(filtered, cancellationToken);

            return filtered;
        }
        finally { gate.Release(); }
    }

    public async Task AddAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);

        await gate.WaitAsync(cancellationToken);
        try
        {
            var entries = await LoadCoreAsync(cancellationToken);
            var pinned = entries.Any(entry => entry.Pinned && string.Equals(entry.Path, fullPath, StringComparison.OrdinalIgnoreCase));
            var updated = entries
                .Where(entry => !string.Equals(entry.Path, fullPath, StringComparison.OrdinalIgnoreCase) && File.Exists(entry.Path))
                .Prepend(new RecentFileEntry(fullPath, Path.GetFileName(fullPath), DateTimeOffset.UtcNow, pinned))
                .OrderByDescending(entry => entry.Pinned)
                .ThenByDescending(entry => entry.LastOpenedUtc)
                .Take(MaximumEntries)
                .ToArray();
            await SaveCoreAsync(updated, cancellationToken);
        }
        finally { gate.Release(); }
    }

    public async Task SetPinnedAsync(string path, bool pinned)
    {
        await gate.WaitAsync();
        try
        {
            var entries = await LoadCoreAsync(default);
            var updated = ExusiAI.FileViewer.Core.RecentPins.Change(entries, path, pinned,
                item => item.Path, item => item.Pinned, (item, value) => item with { Pinned = value });
            await SaveCoreAsync(updated, default);
            var saved = await LoadCoreAsync(default);
            if (!saved.Any(item => string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase) && item.Pinned == pinned))
                throw new IOException("未能保存置顶状态，请检查历史文件权限。");
        }
        finally { gate.Release(); }
    }

    public async Task RemoveAsync(string path, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            var entries = await LoadCoreAsync(cancellationToken);
            await SaveCoreAsync(
                ExusiAI.FileViewer.Core.RecentHistory.Without(entries, entry => entry.Path, path),
                cancellationToken);
        }
        finally { gate.Release(); }
    }

    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try { await SaveCoreAsync([], cancellationToken); }
        finally { gate.Release(); }
    }

    private async Task<List<RecentFileEntry>> LoadCoreAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (!File.Exists(filePath)) return [];
            await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 16 * 1024, FileOptions.Asynchronous);
            return await JsonSerializer.DeserializeAsync<List<RecentFileEntry>>(stream, cancellationToken: cancellationToken) ?? [];
        }
        catch (JsonException) { return []; }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }

    private async Task SaveCoreAsync(IEnumerable<RecentFileEntry> entries, CancellationToken cancellationToken)
    {
        try
        {
            var directory = Path.GetDirectoryName(filePath)!;
            Directory.CreateDirectory(directory);
            var temporaryPath = filePath + ".tmp";

            await using (var stream = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None, 16 * 1024, FileOptions.Asynchronous))
            {
                await JsonSerializer.SerializeAsync(stream, entries, cancellationToken: cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }

            File.Move(temporaryPath, filePath, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
