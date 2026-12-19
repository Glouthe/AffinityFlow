using GameHelper.Plugin;
using GameHelper.RemoteEnums;

namespace AffinityFlow;

public enum TransferCategory
{
    Waystones, Tablets, Jewels, Currency, Essences, Gems, Fragments, Breach, Expedition,
    Ritual, Delirium, Abyss, Socketables, FlasksAndCharms, Relics, RareEquipment,
    NormalMagicEquipment, UniqueEquipment, Other, WhiteEquipment, MagicEquipment
}

public sealed class AffinityFlowSettings : IPSettings
{
    internal static readonly TransferCategory[] SelectableCategories =
    [
        TransferCategory.Waystones, TransferCategory.Tablets, TransferCategory.Jewels, TransferCategory.Currency,
        TransferCategory.Essences, TransferCategory.Gems, TransferCategory.Fragments, TransferCategory.Breach,
        TransferCategory.Expedition, TransferCategory.Ritual, TransferCategory.Delirium, TransferCategory.Abyss,
        TransferCategory.Socketables, TransferCategory.FlasksAndCharms, TransferCategory.Relics,
        TransferCategory.WhiteEquipment, TransferCategory.MagicEquipment, TransferCategory.RareEquipment,
        TransferCategory.UniqueEquipment, TransferCategory.Other
    ];
    public int Hotkey { get; set; } = 0x72;
    public int ProtectedColumns = 1;
    public bool ProtectUniques = true;
    public bool TransferUniques = true;
    public bool OnlyStackable;
    public string Include = "";
    public string Protect = "Scroll of Wisdom, Portal Scroll";
    public int StartDelayMs = 0;
    public int MoveDelayMs = 8;
    public int ConfirmationPollMs = 10;
    public int BetweenItemsDelayMs = 0;
    public int ConfirmationMs = 450;
    public int TabMoveDelayMs = 5;
    public int TabConfirmationMs = 900;
    public int ArrowSettleMs = 40;
    public int TransferRetries = 0;
    public bool RestoreCursor = true;
    public List<StashTab> StashTabs = [];
    public bool AutoDiscoverTabs = true;
    public int TabDiscoveryIntervalMs = 500;
    public HashSet<TransferCategory> DisabledCategories = [];
    public Dictionary<TransferCategory, string> CategoryTabs = [];
    public string RareDumpTab = "";
    public string JewelTab = "";
    public bool RouteUniqueJewels;
    public bool UseArrowNavigation = true;
    public int TabArrowBatchSize = 12;
    public string UniqueCollectionTab = "";
    public string UniqueOverflowTab = "";
    public bool DumpFailedAffinities;

    internal void Normalize()
    {
        if (Hotkey is < 0x70 or > 0x7B) Hotkey = 0x72;
        ProtectedColumns = Math.Clamp(ProtectedColumns, 0, 12);
        StartDelayMs = Math.Clamp(StartDelayMs, 0, 250);
        MoveDelayMs = Math.Clamp(MoveDelayMs, 0, 250);
        ConfirmationPollMs = Math.Clamp(ConfirmationPollMs, 5, 150);
        BetweenItemsDelayMs = Math.Clamp(BetweenItemsDelayMs, 0, 250);
        ConfirmationMs = Math.Clamp(ConfirmationMs, 80, 4000);
        TabMoveDelayMs = Math.Clamp(TabMoveDelayMs, 0, 250);
        TabConfirmationMs = Math.Clamp(TabConfirmationMs, 100, 4000);
        ArrowSettleMs = Math.Clamp(ArrowSettleMs, 10, 250);
        TransferRetries = Math.Clamp(TransferRetries, 0, 2);
        TabArrowBatchSize = Math.Clamp(TabArrowBatchSize, 1, 32);
        TabDiscoveryIntervalMs = Math.Clamp(TabDiscoveryIntervalMs, 200, 3000);
        Include ??= "";
        Protect ??= "";
        StashTabs ??= [];
        StashTabs = StashTabs.Where(tab => tab != null && !string.IsNullOrWhiteSpace(tab.Name) && tab.CanReceiveItems)
            .DistinctBy(tab => tab.Name, StringComparer.OrdinalIgnoreCase).OrderBy(tab => tab.Index).ToList();
        DisabledCategories ??= [];
        CategoryTabs ??= [];
        // Older settings used a single category for both normal and magic equipment.
        if (DisabledCategories.Remove(TransferCategory.NormalMagicEquipment))
        {
            DisabledCategories.Add(TransferCategory.WhiteEquipment);
            DisabledCategories.Add(TransferCategory.MagicEquipment);
        }
        if (CategoryTabs.Remove(TransferCategory.NormalMagicEquipment, out string? previousTab))
        {
            CategoryTabs.TryAdd(TransferCategory.WhiteEquipment, previousTab ?? "");
            CategoryTabs.TryAdd(TransferCategory.MagicEquipment, previousTab ?? "");
        }
        RareDumpTab ??= "";
        JewelTab ??= "";
        UniqueCollectionTab ??= "";
        UniqueOverflowTab ??= "";
    }

