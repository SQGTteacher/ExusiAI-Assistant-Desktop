using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace ExusiAI.Plugin.ClassIsland;

[Flags]
internal enum ImportParts
{
    None = 0,
    Settings = 1,
    Profiles = 2,
    Config = 4,
    All = Settings | Profiles | Config
}

/// <summary>Copies upstream user data into the isolated embedded data root.</summary>
internal static class ClassIslandDataImporter
{
    internal const string ImportTransactionDirectoryName = ".ExusiAI-ClassIsland-Import";
    private const string PartialPrefix = "ClassIsland-before-import-partial-";
    private static readonly (ImportParts Part, string Name)[] ManagedNames =
        [(ImportParts.Settings, "Settings.json"), (ImportParts.Profiles, "Profiles"), (ImportParts.Config, "Config")];

    internal static IReadOnlyList<string> ListBackups(string dataDirectory)
    {
        var parent = Directory.GetParent(NormalizeDirectory(dataDirectory))?.FullName;
        if (parent is null || !Directory.Exists(parent)) return [];
        return Directory.EnumerateDirectories(parent, "ClassIsland-before-import-*")
            .Concat(Directory.EnumerateDirectories(parent, "ClassIsland-backup-*"))
            .Where(path => (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0 &&
                File.Exists(Path.Combine(path, "Settings.json")))
            .OrderByDescending(Directory.GetCreationTimeUtc).ThenByDescending(Path.GetFileName, StringComparer.Ordinal).ToArray();
    }

    internal static Task<string> ImportAsync(string sourceDirectory, string dataDirectory,
        Action stopHost, Func<bool> isHostStopped, CancellationToken cancellationToken = default) =>
        ImportAsync(sourceDirectory, dataDirectory, () => { stopHost(); return Task.CompletedTask; }, isHostStopped, cancellationToken);

    internal static Task<string> ImportAsync(string sourceDirectory, string dataDirectory,
        Func<Task> stopHost, Func<bool> isHostStopped, CancellationToken cancellationToken = default,
        Func<string, Task<bool>>? confirm = null, ImportParts parts = ImportParts.All) =>
        Task.Run(() => Import(sourceDirectory, dataDirectory, stopHost, isHostStopped, cancellationToken, confirm, parts),
            cancellationToken);

    private static async Task<string> Import(string sourceDirectory, string dataDirectory,
        Func<Task> stopHost, Func<bool> isHostStopped, CancellationToken cancellationToken,
        Func<string, Task<bool>>? confirm, ImportParts parts)
    {
        if (parts == ImportParts.None || (parts & ~ImportParts.All) != 0)
            throw new ArgumentException("请至少选择一项要替换的数据。", nameof(parts));
        var source = NormalizeDirectory(sourceDirectory);
        var destination = NormalizeDirectory(dataDirectory);
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请选择原版 ClassIsland 的 Data 文件夹。");
        if (IsInDirectory(destination, source) || IsInDirectory(source, destination))
            throw new ArgumentException("原版目录与 ExusiAI 数据目录不能互相包含。");
        if (Directory.Exists(destination) &&
            (File.GetAttributes(destination) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("ExusiAI 数据目录是链接，导入已取消。");
        if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0 ||
            !File.Exists(Path.Combine(source, "Settings.json")))
            throw new InvalidDataException("所选目录不是有效的 ClassIsland Data 文件夹。");

        var parent = Directory.GetParent(destination)?.FullName
            ?? throw new InvalidOperationException("目标数据目录无有效父目录。");
        Directory.CreateDirectory(parent);
        var token = Guid.NewGuid().ToString("N");
        var staging = Path.Combine(parent, "ClassIsland-import-" + token);
        // The previous directory is also the rollback record. Include the scope in its name
        // so it is published atomically with the transaction and survives repeated recovery.
        var prefix = parts == ImportParts.All ? "ClassIsland-before-import-" : $"{PartialPrefix}{(int)parts}-";
        var backup = Path.Combine(parent, prefix + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + token);
        var incoming = Path.Combine(staging, "Incoming");
        Directory.CreateDirectory(incoming);
        try
        {
            var preview = ReadSnapshot(source, incoming, cancellationToken, parts);
            if (confirm is not null)
                preview += CompareSnapshot(incoming, destination, parts, cancellationToken);
            if (parts.HasFlag(ImportParts.Settings) != parts.HasFlag(ImportParts.Profiles))
                preview += Environment.NewLine + "未同时替换设置和课表，完成后可能需要重新选择课表。";
            cancellationToken.ThrowIfCancellationRequested();
            if (confirm is not null && !await confirm(preview).ConfigureAwait(false))
                throw new OperationCanceledException("已取消替换。");

            cancellationToken.ThrowIfCancellationRequested();
            await stopHost().ConfigureAwait(false);
            if (!isHostStopped())
                throw new IOException("原版信息岛尚未停止，导入已取消；请重启 ExusiAI 后再试。");

            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(destination);
            using var importLock = OpenImportLock(destination);
            var pending = Path.Combine(destination, ImportTransactionDirectoryName);
            RecoverImport(destination, pending);
            var backupName = Path.GetFileName(backup);
            var stagedBackup = Directory.CreateDirectory(Path.Combine(staging, backupName));
            if (parts != ImportParts.All)
            {
                // The session has flushed its final changes. Copy retained items for a full undo
                // snapshot but never move them out of the live directory, even during rollback.
                if (!File.Exists(Path.Combine(destination, "Settings.json")))
                    throw new InvalidDataException("当前没有可备份的设置，请先启动一次 ClassIsland 或选择全部导入。");
                ReadSnapshot(destination, stagedBackup.FullName, cancellationToken, moveLater: parts);
            }

            // Cancellation ends here. Replacement must commit or recover the original data.
            cancellationToken.ThrowIfCancellationRequested();
            MoveWithRetry(() => Directory.Move(staging, pending));

            var previous = Path.Combine(pending, backupName);
            incoming = Path.Combine(pending, "Incoming");
            try
            {
                MoveManagedFiles(destination, previous, parts);
                Directory.CreateDirectory(Path.Combine(pending, "Applying"));
                MoveManagedFiles(incoming, destination, parts);

                // Publishing the previous data also marks the transaction as committed.
                MoveWithRetry(() => Directory.Move(previous, backup));
            }
            catch (Exception replacementError)
            {
                try { RecoverImport(destination, pending); }
                catch (Exception recoveryError)
                {
                    throw new IOException($"无法回滚 ClassIsland 数据替换。恢复数据保留在 {pending}。",
                        new AggregateException(replacementError, recoveryError));
                }
                throw;
            }

            CleanupImport(pending);
            return backup;
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
        }
    }

    internal static bool RecoverInterruptedImport(string dataDirectory)
    {
        var destination = NormalizeDirectory(dataDirectory);
        var pending = Path.Combine(destination, ImportTransactionDirectoryName);
        if (!Directory.Exists(pending)) return false;
        using var importLock = OpenImportLock(destination);
        return RecoverImport(destination, pending);
    }

    private static FileStream OpenImportLock(string destination)
    {
        CheckDirectoryLink(destination);
        return new FileStream(Path.Combine(destination, ImportTransactionDirectoryName + ".lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private static bool RecoverImport(string destination, string pending)
    {
        if (!Directory.Exists(pending)) return false;
        CheckDirectoryLink(pending);

        var previous = Directory.EnumerateDirectories(pending, "ClassIsland-before-import-*").SingleOrDefault();
        if (previous is not null)
        {
            CheckDirectoryLink(previous);
            var parts = ReadRecoveryParts(Path.GetFileName(previous));
            var applying = Path.Combine(pending, "Applying");
            if (Directory.Exists(applying))
            {
                CheckDirectoryLink(applying);
                var incoming = Path.Combine(pending, "Incoming");
                CheckDirectoryLink(incoming);
                // While Applying exists, every selected live entry belongs to the incoming data.
                // Moving it back makes this step repeatable if recovery is interrupted.
                MoveManagedFiles(destination, incoming, parts);
                Directory.Delete(applying);
            }
            MoveManagedFiles(previous, destination, parts);
        }

        CleanupImport(pending);
        return previous is not null;
    }

    private static ImportParts ReadRecoveryParts(string name)
    {
        // Original and full replacements have no scope tag.
        if (!name.StartsWith(PartialPrefix, StringComparison.OrdinalIgnoreCase)) return ImportParts.All;
        var suffix = name.AsSpan(PartialPrefix.Length);
        if (suffix.Length < 3 || suffix[1] != '-' || suffix[0] is < '1' or > '6')
            throw new InvalidDataException("无法确定中断导入的替换范围，已保留原始数据和暂存目录。");
        return (ImportParts)(suffix[0] - '0');
    }

    private static void MoveManagedFiles(string source, string destination, ImportParts parts)
    {
        foreach (var (part, name) in ManagedNames)
        {
            if (!parts.HasFlag(part)) continue;
            var entry = Path.Combine(source, name);
            FileAttributes attributes;
            try { attributes = File.GetAttributes(entry); }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                continue;
            }
            var target = Path.Combine(destination, name);
            MoveWithRetry(() =>
            {
                if ((attributes & FileAttributes.Directory) != 0) Directory.Move(entry, target);
                else File.Move(entry, target);
            });
        }
    }

    // Windows can briefly retain handles after a session stops. Retry only the atomic rename,
    // never the whole transaction. The original exception must reach rollback on exhaustion.
    internal static void MoveWithRetry(Action move, Action<int>? wait = null)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                move();
                return;
            }
            catch (Exception error) when (attempt < 6 && IsHandleConflict(error))
            {
                var delay = 25 << attempt;
                if (wait is null) Thread.Sleep(delay);
                else wait(delay);
            }
        }
    }

    private static bool IsHandleConflict(Exception error) =>
        error is UnauthorizedAccessException ||
        error is IOException && error.HResult is
            5 or 32 or 33 or // Raw Win32 codes from directory moves
            unchecked((int)0x80070005) or // Access denied during directory rename
            unchecked((int)0x80070020) or // Sharing violation
            unchecked((int)0x80070021);   // Lock violation

    private static void CheckDirectoryLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException($"ClassIsland 数据目录是链接：{path}");
    }

