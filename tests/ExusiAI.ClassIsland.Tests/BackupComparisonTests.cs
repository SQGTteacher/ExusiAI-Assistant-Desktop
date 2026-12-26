using ExusiAI.Plugin.ClassIsland;

namespace ExusiAI.ClassIsland.Tests;

public sealed class BackupComparisonTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    private string Live => Path.Combine(root.FullName, "Live");
    private string Source => Path.Combine(root.FullName, "Source");

    private static string Write(string folder, string path, string text)
    {
        var file = Path.Combine(folder, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
        return file;
    }

    private async Task<string> Preview(ImportParts parts = ImportParts.All)
    {
        string? summary = null;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ClassIslandDataImporter.ImportAsync(Source, Live, () => throw new InvalidOperationException(),
                () => false, confirm: text =>
                {
                    summary = text;
                    return Task.FromResult(false);
                }, parts: parts));
        Assert.Empty(root.GetDirectories("ClassIsland-import-*"));
        return Assert.IsType<string>(summary);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(32767)]
    [InlineData(32768)]
    [InlineData(65536)]
    public async Task CountsNestedPathsAndSameLengthChanges(int prefix)
    {
        var content = new string('x', prefix);
        foreach (var folder in new[] { Live, Source })
        {
            Write(folder, "Settings.json", "{}");
            Write(folder, "Profiles/a/data", content);
            Write(folder, "Profiles/b/data", content + (folder == Live ? "a" : "b"));
        }
        Write(Source, "Profiles/new", "1");
        var old = Write(Live, "Profiles/old", "1");
        var summary = await Preview(ImportParts.Profiles);
        Assert.Contains("Profiles：新增 1，修改 1，删除 1，相同 1", summary);
        Assert.DoesNotContain("Settings.json：新增", summary);
        Assert.DoesNotContain("Config：新增", summary);
        Assert.True(File.Exists(old));
    }

    [Fact]
    public async Task MissingAndEmptyFoldersCountAllDeletions()
    {
        Write(Source, "Settings.json", "{}");
        Directory.CreateDirectory(Path.Combine(Source, "Profiles"));
        Write(Live, "Profiles/lesson", "");
        Write(Live, "Config/a/b", "x");
        Write(Live, "Config/c", "y");
        var summary = await Preview();
        Assert.Contains("Profiles：新增 0，修改 0，删除 1", summary);
        Assert.Contains("Config：新增 0，修改 0，删除 2", summary);
    }

    [Fact]
    public async Task InspectionComparesAgainstCurrentDiskState()
    {
        Write(Live, "Settings.json", "{\"x\":1}");
        var backup = await ClassIslandDataImporter.CreateBackupAsync(Live, default);
        Write(Live, "Settings.json", "{\"x\":2}");
        Write(Live, "Config/new", "new");
        var summary = await ClassIslandDataImporter.InspectBackupAsync(backup, Live, default);
        Assert.Contains("Settings.json：新增 0，修改 1", summary);
        Assert.Contains("Config：新增 0，修改 0，删除 1", summary);
    }

    [Fact]
    public async Task ExclusiveLockDoesNotProduceMisleadingCounts()
    {
        Write(Source, "Settings.json", "{}");
        var path = Write(Live, "Settings.json", "{}");
        using var locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Contains("Settings.json：无法完整比较", await Preview());
    }

    [Fact]
    public async Task FirstImportPreviewLeavesDestinationAbsent()
    {
        Write(Source, "Settings.json", "{}");
        Assert.Contains("Settings.json：新增 1", await Preview());
        Assert.False(Directory.Exists(Live));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LiveLinksWarnButIncomingLinksAreRejected(bool liveLink)
    {
        Write(Source, "Settings.json", "{}");
        Write(Live, "Settings.json", "{}");
        var backup = await ClassIslandDataImporter.CreateBackupAsync(Live, default);
        var target = root.CreateSubdirectory("Outside");
        var link = Path.Combine(liveLink ? Live : Source, "Profiles");
        try { Directory.CreateSymbolicLink(link, target.FullName); }
        catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows()) { return; }
        catch (IOException e) when (OperatingSystem.IsWindows() && (e.HResult & 0xffff) == 1314) { return; }

        if (liveLink)
        {
            Assert.Contains("Profiles：无法完整比较", await Preview());
            var summary = await ClassIslandDataImporter.InspectBackupAsync(backup, Live, default);
            Assert.Contains("Profiles：无法完整比较", summary);
            Assert.Contains("Settings.json：新增 0，修改 0，删除 0，相同 1", summary);
        }
        else
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => ClassIslandDataImporter.ImportAsync(Source, Live,
                () => throw new InvalidOperationException(), () => false, confirm: _ => throw new InvalidOperationException()));
        }
    }

    public void Dispose() => root.Delete(true);
}