    internal bool Enabled(TransferCategory category) => !DisabledCategories.Contains(category);

    internal static bool CanChooseCategoryTab(TransferCategory category) => category is not
        (TransferCategory.Waystones or TransferCategory.Tablets or TransferCategory.Jewels
        or TransferCategory.RareEquipment or TransferCategory.UniqueEquipment or TransferCategory.NormalMagicEquipment);

    internal StashTab? FindTab(string name) =>
        StashTabs.FirstOrDefault(tab => tab != null && tab.CanReceiveItems
            && string.Equals(tab.Name, name, StringComparison.OrdinalIgnoreCase));

    internal void RegisterTab(StashTab tab)
    {
        if (!tab.CanReceiveItems) return;
        foreach (var old in StashTabs.Where(old => old.Index == tab.Index &&
            !old.Name.Equals(tab.Name, StringComparison.OrdinalIgnoreCase)).ToArray())
            RemoveTab(old.Name);
        StashTabs.RemoveAll(old => old.Name.Equals(tab.Name, StringComparison.OrdinalIgnoreCase));
        StashTabs.Add(tab);
    }

    internal bool ReplaceDetectedTabs(IReadOnlyList<StashTab> tabs)
    {
        // Duplicate labels cannot identify a destination uniquely. Keep their positions out of the routing list.
        var unique = tabs.Where(tab => tab.CanReceiveItems).GroupBy(tab => tab.Name, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1).Select(group => group.First()).OrderBy(tab => tab.Index).ToList();
        if (StashTabs.OrderBy(tab => tab.Index).SequenceEqual(unique)) return false;
        StashTabs = unique;
        return true;
    }

    internal void RemoveTab(string name)
    {
        bool Same(string value) => value.Equals(name, StringComparison.OrdinalIgnoreCase);
        StashTabs.RemoveAll(tab => Same(tab.Name));
        if (Same(RareDumpTab)) RareDumpTab = "";
        if (Same(JewelTab)) JewelTab = "";
        if (Same(UniqueCollectionTab)) UniqueCollectionTab = "";
        if (Same(UniqueOverflowTab)) UniqueOverflowTab = "";
        foreach (var category in CategoryTabs.Where(pair => Same(pair.Value ?? "")).Select(pair => pair.Key).ToArray())
            CategoryTabs.Remove(category);
    }

    internal void ClearTabs()
    {
        StashTabs.Clear();
        RareDumpTab = JewelTab = UniqueCollectionTab = UniqueOverflowTab = "";
        CategoryTabs.Clear();
    }

    internal StashTab? FirstTab(StashItem item)
    {
        if (item.AffinityOnly) return null;
        string preferred = ConfiguredDestination(item);
        var selected = FindTab(preferred);
        if (selected == null && !string.IsNullOrEmpty(preferred) && item.Rarity == Rarity.Unique)
            return FindTab(UniqueOverflowTab);
        return selected;
    }

    private string ConfiguredDestination(StashItem item)
    {
        if (item.AffinityOnly) return "";
        if (item.IsJewel && (item.Rarity != Rarity.Unique || RouteUniqueJewels) && !string.IsNullOrEmpty(JewelTab)) return JewelTab;
        if (item.Rarity == Rarity.Unique) return UniqueCollectionTab;
        if (item.Rarity == Rarity.Rare && item.IsEquipment) return RareDumpTab;
        return CanChooseCategoryTab(item.Category) && CategoryTabs.TryGetValue(item.Category, out string? destination) ? destination ?? "" : "";
    }

    internal bool DestinationAvailable(StashItem item) => string.IsNullOrEmpty(ConfiguredDestination(item)) || FirstTab(item) != null;

    internal StashTab? FallbackTab(StashItem item, StashTab? first)
    {
        if (item.AffinityOnly) return null;
        var tab = item.Rarity == Rarity.Unique ? FindTab(UniqueOverflowTab)
            : first == null && DumpFailedAffinities ? FindTab(RareDumpTab) : null;
        return tab == first ? null : tab;
    }

    internal void SetSpeedPreset(int preset)
    {
        StartDelayMs = preset == 2 ? 20 : 0;
        MoveDelayMs = preset == 0 ? 0 : preset == 1 ? 8 : 30;
        TabMoveDelayMs = preset == 0 ? 0 : preset == 1 ? 5 : 30;
        ConfirmationPollMs = preset == 0 ? 5 : preset == 1 ? 10 : 30;
        BetweenItemsDelayMs = preset == 2 ? 10 : 0;
        ConfirmationMs = preset == 0 ? 250 : preset == 1 ? 450 : 1500;
        TabConfirmationMs = preset == 0 ? 500 : preset == 1 ? 900 : 1800;
        ArrowSettleMs = preset == 0 ? 20 : preset == 1 ? 40 : 80;
    }