    private static void CleanupImport(string pending)
    {
        try { Directory.Delete(pending, true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("ClassIsland import workspace could not be cleaned: {0}", error.Message);
        }
    }

    internal static Task<string> CreateBackupAsync(string dataDirectory, CancellationToken cancellationToken) =>
        Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            RecoverInterruptedImport(dataDirectory);
            return SaveLocalBackup(NormalizeDirectory(dataDirectory), dataDirectory,
                "ClassIsland-backup-", cancellationToken);
        }, cancellationToken);

    internal static Task<string> AddExternalBackupAsync(string sourceDirectory, string dataDirectory,
        CancellationToken cancellationToken) =>
        Task.Run(() =>
        {
            var source = NormalizeDirectory(sourceDirectory);
            var data = NormalizeDirectory(dataDirectory);
            if (IsInDirectory(source, data) || IsInDirectory(data, source))
                throw new ArgumentException("请选择独立的 ClassIsland 备份文件夹。");

            return SaveLocalBackup(source, data, "ClassIsland-backup-imported-", cancellationToken);
        }, cancellationToken);

    internal static Task<string> ExportBackupAsync(string backupDirectory, string dataDirectory, string targetDirectory,
        CancellationToken cancellationToken) =>
        Task.Run(() =>
        {
            var source = NormalizeDirectory(backupDirectory);
            var target = NormalizeDirectory(targetDirectory);
            var localBackups = ListBackups(dataDirectory);
            if (!localBackups.Contains(source, StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("所选备份已不可用，请刷新备份列表。");
            if (IsInDirectory(target, NormalizeDirectory(dataDirectory)) ||
                localBackups.Any(backup => IsInDirectory(target, backup)))
                throw new ArgumentException("请选择数据和备份目录之外的导出位置。");

            var exported = Path.Combine(target, Path.GetFileName(source));
            if (Directory.Exists(exported) || File.Exists(exported))
                throw new IOException("导出位置已有同名备份，请选择其他文件夹。");

            return SaveSnapshot(source, exported, cancellationToken);
        }, cancellationToken);

    private static string SaveLocalBackup(string source, string dataDirectory, string prefix,
        CancellationToken cancellationToken)
    {
        var parent = Directory.GetParent(NormalizeDirectory(dataDirectory))?.FullName
            ?? throw new InvalidOperationException("数据目录无有效父目录。");
        var backup = Path.Combine(parent, $"{prefix}{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
        return SaveSnapshot(source, backup, cancellationToken);
    }

    private static string SaveSnapshot(string source, string backup, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(Path.Combine(source, "Settings.json")))
            throw new InvalidDataException("所选目录缺少 ClassIsland 的 Settings.json。");
        if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("所选数据目录是链接。");

        var staging = Path.Combine(Path.GetDirectoryName(backup)!, "ClassIsland-staging-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            ReadSnapshot(source, staging, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            MoveWithRetry(() => Directory.Move(staging, backup));
            return backup;
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
        }
    }

    private static string NormalizeDirectory(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static bool IsInDirectory(string path, string directory) =>
        string.Equals(path, directory, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(directory.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    internal static Task<string> InspectBackupAsync(string backup, string dataDirectory, CancellationToken token) =>
        Task.Run(() =>
        {
            var source = NormalizeDirectory(backup);
            if (!ListBackups(dataDirectory).Contains(source, StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("所选备份已不可用，请刷新备份列表。");
            return ReadSnapshot(source, null, token) + CompareSnapshot(source, NormalizeDirectory(dataDirectory), ImportParts.All, token);
        }, token);

    // With a staging path, describe exactly the bytes copied for replacement.
    // Without one, inspect in place and never create a temporary backup.
    private static string ReadSnapshot(string source, string? staging, CancellationToken token,
        ImportParts parts = ImportParts.All, ImportParts moveLater = ImportParts.None)
    {
        var lines = new List<string>();
        foreach (var (part, name) in ManagedNames)
        {
            token.ThrowIfCancellationRequested();
            if (!parts.HasFlag(part))
            {
                lines.Add($"{name}：保留当前数据");
                continue;
            }
            var path = Path.Combine(source, name);
            // Selected originals will be moved into the undo snapshot at commit time.
            // Validate them now, without creating a conflicting copy.
            var target = staging is null || moveLater.HasFlag(part) ? null : Path.Combine(staging, name);
            FileAttributes attributes;
            try { attributes = File.GetAttributes(path); }
            catch (FileNotFoundException) when (name != "Settings.json")
            {
                if (parts != ImportParts.All)
                    throw new InvalidDataException($"来源缺少所选的 {name} 文件夹，请取消勾选该项或更换来源。");
                lines.Add($"{name}：缺失，替换后将清空当前内容");
                continue;
            }
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"数据目录包含链接：{path}");
            if (name == "Settings.json")
            {
                if ((attributes & FileAttributes.Directory) != 0)
                    throw new InvalidDataException("Settings.json 必须是文件。");
                if (target is not null) CopyFile(path, target, token);
                using var document = JsonDocument.Parse(File.ReadAllText(target ?? path));
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException("Settings.json 的根节点必须是对象。");
                lines.Add($"Settings.json：{new FileInfo(target ?? path).Length:N0} 字节");
                continue;
            }
            if ((attributes & FileAttributes.Directory) == 0)
                throw new InvalidDataException($"数据中的 {name} 必须是文件夹。");
            var (files, bytes) = ReadDirectory(path, target, token);
            lines.Add(files == 0 ? $"{name}：空文件夹，替换后将清空当前内容"
                : $"{name}：{files:N0} 个文件，{bytes:N0} 字节");
        }
        return string.Join(Environment.NewLine, lines);
    }

    private static (long Files, long Bytes) ReadDirectory(string source, string? target, CancellationToken token)
    {
        if (target is not null) Directory.CreateDirectory(target);
        long files = 0, bytes = 0;
        foreach (var entry in Directory.EnumerateFileSystemEntries(source))
        {
            token.ThrowIfCancellationRequested();
            var attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"数据目录包含链接：{entry}");
            var destination = target is null ? null : Path.Combine(target, Path.GetFileName(entry));
            if ((attributes & FileAttributes.Directory) != 0)
            {
                var nested = ReadDirectory(entry, destination, token);
                files += nested.Files;
                bytes += nested.Bytes;
            }
            else
            {
                if (destination is not null) CopyFile(entry, destination, token);
                bytes += new FileInfo(destination ?? entry).Length;
                files++;
            }
        }
        return (files, bytes);
    }

    private static string CompareSnapshot(string incoming, string live, ImportParts parts, CancellationToken token)
    {
        var lines = new List<string> { "预计文件变化（按当前磁盘内容，未计空目录）" };
        var left = new byte[32768];
        var right = new byte[left.Length];
        foreach (var (part, name) in ManagedNames)
        {
            if (!parts.HasFlag(part)) continue;
            token.ThrowIfCancellationRequested();
            try
            {
                var current = IndexFiles(live, name, token);
                var proposed = IndexFiles(incoming, name, token);
                int added = 0, changed = 0, same = 0;
                foreach (var (key, path) in proposed)
                {
                    token.ThrowIfCancellationRequested();
                    if (!current.Remove(key, out var original)) added++;
                    else if (SameContent(original, path, left, right, token)) same++;
                    else changed++;
                }
                lines.Add($"{name}：新增 {added:N0}，修改 {changed:N0}，删除 {current.Count:N0}，相同 {same:N0}");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                // Comparison is advisory. Do not report an unreadable tree as empty.
                lines.Add($"{name}：无法完整比较，请先核对原文件。");
            }
        }
        token.ThrowIfCancellationRequested();
        return Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, lines);
    }

    private static Dictionary<string, string> IndexFiles(string root, string name, CancellationToken token)
    {
        var files = new Dictionary<string, string>(OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var path = Path.Combine(root, name);
        FileAttributes attributes;
        try
        {
            CheckDirectoryLink(root);
            attributes = File.GetAttributes(path);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return files; }

        var pending = new Stack<(string Path, FileAttributes Attributes)>();
        pending.Push((path, attributes));
        var entries = 1;
        while (pending.TryPop(out var item))
        {
            token.ThrowIfCancellationRequested();
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"数据目录包含链接：{item.Path}");
            if ((item.Attributes & FileAttributes.Directory) == 0)
            {
                if (!files.TryAdd(Path.GetRelativePath(root, item.Path), item.Path))
                    throw new IOException("文件名冲突。");
                continue;
            }
            foreach (var entry in Directory.EnumerateFileSystemEntries(item.Path))
            {
                token.ThrowIfCancellationRequested();
                if (++entries > 50000) throw new IOException("文件过多，已停止比较。");
                pending.Push((entry, File.GetAttributes(entry)));
            }
        }
        return files;
    }

    private static bool SameContent(string original, string incoming, byte[] left, byte[] right, CancellationToken token)
    {
        using var a = File.Open(original, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var b = File.OpenRead(incoming);
        if (a.Length != b.Length) return false;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var count = a.ReadAtLeast(left, left.Length, throwOnEndOfStream: false);
            if (b.ReadAtLeast(right, right.Length, throwOnEndOfStream: false) != count ||
                !left.AsSpan(0, count).SequenceEqual(right.AsSpan(0, count))) return false;
            if (count < left.Length) return true;
        }
    }

    private static void CopyFile(string source, string target, CancellationToken cancellationToken)
    {
        using var input = File.OpenRead(source);
        using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var buffer = new byte[81920];
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) != 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            output.Write(buffer, 0, read);
        }
    }
}
