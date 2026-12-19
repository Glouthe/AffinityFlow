# AffinityFlow

Inventory-to-stash routing for GameHelper 3.0.10. Originally named Stashie, a GameHelper adaptation inspired by [exCore2/Stashie](https://github.com/exCore2/Stashie).

## Install and transfer

Add https://github.com/Glouthe/AffinityFlow in GameHelper's Plugins > Add from GitHub. The new plugin can inherit the settings from the previous Stashie installation when its own settings file does not exist. GameHelper treats the two names as conflicting plugins.

Open your personal stash and inventory. F3 transfers the enabled categories, Shift+F3 previews the item and route list, and F3 or Esc stops a running transfer. The hotkey is configurable.

## Automatic stash tab detection

1. Open your personal stash. AffinityFlow automatically refreshes names and positions from the UI; open the side tab list when the client hides labels.
2. Manual registration is still available: click a tab, hover its name and press Ctrl+F3 (or Ctrl with your configured transfer key).
3. Open AffinityFlow settings and select the registered destination for jewels, rare equipment, unique collection, unique overflow, or optional item categories.
4. In Registered tabs, remove individual names or clear the list to remove all saved names, positions and destination assignments. Tabs appear in the same order as in the game. Unavailable and remove-only tabs are excluded, while the original game indexes are preserved. Use unique tab names. Reordering refreshes positions automatically; a renamed or duplicate destination is marked missing so it can be reassigned.

The game receives normal Ctrl-click for affinity transfers. Maps and tablets always use that route. Explicit destinations use a verified tab and Ctrl+Shift-click. The plugin stops on user input or when inventory/stash verification fails.

## Filters and speed

Toggle 20 item categories individually, including maps, tablets, jewels, currency, gems, fragments, league currencies, socketables, flasks, relics and white, magic, rare or unique equipment. White equipment has a dedicated tab destination. Unique transfer has an independent toggle. Protected inventory columns, name/path exclusions and stackable-only filtering are also available. Category routing uses item metadata paths, e.g. [waystones](https://poe2db.tw/us/Waystone_%28Tier_4%29), [tablets](https://poe2db.tw/Abyss_Tablet) and [runes](https://poe2db.tw/us/Greater_Iron_Rune).

Choose Turbo, Balanced or High latency, or tune item hover, polling, transfer timeout, tab hover, tab timeout, arrow settling and retries individually. The item hover can be 0 ms and a failed-transfer timeout can be as low as 80 ms. A single inventory plan is built on hotkey press. Subsequent transfers probe just the planned slot and stack, rather than describing all inventory items again. The hotkey is latched independently of the render frame and successful transfers advance immediately when the configured delays allow.

## Build

Build with the .NET 10 SDK and an extracted GameHelper installation.

    dotnet build Source/AffinityFlow.csproj -c Release -p:GameHelperRoot="C:/Games/GameHelper" -p:Version=1.1.0

The Publish release workflow builds against the selected GameHelper version and creates a versioned GitHub release. Local game settings are excluded.





