namespace CjkPopupFontFix;

// Iterative preflight check: native Font.SetFallbacks misses some cycles that
// pass through FontVariation.BaseFont. No native shaping/RID access here.
internal static class FontGraphGuard
{
    internal static bool IsSafe<T>(
        T root, ulong forbidden, Func<T, ulong> getId, Func<T, IEnumerable<T>> dependencies)
        where T : class
    {
        const int Limit = 512;
        var inPath = new HashSet<ulong>();
        var complete = new HashSet<ulong>();
        var pending = new Stack<(T Node, bool Exit)>();
        pending.Push((root, false));
        while (pending.TryPop(out var item))
        {
            ulong id = getId(item.Node);
            if (id == 0 || id == forbidden)
                return false;
            if (item.Exit)
            {
                inPath.Remove(id);
                complete.Add(id);
                continue;
            }
            if (complete.Contains(id))
                continue;
            if (!inPath.Add(id) || inPath.Count + complete.Count > Limit)
                return false;
            pending.Push((item.Node, true));
            foreach (var child in dependencies(item.Node))
            {
                if (child is not null)
                    pending.Push((child, false));
                // Guard also against pathological breadth/duplicate entries.
                if (pending.Count > Limit * 4)
                    return false;
            }
        }
        return true;
    }
}
