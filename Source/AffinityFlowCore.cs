using System.Drawing;
using System.Numerics;
using System.Text.Json;
using GameHelper;
using GameHelper.Plugin;
using ImGuiNET;

namespace AffinityFlow;

public sealed class AffinityFlowCore : PCore<AffinityFlowSettings>
{
    private enum Phase { Locate, SelectTab, VerifyTab, VerifyArrow, Hover, Confirm }
    private sealed record TransferOrder(StashItem Item, StashTab? Tab, bool MayFallback, int Retries = 0);
    private static readonly JsonSerializerOptions JsonOptions = new() { IncludeFields = true, WriteIndented = true };
    private readonly StashMemory memory = new();
    private readonly Queue<TransferOrder> pending = new();
    private readonly Dictionary<nint, StashMemory.Slot> plannedSlots = [];
    private readonly HashSet<StashTab> unavailableTabs = [];
    private readonly List<string> remaining = [];
    private string SettingsPath => Path.Combine(DllDirectory, "config", "settings.json");
    private string? lastSaved;
    private HotkeyLatch? hotkey;
    private long pendingStartUntil;
    private long initialReadRetryUntil;
    private long readRetryUntil;
    private bool running;
    private Phase phase;
    private StashMemory.Frame frame;
    private StashMemory.Inventories inventories;
    private StashMemory.StashMarker marker;
    private StashMemory.Slot slot;
    private StashMemory.Grid? batchGrid;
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
    private long nextTabDiscovery;
    private string tabDiscoveryStatus = "Open your personal stash to detect tabs.";

    public override string GetDescription() =>
        "Configurable inventory-to-stash transfers with category filters, named destinations and fast affinity routing.";

    public override IReadOnlyCollection<string> ConflictsWith => new[] { "Stashie" };
    public override int ConflictPriority => 110;

    public override void OnEnable(bool isGameOpened)
    {
        Settings = new();
        lastSaved = null;
        try
        {
            string pluginParent = Path.GetDirectoryName(Path.GetFullPath(DllDirectory)) ?? "";
            string legacyPath = Path.Combine(pluginParent, "Stashie", "config", "settings.json");
            string path = File.Exists(SettingsPath) ? SettingsPath : legacyPath;
            if (File.Exists(path))
            {
                string json = File.ReadAllText(path);
                Settings = JsonSerializer.Deserialize<AffinityFlowSettings>(json, JsonOptions) ?? new();
                if (path == SettingsPath) lastSaved = json;
                else if (Settings.ConfirmationMs == 1800) Settings.ConfirmationMs = 450;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.WriteLine($"[AffinityFlow] Settings could not be loaded: {ex.Message}");
        }
        Settings.Normalize();
        if (lastSaved == null && !File.Exists(SettingsPath)) SaveSettings();
        hotkey?.Dispose();
        hotkey = new(Settings.Hotkey, Core.Process.Pid);
        pendingStartUntil = 0;
        initialReadRetryUntil = 0;
        status = "";
        tabDiscoveryStatus = "Open your personal stash to detect tabs.";
        nextTabDiscovery = 0;
        preview = [];
        showUntil = 0;
    }

    public override void OnDisable()
    {
        hotkey?.Dispose();
        hotkey = null;
        pendingStartUntil = 0;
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
            Console.WriteLine($"[AffinityFlow] Settings could not be saved: {ex.Message}");
        }
    }