    internal static string[] Terms(string value) =>
        value.Split([',', '\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
}

public sealed record StashTab(string Name, int Index)
{
    internal bool CanReceiveItems => Index >= 0 && !Name.EndsWith("(Unavailable)", StringComparison.OrdinalIgnoreCase)
        && !Name.EndsWith("(Remove-only)", StringComparison.OrdinalIgnoreCase);
}

internal sealed record StashItem(nint Address, string Name, string Path, Rarity Rarity, int Count, bool Stackable, int[] Cells, nint StackAddress = 0)
{
    private static readonly string[] EquipmentFolders =
    [
        "Armours/", "Weapons/", "Quivers/", "Rings/", "Amulets/", "Belts/"
    ];

    private bool Folder(string folder) => Path.StartsWith("Metadata/Items/" + folder, StringComparison.OrdinalIgnoreCase);
    private bool Has(string term) => Path.Contains(term, StringComparison.OrdinalIgnoreCase);
    internal bool IsJewel => Folder("Jewels/");
    internal static bool IsEquipmentPath(string path) => EquipmentFolders.Any(folder =>
        path.StartsWith("Metadata/Items/" + folder, StringComparison.OrdinalIgnoreCase));
    internal bool IsEquipment => IsEquipmentPath(Path);
    internal bool AffinityOnly => Category is TransferCategory.Waystones or TransferCategory.Tablets;

    internal TransferCategory Category
    {
        get
        {
            if (Folder("TowerAugment/") || Folder("Tablets/") || Folder("PrecursorTablets/")) return TransferCategory.Tablets;
            if (IsJewel) return TransferCategory.Jewels;
            if (Folder("Gems/")) return TransferCategory.Gems;
            if (Folder("Flasks/") || Folder("Charms/")) return TransferCategory.FlasksAndCharms;
            if (Folder("Sanctum/") || Folder("Relics/") || Folder("SanctumRelics/")) return TransferCategory.Relics;
            if (IsEquipment) return Rarity switch
            {
                Rarity.Normal => TransferCategory.WhiteEquipment,
                Rarity.Magic => TransferCategory.MagicEquipment,
                Rarity.Unique => TransferCategory.UniqueEquipment,
                Rarity.Rare => TransferCategory.RareEquipment,
                _ => TransferCategory.Other
            };
            if (Folder("MapFragments/") || Folder("Fragments/") || Has("/MapFragment")) return TransferCategory.Fragments;
            if (Folder("Maps/")) return TransferCategory.Waystones;
            if (Folder("Socketables/") || Folder("Runes/") || Folder("SoulCores/") || Has("/CurrencyRune") || Has("/CurrencySoulCore"))
                return TransferCategory.Socketables;
            if (Folder("Essences/") || Has("/CurrencyEssence") || Has("/CurrencyCorruptedEssence")) return TransferCategory.Essences;
            if (Folder("Breach/") || Has("/CurrencyBreach") || Has("/CurrencyCatalyst")) return TransferCategory.Breach;
            if (Folder("Expedition/") || Folder("Expedition2/") || Folder("ExpeditionLogbooks/") || Has("/CurrencyExpedition") || Has("/CurrencyVerisium") || Has("/CurrencyRerollRemnant"))
                return TransferCategory.Expedition;
            if (Folder("Ritual/") || Has("/CurrencyRitual") || Has("/Omen")) return TransferCategory.Ritual;
            if (Folder("Delirium/") || Has("/CurrencyDelirium") || Has("/CurrencySimulacrum") || Has("/CurrencyAffliction")) return TransferCategory.Delirium;
            if (Folder("Abyss/") || Has("/CurrencyAbyss") || Has("/CurrencyDesecrat") || Has("/CurrencyBone") || Has("/AbyssalBenchTicket")) return TransferCategory.Abyss;
            if (Folder("Currency/")) return TransferCategory.Currency;
            return TransferCategory.Other;
        }
    }

    internal bool CanStash(AffinityFlowSettings settings, string[] include, string[] protect, int columns)
    {
        bool Matches(string term) => Name.Contains(term, StringComparison.OrdinalIgnoreCase)
            || Path.Contains(term, StringComparison.OrdinalIgnoreCase);

        return !Path.Contains("Quest", StringComparison.OrdinalIgnoreCase)
            && Path.StartsWith("Metadata/Items/", StringComparison.OrdinalIgnoreCase)
            && settings.Enabled(Category)
            && settings.DestinationAvailable(this)
            && (Rarity != Rarity.Unique || (settings.TransferUniques && (!settings.ProtectUniques || AffinityOnly
                || settings.FirstTab(this) != null || settings.FallbackTab(this, null) != null)))
            && (!settings.OnlyStackable || Stackable)
            && !Cells.Any(cell => cell % columns >= columns - settings.ProtectedColumns)
            && !protect.Any(Matches)
            && (include.Length == 0 || include.Any(Matches));
    }
}
