using ExusiAI.Plugin.ClassIsland;

namespace ExusiAI.ClassIsland.Tests;

public sealed class ImportMoveTests
{
    [Theory]
    [InlineData(5)]
    [InlineData(5, true)]
    [InlineData(32)]
    [InlineData(33)]
    public void TransientLocksRetryOnlyTheRename(int code, bool raw = false)
    {
        var attempts = 0;
        var delays = new List<int>();
        ClassIslandDataImporter.MoveWithRetry(() =>
        {
            if (++attempts < 3) throw new IOException("busy", raw ? code : unchecked((int)0x80070000) | code);
        }, delays.Add);
        Assert.Equal(3, attempts);
        Assert.Equal(new[] { 25, 50 }, delays);
    }

    [Fact]
    public void PersistentDenialIsBoundedAndPreservesOriginalError()
    {
        var denial = new UnauthorizedAccessException("Config");
        var delays = new List<int>();
        var error = Assert.Throws<UnauthorizedAccessException>(() =>
            ClassIslandDataImporter.MoveWithRetry(() => throw denial, delays.Add));
        Assert.Same(denial, error);
        Assert.Equal(1575, delays.Sum());
    }

    [Theory]
    [InlineData(2)]
    [InlineData(80)]
    [InlineData(183)]
    public void MissingSourceAndExistingDestinationFailImmediately(int code)
    {
        var error = new IOException("invalid move", unchecked((int)0x80070000) | code);
        Assert.Same(error, Assert.Throws<IOException>(() =>
            ClassIslandDataImporter.MoveWithRetry(() => throw error, _ => Assert.Fail("Unexpected retry"))));
    }

    [Fact]
    public void WindowsLockedFileCanMoveAfterRelease()
    {
        if (!OperatingSystem.IsWindows()) return;
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var source = Path.Combine(directory.FullName, "Settings.json");
            var target = Path.Combine(directory.FullName, "Backup.json");
            File.WriteAllText(source, "original");
            using var handle = File.Open(source, FileMode.Open, FileAccess.Read, FileShare.None);
            var released = false;
            ClassIslandDataImporter.MoveWithRetry(() => File.Move(source, target), _ =>
            {
                handle.Dispose();
                released = true;
            });
            Assert.True(released);
            Assert.False(File.Exists(source));
            Assert.Equal("original", File.ReadAllText(target));
        }
        finally { directory.Delete(true); }
    }
}