    public override void DrawSettings()
    {
        int number = Settings.Hotkey - 0x70 + 1;
        ImGui.TextUnformatted($"Open your stash and inventory, then press F{number} to transfer.");
        ImGui.TextUnformatted($"Shift+F{number} previews the selection. F{number} or Esc stops a transfer.");
        ImGui.TextWrapped($"Tabs are detected automatically from your personal stash. Use the side tab list if the game hides tab labels. Ctrl+F{number} is available for manual registration.");
        ImGui.Checkbox("Automatically detect stash tabs##AffinityFlow", ref Settings.AutoDiscoverTabs);
        if (Settings.AutoDiscoverTabs) RefreshDetectedTabs(Environment.TickCount64);
        ImGui.SliderInt("Tab detection interval (ms)##AffinityFlow", ref Settings.TabDiscoveryIntervalMs, 200, 3000);
        if (ImGui.Button("Detect tabs now##AffinityFlow")) RefreshDetectedTabs(Environment.TickCount64, force: true);
        ImGui.TextWrapped(tabDiscoveryStatus);
        if (ImGui.BeginCombo("Transfer key##AffinityFlow", $"F{number}"))
        {
            for (int key = 1; key <= 12; key++)
            {
                if (ImGui.Selectable($"F{key}##AffinityFlow", key == number))
                {
                    Settings.Hotkey = 0x70 + key - 1;
                    hotkey?.Update(Settings.Hotkey, Core.Process.Pid);
                }
            }
            ImGui.EndCombo();
        }
        ImGui.SliderInt("Keep rightmost inventory columns##AffinityFlow", ref Settings.ProtectedColumns, 0, 12);
        ImGui.Checkbox("Keep uniques without a configured destination##AffinityFlow", ref Settings.ProtectUniques);
        ImGui.Checkbox("Transfer unique items (all categories)##AffinityFlow", ref Settings.TransferUniques);
        ImGui.Checkbox("Only transfer stackable items##AffinityFlow", ref Settings.OnlyStackable);
        ImGui.InputTextWithHint("Include##AffinityFlow", "Blank = all eligible, commas separate terms", ref Settings.Include, 1024);
        ImGui.InputTextWithHint("Keep##AffinityFlow", "Names or item paths, separated by commas", ref Settings.Protect, 1024);
        ImGui.Separator();
        if (ImGui.CollapsingHeader("Transfer categories##AffinityFlow", ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.TextWrapped("Unchecked categories stay in your inventory. Waystones and tablets use the game's affinity routing.");
            if (ImGui.SmallButton("Enable all##categories")) Settings.DisabledCategories.Clear();
            ImGui.SameLine();
            if (ImGui.SmallButton("Disable all##categories")) Settings.DisabledCategories = AffinityFlowSettings.SelectableCategories.ToHashSet();
            foreach (var category in AffinityFlowSettings.SelectableCategories)
            {
                bool allow = Settings.Enabled(category);
                if (ImGui.Checkbox($"{CategoryLabel(category)}##category-{category}", ref allow))
                {
                    if (allow) Settings.DisabledCategories.Remove(category);
                    else Settings.DisabledCategories.Add(category);
                }
            }
        }
        ImGui.Separator();
        ImGui.TextUnformatted("Stash destinations");
        DrawCategoryTabChoice(TransferCategory.WhiteEquipment, "White equipment tab");
        DrawTabChoice("Rare equipment dump tab", "Use game affinity", ref Settings.RareDumpTab);
        DrawTabChoice("Jewel tab", "Use normal routing", ref Settings.JewelTab);
        ImGui.Checkbox("Route unique jewels to Jewel tab##AffinityFlow", ref Settings.RouteUniqueJewels);
        DrawTabChoice("Unique Collection tab", "Use game affinity", ref Settings.UniqueCollectionTab);
        DrawTabChoice("Unique overflow tab", "Leave in inventory", ref Settings.UniqueOverflowTab);
        if (ImGui.TreeNode("Optional category destinations##AffinityFlow"))
        {
            foreach (var category in AffinityFlowSettings.SelectableCategories.Where(category => category != TransferCategory.WhiteEquipment && AffinityFlowSettings.CanChooseCategoryTab(category)))
            {
                DrawCategoryTabChoice(category, CategoryLabel(category));
            }
            ImGui.TreePop();
        }
        if (ImGui.TreeNode($"Registered tabs ({Settings.StashTabs.Count})##AffinityFlow"))
        {
            ImGui.TextWrapped("Detected names and positions refresh when the stash changes. Clearing the list also clears assignments. With automatic detection enabled, the tab names return on the next scan.");
            foreach (var tab in Settings.StashTabs.OrderBy(tab => tab.Index).ToArray())
            {
                ImGui.PushID(tab.Name);
                ImGui.TextUnformatted($"#{tab.Index + 1}  {tab.Name}");
                ImGui.SameLine();
                if (ImGui.SmallButton("Remove")) { Settings.RemoveTab(tab.Name); SaveSettings(); }
                ImGui.PopID();
            }
            if (ImGui.Button("Clear all registered tabs##AffinityFlow")) ImGui.OpenPopup("Reset registered tabs##AffinityFlow");
            if (ImGui.BeginPopupModal("Reset registered tabs##AffinityFlow", ImGuiWindowFlags.AlwaysAutoResize))
            {
                ImGui.TextUnformatted("Clear the tab list and all destination assignments?");
                if (ImGui.Button("Clear")) { Settings.ClearTabs(); SaveSettings(); ImGui.CloseCurrentPopup(); }
                ImGui.SameLine();
                if (ImGui.Button("Cancel")) ImGui.CloseCurrentPopup();
                ImGui.EndPopup();
            }
            ImGui.TreePop();
        }
        ImGui.Checkbox("Use left/right arrows for hidden tabs##AffinityFlow", ref Settings.UseArrowNavigation);
        ImGui.SliderInt("Tab arrow batch size##AffinityFlow", ref Settings.TabArrowBatchSize, 1, 32);
        ImGui.Checkbox("Use dump tab after other affinity failures##AffinityFlow", ref Settings.DumpFailedAffinities);
        ImGui.Separator();
        ImGui.TextUnformatted("Transfer speed");
        if (ImGui.Button("Turbo##AffinityFlow")) Settings.SetSpeedPreset(0);
        ImGui.SameLine();
        if (ImGui.Button("Balanced##AffinityFlow")) Settings.SetSpeedPreset(1);
        ImGui.SameLine();
        if (ImGui.Button("High latency##AffinityFlow")) Settings.SetSpeedPreset(2);
        ImGui.SliderInt("Start delay (ms)##AffinityFlow", ref Settings.StartDelayMs, 0, 250);
        ImGui.SliderInt("Hover before click (ms)##AffinityFlow", ref Settings.MoveDelayMs, 0, 250);
        ImGui.SliderInt("Check for transfer every (ms)##AffinityFlow", ref Settings.ConfirmationPollMs, 5, 150);
        ImGui.SliderInt("Pause between items (ms)##AffinityFlow", ref Settings.BetweenItemsDelayMs, 0, 250);
        ImGui.SliderInt("Transfer timeout (ms)##AffinityFlow", ref Settings.ConfirmationMs, 80, 4000);
        ImGui.SliderInt("Tab hover delay (ms)##AffinityFlow", ref Settings.TabMoveDelayMs, 0, 250);
        ImGui.SliderInt("Tab navigation timeout (ms)##AffinityFlow", ref Settings.TabConfirmationMs, 100, 4000);
        ImGui.SliderInt("Arrow settle time (ms)##AffinityFlow", ref Settings.ArrowSettleMs, 10, 250);
        ImGui.SliderInt("Retry unchanged item##AffinityFlow", ref Settings.TransferRetries, 0, 2);
        ImGui.TextWrapped("The timeout is only used when a transfer does not confirm. Successful transfers move on immediately.");
        ImGui.Checkbox("Restore mouse position##AffinityFlow", ref Settings.RestoreCursor);
        if (!string.IsNullOrEmpty(status)) ImGui.TextWrapped(status);
    }

    private void DrawTabChoice(string label, string automatic, ref string value)
    {
        string selected = string.IsNullOrEmpty(value) ? automatic : Settings.FindTab(value) != null ? value : value + " (missing)";
        if (!ImGui.BeginCombo($"{label}##AffinityFlow", selected)) return;
        if (ImGui.Selectable(automatic, string.IsNullOrEmpty(value))) value = "";
        foreach (var tab in Settings.StashTabs.Where(tab => tab != null && tab.CanReceiveItems).OrderBy(tab => tab.Index))
        {
            if (ImGui.Selectable(tab.Name, value.Equals(tab.Name, StringComparison.OrdinalIgnoreCase))) value = tab.Name;
        }
        ImGui.EndCombo();
    }

    private void DrawCategoryTabChoice(TransferCategory category, string label)
    {
        string destination = Settings.CategoryTabs.GetValueOrDefault(category) ?? "";
        DrawTabChoice(label, "Use game affinity", ref destination);
        if (string.IsNullOrEmpty(destination)) Settings.CategoryTabs.Remove(category);
        else Settings.CategoryTabs[category] = destination;
    }

    private static string CategoryLabel(TransferCategory category) => category switch
    {
        TransferCategory.Waystones => "Maps / Waystones", TransferCategory.Tablets => "Precursor tablets",
        TransferCategory.WhiteEquipment => "White / normal equipment", TransferCategory.MagicEquipment => "Magic / blue equipment",
        TransferCategory.RareEquipment => "Rare equipment",
        TransferCategory.UniqueEquipment => "Unique equipment", TransferCategory.FlasksAndCharms => "Flasks / charms",
        TransferCategory.Socketables => "Runes / socketables", TransferCategory.Other => "Other items", _ => category.ToString()
    };

    public override void DrawUI()
    {
        hotkey?.Update(Settings.Hotkey, Core.Process.Pid);
        HotkeyPress? press = hotkey?.Take();
        long now = Environment.TickCount64;
        try
        {
            if (running)
            {
                if (press != null || ClientInput.IsDown(ClientInput.Escape))
                {
                    Finish("Stopped.");
                }
                else if (ClientInput.HasOtherInput() || ClientInput.CursorPosition() != expectedCursor)
                {
                    Finish("Stopped after mouse or keyboard input.");
                }
                else if (now >= nextUpdate)
                {
                    RunReadyPhases();
                }
            }
            else if (press is { Alt: false } request && Core.Process.Foreground && !Core.IsSettingsMenuOpen)
            {
                pendingStartUntil = 0;
                initialReadRetryUntil = 0;
                if (request.Control) CaptureTab();
                else if (request.Shift) Start(previewOnly: true);
                else if (ClientInput.HasOtherInput())
                {
                    pendingStartUntil = now + 250;
                    Show("Preparing transfer · waiting for mouse buttons and modifier keys.");
                }
                else Start(previewOnly: false);
            }
            else if (pendingStartUntil != 0)
            {
                if (!Core.Process.Foreground || Core.IsSettingsMenuOpen || ClientInput.IsDown(ClientInput.Escape) || now >= pendingStartUntil)
                {
                    pendingStartUntil = 0;
                    initialReadRetryUntil = 0;
                    Show("Transfer cancelled before starting.");
                }
                else if (!ClientInput.HasOtherInput())
                {
                    pendingStartUntil = 0;
                    Start(previewOnly: false);
                }
            }
            else if (Settings.AutoDiscoverTabs) RefreshDetectedTabs(now);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AffinityFlow] {ex}");
            Finish("Stopped because GameHelper's stash or inventory data could not be read.");
        }
        if (Core.Process.Foreground && !Core.IsSettingsMenuOpen && (running || now < showUntil))
        {
            DrawStatus();
        }
    }

