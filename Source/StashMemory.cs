using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using GameHelper;
using GameHelper.Plugin;
using GameHelper.RemoteEnums;
using GameHelper.RemoteObjects.Components;
using GameHelper.RemoteObjects.States.InGameStateObjects;
using GameHelper.RemoteObjects.UiElement;
using GameOffsets.Natives;
using GameOffsets.Objects.States.InGameState;
using GameOffsets.Objects.UiElement;

namespace AffinityFlow;

internal sealed class StashMemory
{
    private const BindingFlags Internal = BindingFlags.Instance | BindingFlags.NonPublic;
    private const int ItemPointerOffset = 0x4E0;
    private static readonly int[][] TabContentPaths = [[2, 0, 0, 0, 1, 1], [2, 0, 0, 0, 0, 1, 1]];
    private static readonly PropertyInfo HandleProperty = typeof(GameProcess).GetProperty("Handle", Internal)!;
    private static readonly ConstructorInfo ItemConstructor = typeof(Item).GetConstructor(Internal, null, [typeof(nint)], null)!;
    private delegate bool ReadValue<T>(nint address, out T value) where T : unmanaged;

    private object? handle;
    private MethodInfo? readMethod;
    private MethodInfo? vectorMethod;
    private Func<StdWString, string>? readString;
    private readonly Dictionary<Type, Delegate> readers = [];
    private readonly Dictionary<Type, Delegate> vectors = [];

    internal readonly record struct Frame(nint Window, Rectangle Client, nint Area, nint Left, nint Right, nint Server, nint Root);
    internal readonly record struct Inventories(nint Main, nint Cursor, nint Stash);
    internal readonly record struct Slot(nint Element, Point Point);
    internal readonly record struct StashMarker(nint Element, bool MatchedByContents);
    internal sealed record Grid(int Columns, int Rows, Dictionary<nint, int[]> Items);
    internal readonly record struct TabHeader(string Name, Rectangle Bounds)
    {
        internal Point Center => new(Bounds.Left + Bounds.Width / 2, Bounds.Top + Bounds.Height / 2);
    }

    internal bool TryReadFrame(out Frame frame, out string reason)
    {
        frame = default;
        reason = "Open the personal stash and inventory in PoE2.";
        if (Core.States.GameCurrentState != GameStateTypes.InGameState || !Core.Process.Foreground)
        {
            return false;
        }
        if (Core.GHSettings.EnableControllerMode)
        {
            reason = "Use PoE2's keyboard and mouse mode.";
            return false;
        }
        if (Core.IsSettingsMenuOpen)
        {
            reason = "Close GameHelper settings before using AffinityFlow.";
            return false;
        }

        var game = Core.States.InGameStateObject;
        var ui = game.GameUi;
        nint window = ClientInput.Foreground(Core.Process.Pid);
        Rectangle client = Core.Process.WindowArea;
        if (window == 0 || client.Width <= 0 || client.Height <= 0 || ui.Address == 0
            || ui.CurrencyExchangePanel.IsVisible || ui.WorldMapPanel.IsVisible
            || !ui.LeftPanel.IsVisible || !ui.RightPanel.IsVisible
            || !PluginUiElementReflection.TryGetAbsoluteRect(ui.LeftPanel.Address, out _, out _)
            || !PluginUiElementReflection.TryGetAbsoluteRect(ui.RightPanel.Address, out _, out _))
        {
            return false;
        }
        nint server = game.CurrentAreaInstance.ServerDataObject.Address;
        nint area = game.CurrentAreaInstance.Address;
        if (server == 0 || area == 0 || !BindHandle())
        {
            reason = "GameHelper's inventory data is unavailable.";
            return false;
        }
        frame = new(window, client, area, ui.LeftPanel.Address, ui.RightPanel.Address, server, ui.Address);
        reason = "";
        return true;
    }

    internal bool TryGetInventories(Frame frame, out Inventories inventories)
    {
        inventories = default;
        if (!TryRead(frame.Server, out ServerDataOffsets server))
        {
            return false;
        }
        nint[] players = ReadVector<nint>(server.PlayerServerDataPtr, 4);
        if (players.Length != 1 || !TryRead(players[0], out ServerDataStructure player))
        {
            return false;
        }

        nint main = 0, cursor = 0, stash = 0;
        foreach (InventoryArrayStruct entry in ReadVector<InventoryArrayStruct>(player.PlayerInventories, 512))
        {
            switch ((InventoryName)entry.InventoryId)
            {
                case InventoryName.MainInventory1: main = entry.InventoryPtr0; break;
                case InventoryName.Cursor1: cursor = entry.InventoryPtr0; break;
                case InventoryName.StashInventoryId: stash = entry.InventoryPtr0; break;
            }
        }
        if (main == 0 || cursor == 0 || main == cursor)
        {
            return false;
        }
        inventories = new(main, cursor, stash);
        return true;
    }

