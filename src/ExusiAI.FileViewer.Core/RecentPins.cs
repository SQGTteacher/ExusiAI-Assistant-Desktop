namespace ExusiAI.FileViewer.Core;

public static class RecentPins
{
    public static T[] Change<T>(IEnumerable<T> entries, string path, bool pinned,
        Func<T, string> getPath, Func<T, bool> isPinned, Func<T, bool, T> update)
    {
        var items = entries.ToArray();
        var index = Array.FindIndex(items, item => string.Equals(getPath(item), path, StringComparison.OrdinalIgnoreCase));
        if (index < 0) throw new InvalidOperationException("该文件已不在最近记录中。");
        if (pinned && !isPinned(items[index]) && items.Count(isPinned) >= 6)
            throw new InvalidOperationException("最多置顶 6 个文件，请先取消其他置顶。");
        items[index] = update(items[index], pinned);
        return items.OrderByDescending(isPinned).ToArray();
    }
}
