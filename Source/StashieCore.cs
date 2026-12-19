using System.Drawing;
using System.Numerics;
using System.Text.Json;
using GameHelper;
using GameHelper.Plugin;
using ImGuiNET;

namespace Stashie;

public sealed class StashieCore : PCore<StashieSettings>
{
    private enum Phase { Locate, SelectTab, VerifyTab, VerifyArrow, Hover, Confirm }
    private sealed record TransferOrder(StashItem Item, StashTab? Tab, bool MayFallback);
    private static readonly JsonSerializerOptions JsonOptions = new() { IncludeFields = true, WriteIndented = true };
    private readonly StashMemory memory = new();
    private readonly Queue<TransferOrder> pending = new();
    private readonly Dictionary<nint, StashMemory.Slot> plannedSlots = [];
    private readonly HashSet<StashTab> unavailableTabs = [];
    private readonly List<string> remaining = [];
    private string SettingsPath => Path.Combine(DllDirectory, "config", "settings.json");
    private string? lastSaved;
    private bool previousHotkey;
    private bool running;
    private Phase phase;
    private StashMemory.Frame frame;
    private StashMemory.Inventories inventories;
    private StashMemory.StashMarker marker;
    private StashMemory.Slot slot;
    private StashMemory.TabHeader tabHeader;
    private StashTab? verifiedTab;
    private int arrowFrom;
    private int arrowExpected;
    private int arrowBatches;
    private int arrowLastIndex;
    private long arrowStableAfter;
    private Point? originalCursor;
    private Point? expectedCursor;
    private long nextUpdate;
    private long deadline;
    private int moved;
    private string status = "";
    private string[] preview = [];
    private long showUntil;

    public override string GetDescription() =>
        "Moves eligible inventory items to your stash with F3. Uses Path of Exile 2 tab affinities.";

