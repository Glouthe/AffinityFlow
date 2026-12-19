using System.Drawing;

namespace AffinityFlow;

internal readonly record struct TabLabel(nint Address, string Name, Rectangle Bounds)
{
    internal Point Center => new(Bounds.Left + Bounds.Width / 2, Bounds.Top + Bounds.Height / 2);
}

internal static class TabDiscovery
{
    internal static bool TryMapVisibleRows(IReadOnlyList<TabLabel> labels, int count, bool vertical, float scale, out StashTab[] tabs)
    {
        tabs = [];
        if (count < 1 || labels.Count < count) return false;
        string[]? result = null;
        foreach (var anchor in labels)
        {
            var aligned = labels.Where(label => Aligned(anchor, label, vertical, scale))
                .OrderBy(label => Axis(label, vertical)).ToArray();
            var rows = new List<TabLabel>();
            bool ambiguous = false;
            foreach (var label in aligned)
            {
                if (rows.Count > 0 && Math.Abs(Axis(rows[^1], vertical) - Axis(label, vertical)) < 6 * scale)
                {
                    if (!rows[^1].Name.Equals(label.Name, StringComparison.OrdinalIgnoreCase)) { ambiguous = true; break; }
                    if (label.Bounds.Width * label.Bounds.Height < rows[^1].Bounds.Width * rows[^1].Bounds.Height) rows[^1] = label;
                }
                else rows.Add(label);
            }
            if (ambiguous) continue;
            var groups = new List<List<TabLabel>>();
            foreach (var row in rows)
            {
                if (groups.Count == 0 || (vertical && row.Center.Y - groups[^1][^1].Center.Y > 55 * scale)) groups.Add([]);
                groups[^1].Add(row);
            }
            foreach (var group in groups.Where(group => group.Count == count && Ordered(group, vertical, scale)))
            {
                var names = group.Select(row => row.Name).ToArray();
                if (result != null && !result.SequenceEqual(names, StringComparer.OrdinalIgnoreCase)) return false;
                result = names;
            }
        }
        if (result == null) return false;
        tabs = result.Select((name, index) => new StashTab(name, index)).ToArray();
        return true;
    }

    internal static bool Aligned(TabLabel first, TabLabel second, bool vertical, float scale) => vertical
        ? Math.Abs(first.Bounds.Left - second.Bounds.Left) <= 16 * scale && Math.Abs(first.Bounds.Height - second.Bounds.Height) <= 9 * scale
        : Math.Abs(first.Center.Y - second.Center.Y) <= 8 * scale && Math.Abs(first.Bounds.Height - second.Bounds.Height) <= 9 * scale;

    internal static bool Ordered(IReadOnlyList<TabLabel> labels, bool vertical, float scale)
    {
        for (int i = 1; i < labels.Count; i++)
        {
            if (!Aligned(labels[0], labels[i], vertical, scale) || Axis(labels[i], vertical) - Axis(labels[i - 1], vertical) < 8 * scale) return false;
            if (vertical && labels[i].Center.Y - labels[i - 1].Center.Y > 55 * scale) return false;
            if (!vertical && labels[i].Bounds.Left < labels[i - 1].Bounds.Right - 2 * scale) return false;
        }
        return true;
    }

    private static int Axis(TabLabel label, bool vertical) => vertical ? label.Center.Y : label.Center.X;
}
