namespace ExusiAI.FileViewer.Core;

public static class RecentHistory
{
    public static T[] Without<T>(IEnumerable<T> entries, Func<T, string> getPath, string path) =>
        entries.Where(entry => !string.Equals(getPath(entry), path, StringComparison.OrdinalIgnoreCase)).ToArray();
}
