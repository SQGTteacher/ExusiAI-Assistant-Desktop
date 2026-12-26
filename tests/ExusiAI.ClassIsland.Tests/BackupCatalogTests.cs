using ExusiAI.Plugin.ClassIsland;

namespace ExusiAI.ClassIsland.Tests;

public sealed class BackupCatalogTests
{
    private const string Stamp = "20261226-010203-0123456789abcdef0123456789abcdef";

    [Theory]
    [InlineData("backup-", "手动备份")]
    [InlineData("backup-imported-", "外部备份")]
    [InlineData("before-import-", "全部替换前")]
    public void FiltersGeneratedNamesWithoutDependingOnDirectoryTimestamps(string prefix, string label)
    {
        var path = Path.Combine("root", "ClassIsland-" + prefix + Stamp);
        var entry = BackupEntry.Parse(path);
        Assert.Equal(label, entry.Label);
        Assert.Equal(ImportParts.None, entry.PreviousParts);
        Assert.Contains("2026-12-26 01:02:03", entry.Display);
        Assert.True(entry.Matches(null, " 2026-12 "));
        Assert.True(entry.Matches(entry.Kind, "0123456789ABCDEF"));
        Assert.True(entry.Matches(null, label));
        Assert.False(entry.Matches(BackupKind.Partial, ""));
        Assert.False(entry.Matches(null, "root"));
        Assert.Equal(path, entry.FullName);
    }

    [Theory]
    [InlineData(1, "设置")]
    [InlineData(2, "课表")]
    [InlineData(3, "设置、课表")]
    [InlineData(4, "组件配置")]
    [InlineData(5, "设置、组件配置")]
    [InlineData(6, "课表、组件配置")]
    public void RecognizesOnlySelectedCategories(int mask, string scope)
    {
        var entry = BackupEntry.Parse($"ClassIsland-before-import-partial-{mask}-{Stamp}");
        Assert.Equal((ImportParts)mask, entry.PreviousParts);
        Assert.Equal(scope, entry.Scope);
        Assert.True(entry.Matches(BackupKind.Partial, scope));
        Assert.False(entry.Matches(BackupKind.BeforeImport, scope));
    }

    [Theory]
    [InlineData("partial-0-" + Stamp)]
    [InlineData("partial-7-" + Stamp)]
    [InlineData("partial-2-old")]
    [InlineData("partial-2-20260230-010203-0123456789abcdef0123456789abcdef")]
    [InlineData("partial-2-20260228-010203-0123456789abcdef0123456789abcdez")]
    [InlineData("renamed")]
    public void KeepsUnrecognizedNamesWithoutSuggestingScope(string suffix)
    {
        var name = "ClassIsland-before-import-" + suffix;
        var entry = BackupEntry.Parse(name);
        Assert.True(entry.Matches(BackupKind.Legacy, suffix));
        Assert.Equal(name, entry.Display);
        Assert.Equal(ImportParts.None, entry.PreviousParts);
    }

    [Fact]
    public async Task ReadsScopeFromAnActualUndoBackup()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var live = root.CreateSubdirectory("data").FullName;
            var source = root.CreateSubdirectory("source").FullName;
            foreach (var folder in new[] { live, source })
            {
                File.WriteAllText(Path.Combine(folder, "Settings.json"), "{}");
                Directory.CreateDirectory(Path.Combine(folder, "Profiles"));
            }
            var undo = await ClassIslandDataImporter.ImportAsync(source, live,
                () => Task.CompletedTask, () => true, parts: ImportParts.Profiles);
            var entry = BackupEntry.Parse(Assert.Single(ClassIslandDataImporter.ListBackups(live)));
            Assert.Equal(undo, entry.FullName);
            Assert.Equal(ImportParts.Profiles, entry.PreviousParts);
            Assert.True(entry.Matches(BackupKind.Partial, "课表"));
        }
        finally { root.Delete(true); }
    }
}