    internal bool IsCursorEmpty(nint inventory)
    {
        if (!TryRead(inventory, out InventoryStruct cursor))
        {
            return false;
        }
        if (cursor.ItemList.First == cursor.ItemList.Last)
        {
            return true;
        }
        nint[] cells = ReadVector<nint>(cursor.ItemList, 16);
        return cells.Length != 0 && cells.All(cell => cell == 0);
    }

    internal bool TryReadGrid(nint address, out Grid grid)
    {
        grid = null!;
        if (!TryRead(address, out InventoryStruct inventory))
        {
            return false;
        }
        int columns = inventory.TotalBoxes.X;
        int rows = inventory.TotalBoxes.Y;
        if (columns is < 1 or > 32 || rows is < 1 or > 32)
        {
            return false;
        }
        nint[] cells = ReadVector<nint>(inventory.ItemList, columns * rows);
        if (cells.Length != columns * rows)
        {
            return false;
        }

        var itemPointers = new Dictionary<nint, nint>();
        var footprints = new Dictionary<nint, List<int>>();
        for (int index = 0; index < cells.Length; index++)
        {
            nint wrapper = cells[index];
            if (wrapper == 0)
            {
                continue;
            }
            if (!itemPointers.TryGetValue(wrapper, out nint item))
            {
                if (!TryRead(wrapper, out InventoryItemStruct entry) || entry.Item == 0)
                {
                    return false;
                }
                itemPointers.Add(wrapper, item = entry.Item);
                if (!footprints.TryAdd(item, []))
                {
                    return false;
                }
            }
            footprints[item].Add(index);
        }
        if (!TryRead(address, out InventoryStruct confirmation)
            || confirmation.ServerRequestCounter != inventory.ServerRequestCounter
            || confirmation.ItemList.First != inventory.ItemList.First || confirmation.ItemList.Last != inventory.ItemList.Last)
        {
            return false;
        }
        grid = new(columns, rows, footprints.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray()));
        return true;
    }

    internal static StashItem? Describe(nint address, int[] cells)
    {
        if (!PluginUiElementReflection.TryValidateItemAddress(address, out string path, out _)
            || ItemConstructor.Invoke([address]) is not Item item || !item.IsValid || item.Path != path)
        {
            return null;
        }
        string name = item.TryGetComponent<Base>(out var itemBase) ? itemBase.BaseItemName : "";
        if (string.IsNullOrWhiteSpace(name))
        {
            name = path[(path.LastIndexOf('/') + 1)..];
        }
        var rarity = item.TryGetComponent<Mods>(out var mods) ? mods.Rarity : Rarity.Normal;
        bool stackable = item.TryGetComponent<Stack>(out var stack) && stack.MaxStack > 1;
        int count = stackable ? stack!.Count : 1;
        return count > 0 ? new(address, name, path, rarity, count, stackable, cells) : null;
    }

    internal bool TryFindStash(Frame frame, nint inventory, out StashMarker marker)
    {
        marker = default;
        nint namedMarker = 0;
        foreach (var (address, ui) in VisibleTree(frame.Left, 700))
        {
            string id = ReadId(ui);
            string title = UiElementBase.ReadLabelText(address).Trim();
            if (IsForeignPanel(id, title))
            {
                return false;
            }
            if (namedMarker == 0 && IsPersonalStash(id, title))
            {
                namedMarker = address;
            }
        }
        if (namedMarker != 0)
        {
            marker = new(namedMarker, false);
            return true;
        }
        if (inventory != 0 && TryReadGrid(inventory, out var grid) && grid.Items.Count != 0)
        {
            var displayed = VisibleSlots(frame.Left, frame, grid.Items);
            if (displayed.Count != 0)
            {
                marker = new(frame.Left, true);
                return true;
            }
        }
        return false;
    }

    internal bool IsStashStillOpen(Frame frame, nint inventory, StashMarker marker)
    {
        if (marker.MatchedByContents)
        {
            // Transfers must not continue if the corroborating stash contents disappeared.
            return TryFindStash(frame, inventory, out _);
        }
        return TryReadUi(marker.Element, out var ui)
            && PluginUiElementReflection.TryGetAbsoluteRect(marker.Element, out _, out _)
            && IsPersonalStash(ReadId(ui), UiElementBase.ReadLabelText(marker.Element).Trim());
    }

    internal int ActiveTabIndex(Frame frame)
    {
        int active = -1;
        foreach (int[] path in TabContentPaths)
        {
            nint container = frame.Left;
            foreach (int index in path)
            {
                if (!TryReadUi(container, out var node)) { container = 0; break; }
                nint[] children = ReadVector<nint>(node.ChildrensPtr, 512);
                if (index >= children.Length) { container = 0; break; }
                container = children[index];
            }
            if (container == 0 || !TryReadUi(container, out var tabsNode)) continue;
            nint[] tabs = ReadVector<nint>(tabsNode.ChildrensPtr, 512);
            int found = -1;
            for (int i = 0; i < tabs.Length; i++)
            {
                if (!TryReadUi(tabs[i], out var tab)) continue;
                nint[] content = ReadVector<nint>(tab.ChildrensPtr, 512);
                if (content.Length == 0 || !PluginUiElementReflection.TryGetAbsoluteRect(content[0], out _, out var size)
                    || size.X < 48 || size.Y < 48) continue;
                if (found >= 0) { found = -1; break; }
                found = i;
            }
            if (found < 0) continue;
            if (active >= 0 && active != found) return -1;
            active = found;
        }
        return active;
    }

    internal bool TryFindTabHeader(Frame frame, string? name, Point? hovered, out TabHeader header)
    {
        header = default;
        if (!PluginUiElementReflection.TryGetAbsoluteRect(frame.Left, out var panel, out var panelSize)) return false;
        float headerBottom = panel.Y + Math.Min(panelSize.Y * .26f, frame.Client.Height * .18f);
        float panelRight = panel.X + panelSize.X;
        float uiScale = Math.Clamp(frame.Client.Height / 1080f, .65f, 2.5f);
        if (TryFindSidebarTab(frame, panel.X, panelSize.X, headerBottom, name, hovered, out header)) return true;

        bool found = false;
        foreach (var (address, _) in VisibleTree(frame.Left, 700))
        {
            if (!PluginUiElementReflection.TryGetAbsoluteRect(address, out var pos, out var size)
                || pos.X < panel.X || !IsInsideTabStrip(pos.X + size.X, panelRight, uiScale)
                || pos.Y < panel.Y || pos.Y + size.Y > headerBottom
                || size.X < 4 || size.X > panelSize.X * .90f || size.Y < 5 || size.Y > panelSize.Y * .12f)
            {
                continue;
            }
            var bounds = new Rectangle(
                frame.Client.Left + (int)MathF.Round(pos.X), frame.Client.Top + (int)MathF.Round(pos.Y),
                (int)MathF.Round(size.X), (int)MathF.Round(size.Y));
            if (!frame.Client.Contains(bounds) || (hovered.HasValue && !bounds.Contains(hovered.Value))) continue;
            string label = UiElementBase.ReadLabelText(address).Trim();
            if (!IsTabLabel(label) || (name != null && !label.Equals(name, StringComparison.OrdinalIgnoreCase))) continue;
            if (found && (!header.Name.Equals(label, StringComparison.OrdinalIgnoreCase) || !header.Bounds.IntersectsWith(bounds)))
            {
                return false;
            }
            if (!found || bounds.Width * bounds.Height < header.Bounds.Width * header.Bounds.Height)
                header = new(label, bounds);
            found = true;
        }
        return found;
    }

    // The scroll controls and the tab-list toggle occupy the end of the horizontal strip.
    internal static bool IsInsideTabStrip(float labelRight, float stashRight, float scale) =>
        labelRight <= stashRight - 48 * scale;

    internal static bool ClearsTabListToggle(float rowLeft, float rowTop, float stashRight, float headerBottom, float scale) =>
        rowTop >= headerBottom || rowLeft >= stashRight + 8 * scale;

    private bool TryFindSidebarTab(Frame frame, float stashLeft, float stashWidth, float headerBottom,
        string? name, Point? hovered, out TabHeader header)
    {
        header = default;
        float minX = stashLeft + stashWidth * .75f;
        float stashRight = stashLeft + stashWidth;
        float maxX = stashLeft + stashWidth * 1.65f;
        float scale = Math.Clamp(frame.Client.Height / 1080f, .65f, 2.5f);
        if (PluginUiElementReflection.TryGetAbsoluteRect(frame.Right, out var inventory, out _))
            maxX = Math.Min(maxX, inventory.X);
        if (hovered is { } pointer && (pointer.X < frame.Client.Left + minX || pointer.X > frame.Client.Left + maxX))
            return false;

        var rows = new List<TabHeader>();
        foreach (var (address, _) in VisibleTree(frame.Root, 2500))
        {
            string label = UiElementBase.ReadLabelText(address).Trim();
            if (!IsTabLabel(label) || !PluginUiElementReflection.TryGetAbsoluteRect(address, out var pos, out var size)
                || pos.X < minX || pos.X + size.X > maxX || size.X < 4 || size.X > stashWidth * .65f
                || size.Y < 7 * scale || size.Y > 36 * scale
                || !ClearsTabListToggle(pos.X, pos.Y, stashRight, headerBottom, scale))
                continue;

            var bounds = new Rectangle(frame.Client.Left + (int)MathF.Round(pos.X),
                frame.Client.Top + (int)MathF.Round(pos.Y), (int)MathF.Round(size.X), (int)MathF.Round(size.Y));
            if (frame.Client.Contains(bounds)) rows.Add(new(label, bounds));
        }
        return TryMatchSidebarRow(rows, name, hovered, scale, out header);
    }

    internal static bool TryMatchSidebarRow(IReadOnlyList<TabHeader> rows, string? name, Point? hovered, float scale, out TabHeader result)
    {
        result = default;
        bool found = false;
        foreach (var row in rows)
        {
            if ((name != null && !row.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                || (hovered != null && !row.Bounds.Contains(hovered.Value)))
                continue;

            int neighbours = rows
                .Where(other => !other.Name.Equals(row.Name, StringComparison.OrdinalIgnoreCase)
                    && Math.Abs(other.Bounds.Left - row.Bounds.Left) <= 16 * scale
                    && Math.Abs(other.Bounds.Height - row.Bounds.Height) <= 9 * scale
                    && Math.Abs(other.Center.Y - row.Center.Y) >= 10 * scale
                    && Math.Abs(other.Center.Y - row.Center.Y) <= 115 * scale)
                .Select(other => other.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(2).Count();
            if (neighbours < 2) continue;
            if (found && (!result.Name.Equals(row.Name, StringComparison.OrdinalIgnoreCase)
                || !result.Bounds.IntersectsWith(row.Bounds)))
                return false;
            if (!found || row.Bounds.Width * row.Bounds.Height < result.Bounds.Width * result.Bounds.Height)
                result = row;
            found = true;
        }
        return found;
    }

    private static bool IsTabLabel(string label) =>
        label.Length is > 0 and <= 64 && !label.Any(char.IsControl)
        && !label.Equals("Stash", StringComparison.OrdinalIgnoreCase)
        && !label.Equals("Search", StringComparison.OrdinalIgnoreCase)
        && !label.Equals("Stash Tab Settings", StringComparison.OrdinalIgnoreCase);

    internal Dictionary<nint, Slot> VisibleSlots(nint panel, Frame frame, IReadOnlyDictionary<nint, int[]> items)
    {
        var slots = new Dictionary<nint, Slot>();
        if (!PluginUiElementReflection.TryGetAbsoluteRect(panel, out var position, out var size))
        {
            return slots;
        }
        foreach (var (address, _) in VisibleTree(panel, 1900))
        {
            if (!TryRead(address + ItemPointerOffset, out nint item) || !items.ContainsKey(item)
                || !PluginUiElementReflection.TryGetAbsoluteRect(address, out var rectPosition, out var rectSize))
            {
                continue;
            }
            var center = rectPosition + rectSize / 2;
            var point = new Point(frame.Client.Left + (int)MathF.Round(center.X), frame.Client.Top + (int)MathF.Round(center.Y));
            if (rectSize.X >= 8 && rectSize.Y >= 8 && rectSize.X <= size.X / 2 && rectSize.Y <= size.Y / 2
                && center.X >= position.X && center.X < position.X + size.X
                && center.Y >= position.Y && center.Y < position.Y + size.Y && frame.Client.Contains(point))
            {
                slots.TryAdd(item, new(address, point));
                if (slots.Count == items.Count) break;
            }
        }
        return slots;
    }

    internal bool MatchesSlot(Frame frame, Slot slot, nint item)
    {
        if (!TryRead(slot.Element + ItemPointerOffset, out nint current) || current != item
            || !PluginUiElementReflection.TryGetAbsoluteRect(slot.Element, out var position, out var size))
        {
            return false;
        }
        var center = position + size / 2;
        var point = new Point(frame.Client.Left + (int)MathF.Round(center.X), frame.Client.Top + (int)MathF.Round(center.Y));
        return point == slot.Point && frame.Client.Contains(point);
    }

    private IEnumerable<(nint Address, UiElementBaseOffset Ui)> VisibleTree(nint root, int limit)
    {
        var pending = new Queue<nint>();
        var visited = new HashSet<nint>();
        pending.Enqueue(root);
        while (pending.TryDequeue(out nint address) && visited.Count < limit)
        {
            if (!visited.Add(address) || !TryReadUi(address, out var ui)) continue;
            yield return (address, ui);
            foreach (nint child in ReadVector<nint>(ui.ChildrensPtr, limit))
            {
                if (child != 0 && pending.Count < limit) pending.Enqueue(child);
            }
        }
    }

    private bool TryReadUi(nint address, out UiElementBaseOffset ui) =>
        TryRead(address, out ui) && (ui.Self == address || ui.Self == 0) && UiElementBaseFuncs.IsVisibleChecker(ui.Flags);

    private string ReadId(UiElementBaseOffset ui) =>
        ui.StringIdPtr.Length is > 0 and <= 128 && ui.StringIdPtr.Capacity >= ui.StringIdPtr.Length
            ? readString!(ui.StringIdPtr) : "";

    internal static bool IsPersonalStash(string id, string title)
    {
        if (IsForeignPanel(id, title)) return false;
        string key = NormalizeId(id);
        return key is "stash" or "stashpanel" or "stashwindow" or "stashtabs" or "stashtablist" or "stashtitle" or "stashinventory" or "personalstash"
            || key.EndsWith("stashpanel", StringComparison.Ordinal)
            || title.Equals("Stash", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Personal Stash", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeId(string id) =>
        new(id.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private static bool IsForeignPanel(string id, string title) =>
        NormalizeId(id).Contains("guildstash", StringComparison.Ordinal)
        || id.Contains("vendor", StringComparison.OrdinalIgnoreCase)
        || title.Equals("Guild Stash", StringComparison.OrdinalIgnoreCase)
        || title.Equals("Trade", StringComparison.OrdinalIgnoreCase)
        || title.StartsWith("Trade with ", StringComparison.OrdinalIgnoreCase)
        || title.Equals("Buy Items", StringComparison.OrdinalIgnoreCase)
        || title.Equals("Sell Items", StringComparison.OrdinalIgnoreCase);

    private bool BindHandle()
    {
        object? current = HandleProperty.GetValue(Core.Process);
        if (current == null) return false;
        if (ReferenceEquals(handle, current)) return true;
        var type = current.GetType();
        readMethod = type.GetMethod("TryReadMemory", Internal);
        vectorMethod = type.GetMethod("ReadStdVector", Internal);
        var readStringMethod = type.GetMethod("ReadStdWString", Internal);
        if (readMethod == null || vectorMethod == null || readStringMethod == null) return false;
        readString = readStringMethod.CreateDelegate<Func<StdWString, string>>(current);
        readers.Clear();
        vectors.Clear();
        handle = current;
        return true;
    }

    private bool TryRead<T>(nint address, out T value) where T : unmanaged
    {
        value = default;
        if (address == 0) return false;
        if (!readers.TryGetValue(typeof(T), out Delegate? reader))
        {
            readers[typeof(T)] = reader = readMethod!.MakeGenericMethod(typeof(T)).CreateDelegate<ReadValue<T>>(handle);
        }
        return ((ReadValue<T>)reader)(address, out value);
    }

    private T[] ReadVector<T>(StdVector vector, int max) where T : unmanaged
    {
        long bytes = vector.Last.ToInt64() - vector.First.ToInt64();
        int elementSize = Marshal.SizeOf<T>();
        if (bytes <= 0 || bytes % elementSize != 0 || bytes / elementSize > max) return [];
        if (!vectors.TryGetValue(typeof(T), out Delegate? reader))
        {
            vectors[typeof(T)] = reader = vectorMethod!.MakeGenericMethod(typeof(T)).CreateDelegate<Func<StdVector, T[]>>(handle);
        }
        return ((Func<StdVector, T[]>)reader)(vector);
    }
}
