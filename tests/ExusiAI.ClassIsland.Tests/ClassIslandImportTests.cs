using ExusiAI.Plugin.ClassIsland;

namespace ExusiAI.ClassIsland.Tests;

public sealed class ClassIslandImportTests
{
    [Fact]
    public async Task ExportedBackupCanBeAddedAndExplicitlyRestoredOnAnotherInstallation()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var source = Path.Combine(root.FullName, "first", "Data");
            var destination = Path.Combine(root.FullName, "second", "Data");
            var media = Path.Combine(root.FullName, "media");
            Directory.CreateDirectory(Path.Combine(source, "Profiles"));
            Directory.CreateDirectory(Path.Combine(source, "Config"));
            Directory.CreateDirectory(destination);
            File.WriteAllText(Path.Combine(source, "Settings.json"), "{\"SelectedProfile\":\"new\"}");
            File.WriteAllText(Path.Combine(source, "Profiles", "new.json"), "{}");
            File.WriteAllText(Path.Combine(source, "Config", "custom.json"), "{}");
            File.WriteAllText(Path.Combine(destination, "Settings.json"), "{\"SelectedProfile\":\"old\"}");

            var backup = await ClassIslandDataImporter.CreateBackupAsync(source, default);
            File.WriteAllText(Path.Combine(backup, "ExusiAIStartup.json"), "true");
            var exported = await ClassIslandDataImporter.ExportBackupAsync(backup, source, media, default);
            Assert.False(File.Exists(Path.Combine(exported, "ExusiAIStartup.json")));

            var added = await ClassIslandDataImporter.AddExternalBackupAsync(exported, destination, default);
            Assert.Equal(added, Assert.Single(ClassIslandDataImporter.ListBackups(destination)));
            Assert.Contains("old", File.ReadAllText(Path.Combine(destination, "Settings.json")));

            var undo = await ClassIslandDataImporter.ImportAsync(added, destination, () => { }, () => true);
            Assert.Contains("new", File.ReadAllText(Path.Combine(destination, "Settings.json")));
            Assert.Contains("old", File.ReadAllText(Path.Combine(undo, "Settings.json")));
            Assert.True(File.Exists(Path.Combine(destination, "Profiles", "new.json")));
            Assert.True(File.Exists(Path.Combine(destination, "Config", "custom.json")));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task ExportRefusesToOverwriteAnExistingCopyOrWriteInsideLocalData()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var data = Path.Combine(root.FullName, "Data");
            Directory.CreateDirectory(data);
            File.WriteAllText(Path.Combine(data, "Settings.json"), "{}");
            var backup = await ClassIslandDataImporter.CreateBackupAsync(data, default);
            var target = Path.Combine(root.FullName, "media");
            var exported = await ClassIslandDataImporter.ExportBackupAsync(backup, data, target, default);
            var marker = Path.Combine(exported, "keep.txt");
            File.WriteAllText(marker, "existing");

            await Assert.ThrowsAsync<IOException>(() => ClassIslandDataImporter.ExportBackupAsync(backup, data, target, default));
            await Assert.ThrowsAsync<ArgumentException>(() =>
                ClassIslandDataImporter.ExportBackupAsync(backup, data, Path.Combine(data, "Profiles"), default));
            await Assert.ThrowsAsync<ArgumentException>(() =>
                ClassIslandDataImporter.ExportBackupAsync(backup, data, Path.Combine(backup, "Config"), default));

            Assert.Equal("existing", File.ReadAllText(marker));
            Assert.Empty(Directory.GetDirectories(target, "ClassIsland-staging-*"));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task InvalidOrCancelledExternalBackupIsNotPublished()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var source = Path.Combine(root.FullName, "external");
            var data = Path.Combine(root.FullName, "Data");
            Directory.CreateDirectory(source);
            File.WriteAllText(Path.Combine(source, "Settings.json"), "[]");

