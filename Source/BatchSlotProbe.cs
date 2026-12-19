namespace AffinityFlow;

internal enum PlannedSlotState { Present, Cleared, Changed }
internal readonly record struct PlannedSlot(PlannedSlotState State, int Count);

internal static class BatchSlotProbe
{
    internal static bool TryInspect(nint[] baseline, nint[] cells, StashItem item,
        Func<nint, nint?> readItem, Func<StashItem, int?> readStackCount, out PlannedSlot probe)
    {
        probe = default;
        if (cells.Length != baseline.Length || item.Cells.Length == 0 || item.Cells.Any(index => index < 0 || index >= cells.Length)) return false;
        var occupied = item.Cells.Select(index => cells[index]).Distinct().ToArray();
        PlannedSlotState state;
        int count = item.Count;
        if (occupied.Length == 1 && occupied[0] == 0)
        {
            state = PlannedSlotState.Cleared;
            // Check the original wrapper and unexpectedly occupied cells to distinguish a transfer from a moved item.
            nint originalWrapper = baseline[item.Cells[0]];
            foreach (nint wrapper in cells.Where((value, index) => value != 0 &&
                (value == originalWrapper || value != baseline[index])).Distinct())
            {
                nint? address = readItem(wrapper);
                if (address is null or 0) return false;
                if (address == item.Address) { state = PlannedSlotState.Changed; break; }
            }
        }
        else if (occupied.Length == 1 && occupied[0] != 0)
        {
            nint wrapper = occupied[0];
            nint? address = readItem(wrapper);
            if (address is null or 0) return false;
            state = address == item.Address && cells.Count(value => value == wrapper) == item.Cells.Length
                ? PlannedSlotState.Present : PlannedSlotState.Changed;
            if (state == PlannedSlotState.Present && item.Stackable)
            {
                if (readStackCount(item) is not int liveCount || liveCount <= 0) return false;
                count = liveCount;
            }
        }
        else state = PlannedSlotState.Changed;
        probe = new(state, count);
        return true;
    }
}