    private void RunReadyPhases()
    {
        // Continue immediately after a confirmed move while keeping the frame bounded and checking user input.
        for (int step = 0; step < 6 && running; step++)
        {
            long now = Environment.TickCount64;
            if (now < nextUpdate) break;
            if (ClientInput.IsDown(ClientInput.Escape) || ClientInput.HasOtherInput() || ClientInput.CursorPosition() != expectedCursor)
            {
                Finish("Stopped after mouse or keyboard input.");
                break;
            }
            Phase previousPhase = phase;
            int previousCount = pending.Count;
            Advance(now);
            if (running && phase != previousPhase && phase is (Phase.Confirm or Phase.VerifyTab or Phase.VerifyArrow)) break;
            if (running && phase == previousPhase && pending.Count == previousCount) break;
        }
    }

    private void RefreshDetectedTabs(long now, bool force = false)
    {
        if (running || (!force && now < nextTabDiscovery)) return;
        nextTabDiscovery = now + Settings.TabDiscoveryIntervalMs;
        try
        {
            if (!memory.TryReadFrame(out var discoveryFrame, out string reason, discoveryOnly: true))
            {
                tabDiscoveryStatus = reason;
                return;
            }
            if (!memory.TryDiscoverTabs(discoveryFrame, out var tabs, out _, out reason))
            {
                tabDiscoveryStatus = reason;
                return;
            }
            bool changed = Settings.ReplaceDetectedTabs(tabs);
            int unavailable = tabs.Count(tab => !tab.CanReceiveItems);
            int duplicates = tabs.Length - unavailable - Settings.StashTabs.Count;
            tabDiscoveryStatus = $"Detected {Settings.StashTabs.Count} available tabs in game order";
            if (duplicates > 0) tabDiscoveryStatus += $" · {duplicates} duplicate-name tabs excluded";
            if (changed) SaveSettings();
        }
        catch (Exception)
        {
            tabDiscoveryStatus = "Stash tab data is temporarily unavailable. Waiting for the next scan.";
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
        var tab = new StashTab(header.Name, index);
        if (!tab.CanReceiveItems)
        {
            Show("That stash tab cannot receive items.");
            return;
        }
        Settings.RegisterTab(tab);
        SaveSettings();
        Show($"Registered #{index + 1} {header.Name}. Select its destination role in AffinityFlow settings.");
    }

    private void Start(bool previewOnly)
    {
        preview = [];
        remaining.Clear();
        moved = 0;
        Show("Preparing inventory batch…");
        if (!memory.TryReadFrame(out frame, out string reason))
        {
            Show(reason);
            return;
        }
        if (!memory.TryGetInventories(frame, out inventories) || !memory.TryReadGrid(inventories.Main, out var grid))
        {
            if (!previewOnly)
            {
                if (initialReadRetryUntil == 0) initialReadRetryUntil = Environment.TickCount64 + 250;
                if (Environment.TickCount64 < initialReadRetryUntil)
                {
                    pendingStartUntil = initialReadRetryUntil;
                    Show("Preparing inventory batch · waiting for inventory data.");
                    return;
                }
            }
            Show("A valid character inventory was not found.");
            return;
        }
        initialReadRetryUntil = 0;
        if (grid.Columns != 12 || grid.Rows != 5)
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
        string[] include = AffinityFlowSettings.Terms(Settings.Include);
        string[] protect = AffinityFlowSettings.Terms(Settings.Protect);
        var candidates = grid.Items
            .OrderBy(entry => entry.Value[0])
            .Select(entry => StashMemory.Describe(entry.Key, entry.Value))
            .OfType<StashItem>()
            .Where(item => item.CanStash(Settings, include, protect, grid.Columns))
            .ToArray();
        var targets = candidates.ToDictionary(item => item.Address, item => item.Cells);
        var visible = candidates.Length != 0 ? memory.VisibleSlots(frame.Right, frame, targets) : [];
        var plan = candidates.Where(item => visible.ContainsKey(item.Address))
            .Select(item => new TransferOrder(item, Settings.FirstTab(item), true))
            .OrderBy(order => order.Tab?.Index ?? -1).ToArray();
        int hidden = candidates.Length - plan.Length;
        string summary = $"{plan.Length} ready · {grid.Items.Count - candidates.Length} kept · {hidden} unverified";
        if (previewOnly || plan.Length == 0)
        {
            preview = plan.Take(8).Select(order =>
                $"{order.Item.Count} × {order.Item.Name} [{CategoryLabel(order.Item.Category)}] → {order.Tab?.Name ?? "Affinity"}")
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
        batchGrid = grid;
        readRetryUntil = 0;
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
        nextUpdate = Environment.TickCount64 + Settings.StartDelayMs;
        Show(summary);
        if (Settings.StartDelayMs == 0) RunReadyPhases();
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
        if (!memory.IsStashStillOpen(current, currentInventories.Stash, marker))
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
                    arrowStableAfter = now + Settings.ArrowSettleMs;
                }
                nextUpdate = now + Settings.ConfirmationPollMs;
            }
            return;
        }
        if (batchGrid == null || !memory.TryProbePlannedSlot(inventories.Main, batchGrid, item, out var probe))
        {
            WaitForStashRead(now, waiting);
            return;
        }
        readRetryUntil = 0;
        if (phase == Phase.Confirm)
        {
            ConfirmTransfer(probe, order, now);
            return;
        }
        if (probe.State != PlannedSlotState.Present || probe.Count != item.Count)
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
                ClickDestination(order, now);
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
                nextUpdate = Environment.TickCount64 + Settings.TabMoveDelayMs;
                if (Settings.TabMoveDelayMs == 0) ClickDestination(order, now, freshlyLocated: true);
                return;
            }
        }
        if (phase == Phase.Locate)
        {
            if (!plannedSlots.TryGetValue(item.Address, out slot) || !memory.MatchesSlot(frame, slot, item.Address))
            {
                var target = new Dictionary<nint, int[]> { [item.Address] = item.Cells };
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
            nextUpdate = Environment.TickCount64 + Settings.MoveDelayMs;
            status = $"Transferring {item.Name} · {moved} moved";
            if (Settings.MoveDelayMs == 0) ClickItem(order);
            return;
        }

        ClickItem(order);
    }

    private void ClickDestination(TransferOrder order, long now, bool freshlyLocated = false)
    {
        if (!freshlyLocated && (!memory.TryFindTabHeader(frame, order.Tab!.Name, null, out var freshHeader) || freshHeader != tabHeader))
        {
            SkipTab(order, now);
            return;
        }
        if (!ClientInput.Click(frame.Window, tabHeader.Center, transfer: false))
        {
            Finish($"Stopped because the tab click for {order.Tab!.Name} could not be verified.");
            return;
        }
        phase = Phase.VerifyTab;
        long clickedAt = Environment.TickCount64;
        deadline = clickedAt + Settings.TabConfirmationMs;
        nextUpdate = clickedAt + Settings.ConfirmationPollMs;
    }

    private void ClickItem(TransferOrder order)
    {
        StashItem item = order.Item;
        if (!memory.MatchesSlot(frame, slot, item.Address)
            || !ClientInput.Click(frame.Window, slot.Point, transfer: true, bypassAffinity: order.Tab != null))
        {
            Finish($"Stopped because the click for {item.Name} could not be sent safely.");
            return;
        }
        if (order.Tab == null) verifiedTab = null;
        phase = Phase.Confirm;
        long clickedAt = Environment.TickCount64;
        deadline = clickedAt + Settings.ConfirmationMs;
        nextUpdate = clickedAt + Settings.ConfirmationPollMs;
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
        arrowStableAfter = now + Settings.ArrowSettleMs;
        phase = Phase.VerifyArrow;
        deadline = now + Settings.TabConfirmationMs;
        nextUpdate = now + Settings.ConfirmationPollMs;
        status = $"Opening {order.Tab!.Name} · {moved} moved";
    }

    private void WaitForStashRead(long now, bool waiting)
    {
        if (waiting && now < deadline)
            nextUpdate = now + Settings.ConfirmationPollMs;
        else if (!waiting)
        {
            if (readRetryUntil == 0) readRetryUntil = now + 150;
            if (now < readRetryUntil) nextUpdate = now + Settings.ConfirmationPollMs;
            else Finish("Stopped because the stash or inventory could not be verified.");
        }
        else
            Finish("Stopped because the stash or inventory could not be verified.");
    }

    private void ConfirmTransfer(PlannedSlot probe, TransferOrder order, long now)
    {
        StashItem item = order.Item;
        if (probe.State == PlannedSlotState.Cleared)
        {
            moved++;
            NextItem(now);
            return;
        }
        if (probe.State == PlannedSlotState.Changed || probe.Count > item.Count)
        {
            Finish($"Stopped because {item.Name} shifted in inventory.");
            return;
        }
        if (probe.Count < item.Count)
        {
            RetryOrSkip(order, item with { Count = probe.Count }, now);
            return;
        }
        if (now >= deadline)
        {
            RetryOrSkip(order, item, now);
            return;
        }
        nextUpdate = now + Settings.ConfirmationPollMs;
    }

    private void RetryOrSkip(TransferOrder order, StashItem item, long now)
    {
        if (order.Retries < Settings.TransferRetries)
        {
            pending.Enqueue(order with { Item = item, Retries = order.Retries + 1 });
            NextItem(now);
            return;
        }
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
        var fallback = order.MayFallback ? Settings.FallbackTab(order.Item, order.Tab) : null;
        if (fallback != null && !unavailableTabs.Contains(fallback)) pending.Enqueue(new(order.Item, fallback, false));
        else remaining.Add($"{order.Item.Name}: could not verify tab {order.Tab!.Name}.");
        NextItem(now);
    }

    private void NextItem(long now)
    {
        pending.Dequeue();
        arrowBatches = 0;
        readRetryUntil = 0;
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
        batchGrid = null;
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
        if (ImGui.Begin("AffinityFlow##Status", flags))
        {
            ImGui.TextUnformatted(status);
            foreach (string line in preview) ImGui.TextUnformatted(line);
        }
        ImGui.End();
    }
}
