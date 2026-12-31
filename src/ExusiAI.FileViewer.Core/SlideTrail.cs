namespace ExusiAI.FileViewer.Core;

public static class SlideTrail
{
    public static int Record(List<int> trail, int index, int page, int? destination = null)
    {
        if (destination is int target && target >= 0 && target < trail.Count && trail[target] == page)
            return target;
        if (index >= 0 && trail[index] == page) return index;
        trail.RemoveRange(index + 1, trail.Count - index - 1);
        trail.Add(page);
        if (trail.Count > 100) trail.RemoveAt(0);
        return trail.Count - 1;
    }
}
