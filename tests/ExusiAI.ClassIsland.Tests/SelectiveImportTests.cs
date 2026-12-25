using ExusiAI.Plugin.ClassIsland;

namespace ExusiAI.ClassIsland.Tests;

public sealed class SelectiveImportTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    private string Data => Path.Combine(root.FullName, "Data");
    private string Source => Path.Combine(root.FullName, "Source");
    private string Pending => Path.Combine(Data, ClassIslandDataImporter.ImportTransactionDirectoryName);

    public SelectiveImportTests()
    {
        WriteSnapshot(Data, "old");
        WriteSnapshot(Source, "new");
    }

    private static void WriteSnapshot(string directory, string value)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "Settings.json"), Settings(value));
        foreach (var folder in new[] { "Profiles", "Config" })
        {
            var nested = Directory.CreateDirectory(Path.Combine(directory, folder, "nested"));
            File.WriteAllText(Path.Combine(nested.FullName, "value.txt"), value);
        }
    }

    private static string Settings(string value) => "{\"key\":\"" + value + "\"}";

    private static void CheckSnapshot(string directory, string settings, string profiles, string config)
    {
        Assert.Equal(Settings(settings), File.ReadAllText(Path.Combine(directory, "Settings.json")));
        Assert.Equal(profiles, File.ReadAllText(Path.Combine(directory, "Profiles", "nested", "value.txt")));
        Assert.Equal(config, File.ReadAllText(Path.Combine(directory, "Config", "nested", "value.txt")));
    }

    [Theory]
    [InlineData(1, "new", "flushed", "flushed")]
    [InlineData(2, "flushed", "new", "flushed")]
    [InlineData(3, "new", "new", "flushed")]
    [InlineData(4, "flushed", "flushed", "new")]
    [InlineData(5, "new", "flushed", "new")]
    [InlineData(6, "flushed", "new", "new")]
    public async Task SelectiveReplacementCanBeUndoneInFull(int mask, string settings, string profiles, string config)
    {
        var parts = (ImportParts)mask;
        var stopped = false;
        var undo = await ClassIslandDataImporter.ImportAsync(Source, Data, () =>
        {
            WriteSnapshot(Data, "flushed");
            stopped = true;
            return Task.CompletedTask;
        }, () => stopped, confirm: preview =>
        {
            Assert.False(stopped);
            Assert.Equal(settings != "new", preview.Contains("Settings.json：保留当前数据"));
            Assert.Equal(profiles != "new", preview.Contains("Profiles：保留当前数据"));
            Assert.Equal(config != "new", preview.Contains("Config：保留当前数据"));
            Assert.Equal(settings != profiles, preview.Contains("重新选择课表"));
            return Task.FromResult(true);
        }, parts: parts);

        CheckSnapshot(Data, settings, profiles, config);
        Assert.Equal(undo, Assert.Single(ClassIslandDataImporter.ListBackups(Data)));
        CheckSnapshot(undo, "flushed", "flushed", "flushed");
        await ClassIslandDataImporter.ImportAsync(undo, Data, () => { }, () => true);
        CheckSnapshot(Data, "flushed", "flushed", "flushed");
        CheckSnapshot(Source, "new", "new", "new");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    [InlineData(10)]
    public async Task InvalidScopeDoesNotSuspend(int mask)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => ClassIslandDataImporter.ImportAsync(Source, Data,
            () => Task.FromException(new InvalidOperationException()), () => false, parts: (ImportParts)mask));
        CheckSnapshot(Data, "old", "old", "old");
    }

    [Fact]
    public async Task MissingSelectedFolderFailsBeforePromptButUnselectedDataIsIgnored()
    {
        Directory.Delete(Path.Combine(Source, "Config"), true);
        File.WriteAllText(Path.Combine(Source, "Settings.json"), "not json");
        var stopped = false;
        Task Stop() { stopped = true; return Task.CompletedTask; }
        await Assert.ThrowsAsync<InvalidDataException>(() => ClassIslandDataImporter.ImportAsync(Source, Data,
            Stop, () => stopped, confirm: _ => throw new InvalidOperationException(), parts: ImportParts.Config));
        Assert.False(stopped);
        Assert.Empty(ClassIslandDataImporter.ListBackups(Data));
        await ClassIslandDataImporter.ImportAsync(Source, Data, Stop, () => stopped, parts: ImportParts.Profiles);
        CheckSnapshot(Data, "old", "new", "old");
    }

    [Fact]
    public async Task UnusableUndoSnapshotAbortsBeforeAnyReplacement()
    {
        File.WriteAllText(Path.Combine(Data, "Settings.json"), "[]");
        await Assert.ThrowsAsync<InvalidDataException>(() => ClassIslandDataImporter.ImportAsync(Source, Data,
            () => Task.CompletedTask, () => true, parts: ImportParts.Settings));
        Assert.Equal("[]", File.ReadAllText(Path.Combine(Data, "Settings.json")));
        Assert.Empty(ClassIslandDataImporter.ListBackups(Data));
        Assert.False(Directory.Exists(Pending));
        Assert.Empty(root.GetDirectories("ClassIsland-import-*"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecoveryNeverReplacesLiveUnselectedFilesWithBackupCopies(bool applying)
    {
        var previous = Path.Combine(Pending, "ClassIsland-before-import-partial-2-test");
        WriteSnapshot(previous, "copy");
        Directory.Delete(Path.Combine(previous, "Profiles"), true);
        Directory.Move(Path.Combine(Data, "Profiles"), Path.Combine(previous, "Profiles"));
        Directory.CreateDirectory(Path.Combine(Pending, "Incoming"));
        if (applying)
        {
            Directory.CreateDirectory(Path.Combine(Pending, "Applying"));
            Directory.Move(Path.Combine(Source, "Profiles"), Path.Combine(Data, "Profiles"));
        }
        Assert.True(ClassIslandDataImporter.RecoverInterruptedImport(Data));
        Assert.False(ClassIslandDataImporter.RecoverInterruptedImport(Data));
        CheckSnapshot(Data, "old", "old", "old");
        Assert.False(Directory.Exists(Pending));
    }

    [Fact]
    public void UnknownPartialScopePreservesRecoveryFiles()
    {
        var previous = Path.Combine(Pending, "ClassIsland-before-import-partial-9-test");
        WriteSnapshot(previous, "copy");
        Directory.CreateDirectory(Path.Combine(Pending, "Incoming"));
        Directory.CreateDirectory(Path.Combine(Pending, "Applying"));
        Assert.Throws<InvalidDataException>(() => ClassIslandDataImporter.RecoverInterruptedImport(Data));
        CheckSnapshot(Data, "old", "old", "old");
        CheckSnapshot(previous, "copy", "copy", "copy");
    }

    [Fact]
    public async Task FullUndoRemovesNewlyIntroducedFolder()
    {
        Directory.Delete(Path.Combine(Data, "Profiles"), true);
        var backup = await ClassIslandDataImporter.ImportAsync(Source, Data, () => Task.CompletedTask,
            () => true, parts: ImportParts.Profiles);
        CheckSnapshot(Data, "old", "new", "old");
        Assert.False(Directory.Exists(Path.Combine(backup, "Profiles")));
        await ClassIslandDataImporter.ImportAsync(backup, Data, () => { }, () => true);
        Assert.False(Directory.Exists(Path.Combine(Data, "Profiles")));
        Assert.Equal(Settings("old"), File.ReadAllText(Path.Combine(Data, "Settings.json")));
    }

    [Fact]
    public void RetryingInterruptedRollbackRestoresOnlyRemainingSelectedItems()
    {
        var previous = Path.Combine(Pending, "ClassIsland-before-import-partial-3-test");
        WriteSnapshot(previous, "old");
        File.WriteAllText(Path.Combine(previous, "Config", "nested", "value.txt"), "copy");
        File.Delete(Path.Combine(Data, "Settings.json"));
        // The live Profiles folder conflicts with the original until the obstruction is cleared.
        Assert.ThrowsAny<IOException>(() => ClassIslandDataImporter.RecoverInterruptedImport(Data));
        Assert.False(File.Exists(Path.Combine(previous, "Settings.json")));
        File.WriteAllText(Path.Combine(Data, "Settings.json"), Settings("restored"));
        Directory.Delete(Path.Combine(Data, "Profiles"), true);
        Assert.True(ClassIslandDataImporter.RecoverInterruptedImport(Data));
        CheckSnapshot(Data, "restored", "old", "old");
    }

    public void Dispose() => root.Delete(true);
}