            await Assert.ThrowsAsync<InvalidDataException>(() => ClassIslandDataImporter.AddExternalBackupAsync(source, data, default));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                ClassIslandDataImporter.AddExternalBackupAsync(source, data, new CancellationToken(true)));

            Assert.Empty(ClassIslandDataImporter.ListBackups(data));
            Assert.Empty(Directory.GetDirectories(root.FullName, "ClassIsland-staging-*"));
            Assert.False(Directory.Exists(data));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task ManualBackupRestoresSnapshotAndLeavesHostPreferencesAlone()
    {
        var root = Directory.CreateTempSubdirectory();
        var data = Path.Combine(root.FullName, "Data");
        try
        {
            Directory.CreateDirectory(Path.Combine(data, "Profiles"));
            File.WriteAllText(Path.Combine(data, "Settings.json"), "{}");
            var profile = Path.Combine(data, "Profiles", "lesson.json");
            File.WriteAllText(profile, "original");
            File.WriteAllText(Path.Combine(data, "ExusiAIStartup.json"), "true");
            var backup = await ClassIslandDataImporter.CreateBackupAsync(data, default);
            Assert.Contains(backup, ClassIslandDataImporter.ListBackups(data));
            Assert.False(File.Exists(Path.Combine(backup, "ExusiAIStartup.json")));
            File.WriteAllText(profile, "changed");
            var undo = await ClassIslandDataImporter.ImportAsync(backup, data, () => { }, () => true);
            Assert.Equal("original", File.ReadAllText(profile));
            Assert.Equal("changed", File.ReadAllText(Path.Combine(undo, "Profiles", "lesson.json")));
            File.WriteAllText(Path.Combine(data, "Settings.json"), "[]");
            await Assert.ThrowsAsync<InvalidDataException>(() => ClassIslandDataImporter.CreateBackupAsync(data, default));
            Assert.Equal(2, ClassIslandDataImporter.ListBackups(data).Count);
            Assert.Empty(Directory.GetDirectories(root.FullName, "ClassIsland-staging-*"));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task CancellationDuringAsyncStopLeavesDataUntouched()
    {
        var root = Path.Combine(Path.GetTempPath(), "classisland-async-cancel-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(root, "source");
        var destination = Path.Combine(root, "Data");
        using var cancellation = new CancellationTokenSource();
        try
        {
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(destination);
            File.WriteAllText(Path.Combine(source, "Settings.json"), "{\"Value\":2}");
            File.WriteAllText(Path.Combine(destination, "Settings.json"), "{\"Value\":1}");
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                ClassIslandDataImporter.ImportAsync(source, destination, async () =>
                {
                    await Task.Yield();
                    cancellation.Cancel();
                }, () => true, cancellation.Token));
            Assert.Contains("1", File.ReadAllText(Path.Combine(destination, "Settings.json")));
            Assert.Empty(Directory.EnumerateDirectories(root, "ClassIsland-*"));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ImportWaitsForAsyncSessionStopBeforeReplacingData()
    {
        var root = Path.Combine(Path.GetTempPath(), "classisland-async-import-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(root, "source");
        var destination = Path.Combine(root, "Data");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(destination);
            File.WriteAllText(Path.Combine(source, "Settings.json"), "{\"Value\":2}");
            File.WriteAllText(Path.Combine(destination, "Settings.json"), "{\"Value\":1}");
            var import = ClassIslandDataImporter.ImportAsync(source, destination, async () =>
            {
                entered.SetResult();
                await stopped.Task;
            }, () => stopped.Task.IsCompletedSuccessfully);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(import.IsCompleted);
            Assert.Contains("1", File.ReadAllText(Path.Combine(destination, "Settings.json")));
            stopped.SetResult();
            var backup = await import;
            Assert.Contains("2", File.ReadAllText(Path.Combine(destination, "Settings.json")));
            Assert.Contains("1", File.ReadAllText(Path.Combine(backup, "Settings.json")));
        }
        finally
        {
            stopped.TrySetResult();
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task ImportCopiesOriginalDataAndPreservesPreviousFilesInBackup()
    {
        var root = Path.Combine(Path.GetTempPath(), "classisland-test-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(root, "original");
        var destination = Path.Combine(root, "embedded");
        try
        {
            Directory.CreateDirectory(Path.Combine(source, "Profiles"));
            Directory.CreateDirectory(Path.Combine(source, "Config", "Themes", "custom"));
            File.WriteAllText(Path.Combine(source, "Settings.json"), "{\"SelectedProfile\":\"new\"}");
            File.WriteAllText(Path.Combine(source, "Profiles", "new.json"), "{}");
            File.WriteAllText(Path.Combine(source, "Config", "Themes", "custom", "theme.json"), "{}");
            Directory.CreateDirectory(destination);
            File.WriteAllText(Path.Combine(destination, "Settings.json"), "{\"SelectedProfile\":\"old\"}");
            var stopped = false;

            var backup = await ClassIslandDataImporter.ImportAsync(source, destination + Path.DirectorySeparatorChar,
                () => stopped = true, () => stopped);

            Assert.Contains(backup, ClassIslandDataImporter.ListBackups(destination));
            Assert.Contains(backup, ClassIslandDataImporter.ListBackups(destination + Path.DirectorySeparatorChar));
            Assert.True(stopped);
            Assert.Contains("new", File.ReadAllText(Path.Combine(destination, "Settings.json")));
            Assert.True(File.Exists(Path.Combine(destination, "Profiles", "new.json")));
            Assert.True(File.Exists(Path.Combine(destination, "Config", "Themes", "custom", "theme.json")));
            Assert.Contains("old", File.ReadAllText(Path.Combine(backup, "Settings.json")));
            Assert.Contains("new", File.ReadAllText(Path.Combine(source, "Settings.json")));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Profiles")]
    [InlineData("Config")]
    public async Task InvalidSourceDoesNotStopHostOrReplaceData(string? invalidDirectory)
    {
        var root = Path.Combine(Path.GetTempPath(), "classisland-test-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(root, "original");
        var destination = Path.Combine(root, "embedded");
        try
        {
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(destination);
            File.WriteAllText(Path.Combine(source, "Settings.json"), invalidDirectory is null ? "[]" : "{}");
            if (invalidDirectory is not null) File.WriteAllText(Path.Combine(source, invalidDirectory), "{}");
            File.WriteAllText(Path.Combine(destination, "Settings.json"), "{}");
            var stopped = false;

            await Assert.ThrowsAsync<InvalidDataException>(() => ClassIslandDataImporter.ImportAsync(
                source, destination, () => stopped = true, () => stopped));

            Assert.False(stopped);
            Assert.Equal("{}", File.ReadAllText(Path.Combine(destination, "Settings.json")));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task HostThatFailsToStopLeavesExistingDataUntouched()
    {
        var root = Path.Combine(Path.GetTempPath(), "classisland-test-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(root, "original");
        var destination = Path.Combine(root, "embedded");
        try
        {
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(destination);
            File.WriteAllText(Path.Combine(source, "Settings.json"), "{\"Value\":2}");
            File.WriteAllText(Path.Combine(destination, "Settings.json"), "{\"Value\":1}");
            var stopRequested = false;

            await Assert.ThrowsAsync<IOException>(() => ClassIslandDataImporter.ImportAsync(source,
                destination, () => stopRequested = true, () => false));

            Assert.True(stopRequested);
            Assert.Contains("1", File.ReadAllText(Path.Combine(destination, "Settings.json")));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
    [Fact]
    public async Task RestoreCreatesUndoBackupAndPreservesHostPreferences()
    {
        var root = Path.Combine(Path.GetTempPath(), "classisland-restore-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(root, "source");
        var destination = Path.Combine(root, "Data");
        try
        {
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(destination);
            File.WriteAllText(Path.Combine(source, "Settings.json"), "{\"Value\":2}");
            File.WriteAllText(Path.Combine(destination, "Settings.json"), "{\"Value\":1}");
            File.WriteAllText(Path.Combine(destination, "ExusiAIStartup.json"), "true");
            var backup = await ClassIslandDataImporter.ImportAsync(source, destination, () => { }, () => true);
            Assert.Contains(backup, ClassIslandDataImporter.ListBackups(destination));
            var undo = await ClassIslandDataImporter.ImportAsync(backup, destination, () => { }, () => true);
            Assert.Contains("1", File.ReadAllText(Path.Combine(destination, "Settings.json")));
            Assert.Contains("2", File.ReadAllText(Path.Combine(undo, "Settings.json")));
            Assert.Contains("1", File.ReadAllText(Path.Combine(backup, "Settings.json")));
            Assert.Equal("true", File.ReadAllText(Path.Combine(destination, "ExusiAIStartup.json")));
            Assert.Equal(2, ClassIslandDataImporter.ListBackups(destination).Count);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task CancellationAfterStopPreservesDataAndCleansStaging()
    {
        var root = Path.Combine(Path.GetTempPath(), "classisland-cancel-import-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(root, "source");
        var destination = Path.Combine(root, "Data");
        using var cancellation = new CancellationTokenSource();
        try
        {
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(destination);
            File.WriteAllText(Path.Combine(source, "Settings.json"), "{\"Value\":2}");
            File.WriteAllText(Path.Combine(destination, "Settings.json"), "{\"Value\":1}");
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ClassIslandDataImporter.ImportAsync(
                source, destination, cancellation.Cancel, () => true, cancellation.Token));
            Assert.Contains("1", File.ReadAllText(Path.Combine(destination, "Settings.json")));
            Assert.Empty(Directory.EnumerateDirectories(root, "ClassIsland-*"));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
