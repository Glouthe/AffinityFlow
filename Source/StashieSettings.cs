using GameHelper.Plugin;
using GameHelper.RemoteEnums;

namespace Stashie;

public sealed class StashieSettings : IPSettings
{
    public int Hotkey { get; set; } = 0x72;
    public int ProtectedColumns = 1;
    public bool ProtectUniques = true;
    public bool OnlyStackable;
    public string Include = "";
    public string Protect = "Scroll of Wisdom, Portal Scroll";
    public int StartDelayMs = 20;
    public int MoveDelayMs = 30;
    public int ConfirmationPollMs = 20;
    public int BetweenItemsDelayMs = 5;
    public int ConfirmationMs = 1800;
    public bool RestoreCursor = true;
    public List<StashTab> StashTabs = [];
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
        ConfirmationPollMs = Math.Clamp(ConfirmationPollMs, 10, 150);
        BetweenItemsDelayMs = Math.Clamp(BetweenItemsDelayMs, 0, 250);
        ConfirmationMs = Math.Clamp(ConfirmationMs, 600, 4000);
        TabArrowBatchSize = Math.Clamp(TabArrowBatchSize, 1, 32);
        Include ??= "";
        Protect ??= "";
        StashTabs ??= [];
        RareDumpTab ??= "";
        JewelTab ??= "";
        UniqueCollectionTab ??= "";
        UniqueOverflowTab ??= "";
    }

    internal StashTab? FindTab(string name) =>
        StashTabs.FirstOrDefault(tab => tab != null && tab.Index >= 0
            && string.Equals(tab.Name, name, StringComparison.OrdinalIgnoreCase));

    internal StashTab? JewelDestination(StashItem item) =>
        item.IsJewel && (item.Rarity != Rarity.Unique || RouteUniqueJewels) ? FindTab(JewelTab) : null;

    internal StashTab? FirstTab(StashItem item)
    {
        if (item.UsesMapAffinity) return null;
        return JewelDestination(item) ?? (item.Rarity switch
        {
            Rarity.Rare when item.IsEquipment => FindTab(RareDumpTab),
            Rarity.Unique => FindTab(UniqueCollectionTab),
            _ => null
        });
    }

    internal StashTab? FallbackTab(StashItem item, StashTab? first)
    {
        if (item.UsesMapAffinity) return null;
        var tab = item.Rarity == Rarity.Unique ? FindTab(UniqueOverflowTab)
            : first == null && DumpFailedAffinities ? FindTab(RareDumpTab) : null;
        return tab == first ? null : tab;
    }

    internal void SetSpeedPreset(bool fast)
    {
        StartDelayMs = fast ? 0 : 20;
        MoveDelayMs = fast ? 10 : 30;
        ConfirmationPollMs = fast ? 10 : 20;
        BetweenItemsDelayMs = fast ? 0 : 5;
    }

    internal static string[] Terms(string value) =>
        value.Split([',', '\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
}

public sealed record StashTab(string Name, int Index);

internal sealed record StashItem(nint Address, string Name, string Path, Rarity Rarity, int Count, bool Stackable, int[] Cells)
{
    private static readonly string[] EquipmentFolders =
    [
        "Metadata/Items/Armours/", "Metadata/Items/Weapons/", "Metadata/Items/Quivers/",
        "Metadata/Items/Rings/", "Metadata/Items/Amulets/", "Metadata/Items/Belts/"
    ];

    internal bool IsJewel => Path.StartsWith("Metadata/Items/Jewels/", StringComparison.OrdinalIgnoreCase);
    internal bool UsesMapAffinity => Path.StartsWith("Metadata/Items/Maps/", StringComparison.OrdinalIgnoreCase);
    internal bool IsEquipment => EquipmentFolders.Any(folder => Path.StartsWith(folder, StringComparison.OrdinalIgnoreCase));

    internal bool CanStash(StashieSettings settings, string[] include, string[] protect, int columns)
    {
        bool Matches(string term) => Name.Contains(term, StringComparison.OrdinalIgnoreCase)
            || Path.Contains(term, StringComparison.OrdinalIgnoreCase);

        return !Path.Contains("Quest", StringComparison.OrdinalIgnoreCase)
            && Path.StartsWith("Metadata/Items/", StringComparison.OrdinalIgnoreCase)
            && (!settings.ProtectUniques || Rarity != Rarity.Unique
                || settings.JewelDestination(this) != null
                || settings.FindTab(settings.UniqueCollectionTab) != null || settings.FindTab(settings.UniqueOverflowTab) != null)
            && (!settings.OnlyStackable || Stackable)
            && !Cells.Any(cell => cell % columns >= columns - settings.ProtectedColumns)
            && !protect.Any(Matches)
            && (include.Length == 0 || include.Any(Matches));
    }
}