    public override void OnEnable(bool isGameOpened)
    {
        Settings = new();
        lastSaved = null;
        try
        {
            if (File.Exists(SettingsPath))
            {
                string json = File.ReadAllText(SettingsPath);
                Settings = JsonSerializer.Deserialize<StashieSettings>(json, JsonOptions) ?? new();
                lastSaved = json;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.WriteLine($"[Stashie] Settings could not be loaded: {ex.Message}");
        }
        Settings.Normalize();
        previousHotkey = ClientInput.IsDown(Settings.Hotkey);
        status = "";
        preview = [];
        showUntil = 0;
    }

    public override void OnDisable()
    {
        if (running) Finish("Stopped.");
    }

    public override void SaveSettings()
    {
        try
        {
            Settings.Normalize();
            string json = JsonSerializer.Serialize(Settings, JsonOptions);
            if (json == lastSaved) return;
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            string temporary = SettingsPath + ".tmp";
            File.WriteAllText(temporary, json);
            File.Move(temporary, SettingsPath, overwrite: true);
            lastSaved = json;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[Stashie] Settings could not be saved: {ex.Message}");
        }
    }

    public override void DrawSettings()
    {
        int number = Settings.Hotkey - 0x70 + 1;
        ImGui.TextUnformatted($"Open your stash and inventory, then press F{number} to transfer.");
        ImGui.TextUnformatted($"Shift+F{number} previews the selection. F{number} or Esc stops a transfer.");
        ImGui.TextWrapped($"Select a stash tab in game, hover its name and press Ctrl+F{number} to register it.");
        if (ImGui.BeginCombo("Transfer key##Stashie", $"F{number}"))
        {
            for (int key = 1; key <= 12; key++)
            {
                if (ImGui.Selectable($"F{key}##Stashie", key == number))
                {
                    Settings.Hotkey = 0x70 + key - 1;
                    previousHotkey = ClientInput.IsDown(Settings.Hotkey);
                }
            }
            ImGui.EndCombo();
        }
        ImGui.SliderInt("Keep rightmost inventory columns##Stashie", ref Settings.ProtectedColumns, 0, 12);
        ImGui.Checkbox("Keep uniques without a configured destination##Stashie", ref Settings.ProtectUniques);
        ImGui.Checkbox("Only transfer stackable items##Stashie", ref Settings.OnlyStackable);
        ImGui.InputTextWithHint("Include##Stashie", "Blank = all eligible, commas separate terms", ref Settings.Include, 1024);
        ImGui.InputTextWithHint("Keep##Stashie", "Names or item paths, separated by commas", ref Settings.Protect, 1024);
        ImGui.Separator();
        DrawTabChoice("Rare equipment dump tab", "Use game affinity", ref Settings.RareDumpTab);
        DrawTabChoice("Jewel tab", "Use normal routing", ref Settings.JewelTab);
        ImGui.Checkbox("Route unique jewels to Jewel tab##Stashie", ref Settings.RouteUniqueJewels);
        DrawTabChoice("Unique Collection tab", "Use game affinity", ref Settings.UniqueCollectionTab);
        DrawTabChoice("Unique overflow tab", "Leave in inventory", ref Settings.UniqueOverflowTab);
        ImGui.Checkbox("Use left/right arrows for hidden tabs##Stashie", ref Settings.UseArrowNavigation);
        ImGui.SliderInt("Tab arrow batch size##Stashie", ref Settings.TabArrowBatchSize, 1, 32);
        ImGui.Checkbox("Use dump tab after other affinity failures##Stashie", ref Settings.DumpFailedAffinities);
        ImGui.Separator();
        if (ImGui.Button("Fast##Stashie")) Settings.SetSpeedPreset(fast: true);
        ImGui.SameLine();
        if (ImGui.Button("Balanced##Stashie")) Settings.SetSpeedPreset(fast: false);
        ImGui.SliderInt("Start delay (ms)##Stashie", ref Settings.StartDelayMs, 0, 250);
        ImGui.SliderInt("Hover before click (ms)##Stashie", ref Settings.MoveDelayMs, 0, 250);
        ImGui.SliderInt("Check for transfer every (ms)##Stashie", ref Settings.ConfirmationPollMs, 10, 150);
        ImGui.SliderInt("Pause between items (ms)##Stashie", ref Settings.BetweenItemsDelayMs, 0, 250);
        ImGui.SliderInt("Transfer timeout (ms)##Stashie", ref Settings.ConfirmationMs, 600, 4000);
        ImGui.Checkbox("Restore mouse position##Stashie", ref Settings.RestoreCursor);
        if (!string.IsNullOrEmpty(status)) ImGui.TextWrapped(status);
    }

    private void DrawTabChoice(string label, string automatic, ref string value)
    {
        if (!ImGui.BeginCombo($"{label}##Stashie", string.IsNullOrEmpty(value) ? automatic : value)) return;
        if (ImGui.Selectable(automatic, string.IsNullOrEmpty(value))) value = "";
        foreach (var tab in Settings.StashTabs.Where(tab => tab != null).OrderBy(tab => tab.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (ImGui.Selectable(tab.Name, value.Equals(tab.Name, StringComparison.OrdinalIgnoreCase))) value = tab.Name;
        }
        ImGui.EndCombo();
    }

    public override void DrawUI()
    {
        bool pressed = ClientInput.IsDown(Settings.Hotkey);
        bool justPressed = pressed && !previousHotkey;
        previousHotkey = pressed;
        long now = Environment.TickCount64;
        try
        {
            if (running)
            {
                if (justPressed || ClientInput.IsDown(ClientInput.Escape))
                {
                    Finish("Stopped.");
                }
                else if (ClientInput.HasOtherInput() || ClientInput.CursorPosition() != expectedCursor)
                {
                    Finish("Stopped after mouse or keyboard input.");
                }
                else if (now >= nextUpdate)
                {
                    Advance(now);
                }
            }
            else if (justPressed && Core.Process.Foreground && !Core.IsSettingsMenuOpen
                && !ClientInput.IsDown(ClientInput.Alt))
            {
                if (ClientInput.IsDown(ClientInput.Control)) CaptureTab();
                else Start(ClientInput.IsDown(ClientInput.Shift), now);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Stashie] {ex}");
            Finish("Stopped because GameHelper's stash or inventory data could not be read.");
        }
        if (Core.Process.Foreground && !Core.IsSettingsMenuOpen && (running || now < showUntil))
        {
            DrawStatus();
        }
    }

    private void CaptureTab()
    {
        preview = [];
        if (!memory.TryReadFrame(out var captureFrame, out _)
            || !memory.TryGetInventories(captureFrame, out var captureInventories)
            || !memory.TryFindStash(captureFrame, captureInventories.Stash, out _)
            || ClientInput.CursorPosition() is not { } cursor
            || !memory.TryFindTabHeader(captureFrame, null, cursor, out var header))
        {
            Show("Select a personal stash tab and hover directly over its name.");
            return;
        }
        int index = memory.ActiveTabIndex(captureFrame);
        if (index < 0)
        {
            Show("The active tab could not be verified. Select the tab and try again.");
            return;
        }
        Settings.StashTabs.RemoveAll(tab => tab == null || tab.Name.Equals(header.Name, StringComparison.OrdinalIgnoreCase));
        Settings.StashTabs.Add(new(header.Name, index));
        SaveSettings();
        Show($"Registered {header.Name}. Select its role in Stashie settings.");
    }

    private void Start(bool previewOnly, long now)
    {
        preview = [];
        remaining.Clear();
        moved = 0;
        if (!memory.TryReadFrame(out frame, out string reason))
        {
            Show(reason);
            return;
        }
        if (!memory.TryGetInventories(frame, out inventories) || !memory.TryReadGrid(inventories.Main, out var grid)
            || grid.Columns != 12 || grid.Rows != 5)
        {
            Show("A valid 12×5 character inventory was not found.");
            return;
        }
        if (!memory.TryFindStash(frame, inventories.Stash, out marker))
        {
            Show("Personal stash could not be verified. Open it and select a tab.");
            return;
        }
        if (!memory.IsCursorEmpty(inventories.Cursor))
        {
            Show("Put down the item held by the cursor first.");
            return;
        }
        if (!previewOnly && ClientInput.HasOtherInput())
        {
            Show("Release mouse buttons and modifier keys, then press the transfer key.");
            return;
        }

        Settings.Normalize();
        string[] include = StashieSettings.Terms(Settings.Include);
        string[] protect = StashieSettings.Terms(Settings.Protect);
        var candidates = grid.Items
            .OrderBy(entry => entry.Value[0])
            .Select(entry => StashMemory.Describe(entry.Key, entry.Value))
            .OfType<StashItem>()
            .Where(item => item.CanStash(Settings, include, protect, grid.Columns))
            .ToArray();
        var visible = memory.VisibleSlots(frame.Right, frame, grid.Items);
        var plan = candidates.Where(item => visible.ContainsKey(item.Address))
            .Select(item => new TransferOrder(item, Settings.FirstTab(item), true))
            .OrderBy(order => order.Tab?.Index ?? -1).ToArray();
        int hidden = candidates.Length - plan.Length;
        string summary = $"{plan.Length} ready · {grid.Items.Count - candidates.Length} kept · {hidden} unverified";
        if (previewOnly || plan.Length == 0)
        {
            preview = plan.Take(8).Select(order =>
                $"{order.Item.Count} × {order.Item.Name} → {order.Tab?.Name ?? "Affinity"}")
                .Concat(plan.Length > 8 ? [$"+ {plan.Length - 8} more"] : Array.Empty<string>()).ToArray();
            Show(summary);
            return;
        }

        originalCursor = expectedCursor = ClientInput.CursorPosition();
        if (expectedCursor == null)
        {
            Show("Mouse position could not be read.");
            return;
        }
        pending.Clear();
        plannedSlots.Clear();
        unavailableTabs.Clear();
        verifiedTab = null;
        arrowBatches = 0;
        foreach (TransferOrder order in plan)
        {
            pending.Enqueue(order);
            plannedSlots.Add(order.Item.Address, visible[order.Item.Address]);
        }
        running = true;
        phase = Phase.Locate;
        nextUpdate = now + Settings.StartDelayMs;
        Show(summary);
    }

    private void Advance(long now)
    {
        bool waiting = phase is Phase.Confirm or Phase.VerifyTab or Phase.VerifyArrow;
        if (!memory.TryReadFrame(out var current, out _))
        {
            if (waiting && now < deadline && ClientInput.Foreground(Core.Process.Pid) == frame.Window && !Core.IsSettingsMenuOpen)
                nextUpdate = now + Settings.ConfirmationPollMs;
            else
                Finish("Stopped because the stash or game window changed.");
            return;
        }
        if (current != frame && (!waiting || (current with { Left = frame.Left }) != frame))
        {
            Finish("Stopped because the stash or game window changed.");
            return;
        }
        if (!memory.TryGetInventories(current, out var currentInventories)
            || currentInventories.Main != inventories.Main || currentInventories.Cursor != inventories.Cursor)
        {
            WaitForStashRead(now, waiting);
            return;
        }
        if (current.Left != frame.Left)
        {
            if (!memory.TryFindStash(current, currentInventories.Stash, out var newMarker))
            {
                WaitForStashRead(now, waiting);
                return;
            }
            frame = current;
            marker = newMarker;
        }
        if (!memory.IsStashStillOpen(current, currentInventories.Stash, marker)
            || !memory.TryReadGrid(inventories.Main, out var grid))
        {
            WaitForStashRead(now, waiting);
            return;
        }
        if (!memory.IsCursorEmpty(inventories.Cursor))
        {
            Finish("Stopped because the cursor is holding an item.");
            return;
        }

        TransferOrder order = pending.Peek();
        StashItem item = order.Item;
        if (phase == Phase.Confirm)
        {
            ConfirmTransfer(grid, order, now);
            return;
        }
        if (phase == Phase.VerifyTab)
        {
            if (memory.ActiveTabIndex(frame) == order.Tab!.Index)
            {
                verifiedTab = order.Tab;
                phase = Phase.Locate;
                nextUpdate = now;
            }
            else if (now >= deadline)
            {
                SkipTab(order, now);
            }
            else
            {
                nextUpdate = now + Settings.ConfirmationPollMs;
            }
            return;
        }
        if (phase == Phase.VerifyArrow)
        {
            int active = memory.ActiveTabIndex(frame);
            if (active == arrowExpected || (active == arrowLastIndex && active != arrowFrom
                && IsInsideArrowBatch(active, arrowFrom, arrowExpected) && now >= arrowStableAfter))
            {
                phase = Phase.Locate;
                nextUpdate = now;
            }
            else if ((active >= 0 && !IsInsideArrowBatch(active, arrowFrom, arrowExpected)) || now >= deadline)
            {
                SkipTab(order, now);
            }
            else
            {
                if (active >= 0 && active != arrowLastIndex)
                {
                    arrowLastIndex = active;
                    arrowStableAfter = now + 80;
                }
                nextUpdate = now + Settings.ConfirmationPollMs;
            }
            return;
        }
        if (!grid.Items.TryGetValue(item.Address, out int[]? cells) || !item.Cells.SequenceEqual(cells)
            || StashMemory.Describe(item.Address, cells) is not { } live || live.Path != item.Path || live.Count != item.Count)
        {
            Finish($"Stopped because {item.Name} changed before transfer.");
            return;
        }
        if (order.Tab is { } destination)
        {
            if (unavailableTabs.Contains(destination))
            {
                SkipTab(order, now);
                return;
            }
            if (phase == Phase.SelectTab)
            {
                if (!memory.TryFindTabHeader(frame, destination.Name, null, out var freshHeader)
                    || freshHeader != tabHeader)
                {
                    SkipTab(order, now);
                    return;
                }
                if (!ClientInput.Click(frame.Window, tabHeader.Center, transfer: false))
                {
                    Finish($"Stopped because the tab click for {destination.Name} could not be verified.");
                    return;
                }
                phase = Phase.VerifyTab;
                deadline = now + Settings.ConfirmationMs;
                nextUpdate = now + Math.Max(25, Settings.ConfirmationPollMs);
                return;
            }
            int active = memory.ActiveTabIndex(frame);
            if (verifiedTab != destination || active != destination.Index)
            {
                verifiedTab = null;
                if (phase == Phase.Hover)
                {
                    SkipTab(order, now);
                    return;
                }
                if (!memory.TryFindTabHeader(frame, destination.Name, null, out tabHeader))
                {
                    NavigateHiddenTab(order, active, now);
                    return;
                }
                if (!ClientInput.OwnsPoint(frame.Window, tabHeader.Center) || !ClientInput.Move(tabHeader.Center))
                {
                    SkipTab(order, now);
                    return;
                }
                expectedCursor = tabHeader.Center;
                phase = Phase.SelectTab;
                nextUpdate = now + Settings.MoveDelayMs;
                return;
            }
        }
        if (phase == Phase.Locate)
        {
            if (!plannedSlots.TryGetValue(item.Address, out slot) || !memory.MatchesSlot(frame, slot, item.Address))
            {
                var target = new Dictionary<nint, int[]> { [item.Address] = cells };
                if (!memory.VisibleSlots(frame.Right, frame, target).TryGetValue(item.Address, out slot))
                {
                    remaining.Add($"{item.Name}: inventory slot not visible.");
                    NextItem(now);
                    return;
                }
            }
            if (!ClientInput.OwnsPoint(frame.Window, slot.Point) || !ClientInput.Move(slot.Point))
            {
                Finish($"Stopped because the slot for {item.Name} could not be verified.");
                return;
            }
            expectedCursor = slot.Point;
            phase = Phase.Hover;
            nextUpdate = now + Settings.MoveDelayMs;
            status = $"Transferring {item.Name} · {moved} moved";
            return;
        }

        if (!memory.MatchesSlot(frame, slot, item.Address)
            || !ClientInput.Click(frame.Window, slot.Point, transfer: true, bypassAffinity: order.Tab != null))
        {
            Finish($"Stopped because the click for {item.Name} could not be sent safely.");
            return;
        }
        if (order.Tab == null) verifiedTab = null;
        phase = Phase.Confirm;
        deadline = now + Settings.ConfirmationMs;
        nextUpdate = now + Settings.ConfirmationPollMs;
    }

    internal static int? NextArrowIndex(int active, int target, int batches, int batchSize) =>
        active < 0 || target < 0 || active == target || batches >= 64
            ? null : active + Math.Clamp(target - active, -batchSize, batchSize);

    internal static bool IsInsideArrowBatch(int active, int from, int to) =>
        active >= Math.Min(from, to) && active <= Math.Max(from, to);

    private void NavigateHiddenTab(TransferOrder order, int active, long now)
    {
        if (!Settings.UseArrowNavigation
            || NextArrowIndex(active, order.Tab!.Index, arrowBatches, Settings.TabArrowBatchSize) is not int expected)
        {
            SkipTab(order, now);
            return;
        }
        if (!ClientInput.StepTabs(frame.Window, expected - active))
        {
            Finish("Stopped because the stash navigation key could not be sent safely.");
            return;
        }
        arrowFrom = active;
        arrowExpected = expected;
        arrowBatches++;
        arrowLastIndex = active;
        arrowStableAfter = now + 80;
        phase = Phase.VerifyArrow;
        deadline = now + Settings.ConfirmationMs;
        nextUpdate = now + Math.Max(30, Settings.ConfirmationPollMs);
        status = $"Opening {order.Tab!.Name} · {moved} moved";
    }

    private void WaitForStashRead(long now, bool waiting)
    {
        if (waiting && now < deadline)
            nextUpdate = now + Settings.ConfirmationPollMs;
        else
            Finish("Stopped because the stash or inventory could not be verified.");
    }

    private void ConfirmTransfer(StashMemory.Grid grid, TransferOrder order, long now)
    {
        StashItem item = order.Item;
        if (!grid.Items.TryGetValue(item.Address, out int[]? cells))
        {
            if (grid.Items.Values.Any(occupied => occupied.Any(item.Cells.Contains)))
            {
                Finish($"Stopped because the slot for {item.Name} changed before transfer could be confirmed.");
                return;
            }
            moved++;
            NextItem(now);
            return;
        }
        if (!cells.SequenceEqual(item.Cells))
        {
            Finish($"Stopped because {item.Name} shifted in inventory.");
            return;
        }
        StashItem? live = item.Stackable ? StashMemory.Describe(item.Address, cells) : item;
        if (live != null && live.Path == item.Path && live.Count < item.Count)
        {
            RetryOrSkip(order, live, now);
            return;
        }
        if (now >= deadline)
        {
            if (live == null || live.Path != item.Path || live.Count != item.Count)
                Finish($"Stopped because {item.Name} could not be revalidated.");
            else
                RetryOrSkip(order, item, now);
            return;
        }
        nextUpdate = now + Settings.ConfirmationPollMs;
    }

    private void RetryOrSkip(TransferOrder order, StashItem item, long now)
    {
        var fallback = order.MayFallback ? Settings.FallbackTab(item, order.Tab) : null;
        if (fallback != null)
            pending.Enqueue(new(item, fallback, false));
        else
            remaining.Add($"{item.Count} × {item.Name}: {order.Tab?.Name ?? "affinity"} did not accept it.");
        NextItem(now);
    }

    private void SkipTab(TransferOrder order, long now)
    {
        unavailableTabs.Add(order.Tab!);
        remaining.Add($"{order.Item.Name}: could not verify tab {order.Tab!.Name}.");
        NextItem(now);
    }

    private void NextItem(long now)
    {
        pending.Dequeue();
        arrowBatches = 0;
        if (pending.Count == 0)
        {
            Finish("Finished.");
            return;
        }
        phase = Phase.Locate;
        nextUpdate = now + Settings.BetweenItemsDelayMs;
    }

    private void Finish(string message)
    {
        if (running && Settings.RestoreCursor && originalCursor is { } saved && frame.Client.Contains(saved)
            && expectedCursor is { } expected && ClientInput.CursorPosition() == expected
            && ClientInput.Foreground(Core.Process.Pid) == frame.Window && ClientInput.OwnsPoint(frame.Window, saved)
            && !ClientInput.HasOtherInput())
        {
            ClientInput.Move(saved);
        }
        running = false;
        pending.Clear();
        plannedSlots.Clear();
        if (remaining.Count != 0)
        {
            preview = remaining.Take(6).ToArray();
            message += $" {remaining.Count} item(s) left in inventory.";
        }
        Show(moved > 0 ? $"{message} {moved} inventory slot(s) cleared." : message);
    }

    private void Show(string message)
    {
        status = message;
        showUntil = Environment.TickCount64 + 8500;
    }

    private void DrawStatus()
    {
        Vector2 screen = ImGui.GetIO().DisplaySize;
        ImGui.SetNextWindowPos(new Vector2(screen.X / 2, screen.Y * .77f), ImGuiCond.Always, new Vector2(.5f, .5f));
        ImGui.SetNextWindowBgAlpha(.92f);
        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoInputs
            | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing;
        if (ImGui.Begin("Stashie##Status", flags))
        {
            ImGui.TextUnformatted(status);
            foreach (string line in preview) ImGui.TextUnformatted(line);
        }
        ImGui.End();
    }
}
