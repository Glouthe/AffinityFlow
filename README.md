# AffinityFlow

AffinityFlow is a configurable inventory-to-stash transfer plugin for **Path of Exile 2** and [GameHelper2](https://github.com/Gordin/GameHelper2). It helps clear your backpack after farming, using the game's stash affinities and named stash destinations while respecting your item filters.

It began as a GameHelper adaptation inspired by [exCore2/Stashie](https://github.com/exCore2/Stashie) and includes automatic tab discovery, category-specific routing, unique overflow handling, protected inventory spaces and adjustable transfer speeds.

## Installation and updates

1. Open GameHelper and select **Plugins > Add from GitHub**.
2. Paste `https://github.com/Glouthe/AffinityFlow` and click **Add**.
3. Enable **AffinityFlow** and open its settings under **Plugin Settings**.
4. Open your personal stash and inventory in the game. Allow AffinityFlow to detect your stash tabs.

GameHelper identifies Stashie as a conflicting plugin. AffinityFlow can import its old settings when its own settings file does not exist.

Use **Plugins > Check for updates** to install later releases. Compatible packages and version-specific changes are published on the [Releases page](https://github.com/Glouthe/AffinityFlow/releases).

## Hotkeys

| Default key | Action |
| --- | --- |
| `F3` | Start transferring eligible inventory items to the stash. Press again to stop a running transfer. |
| `Shift + F3` | Preview eligible items and their planned routes. |
| `Ctrl + F3` | Manually register the selected stash tab while hovering its name. |
| `Esc` | Stop a running transfer. |

The transfer hotkey is configurable from F1 through F12. The Shift and Ctrl shortcuts use the same configured function key.

## Stash tabs and destinations

AffinityFlow discovers the names and original positions of your personal stash tabs automatically. It preserves their in-game order and excludes unavailable, remove-only and ambiguous duplicate-name tabs.

- If some tab names are hidden, open the side tab list or click **Detect tabs now**.
- Manual registration is available using the tab's name and the Ctrl shortcut.
- The **Registered tabs** section shows detected tabs in order. Remove an individual entry, or clear all registrations and destination assignments. With automatic detection enabled, available tab names will be discovered again.
- When you rename or reorder tabs, check the new detection results and confirm your destination choices.

### Default and custom routing

| Item group | Routing behavior |
| --- | --- |
| Waystones and Tablets | Uses the game's affinity routing through normal Ctrl-click transfers. |
| Currency and other supported categories | Uses game affinities by default, with optional explicit category destinations where available. |
| Jewels | Select a dedicated Jewel tab; choose whether unique jewels also use it. |
| White equipment | Select its own destination independently of magic equipment. |
| Rare equipment | Send it to your configured Rare equipment dump tab. |
| Unique items | Use a configured Unique Collection tab and a separate Unique overflow tab if the collection cannot accept an item. |

An explicit destination uses the verified stash tab and Ctrl+Shift-click to bypass automatic affinity. The plugin can also use direct tab selection and configurable left/right-arrow navigation to reach hidden tabs. Enable **Use dump tab after other affinity failures** if you want eligible failed affinity transfers to fall back to the configured dump tab. Waystones and tablets stay on their affinity route.

## Item filters and protection

Enable or disable each of the 20 selectable item categories independently.

| Group | Categories |
| --- | --- |
| Atlas and league | Waystones, Tablets, Fragments, Breach, Expedition, Ritual, Delirium, Abyss |
| Crafting and socketing | Currency, Essences, Socketables, Gems |
| Equipment and other | Jewels, Flasks and Charms, Relics, White equipment, Magic equipment, Rare equipment, Unique equipment, Other |

Additional filters include:

- **Keep rightmost inventory columns** to protect inventory space reserved for consumables or gear.
- **Transfer unique items (all categories)** and **Keep uniques without a configured destination** to control unique-item routing.
- **Only transfer stackable items** for currency-oriented cleanup.
- **Include** to restrict transfers to matching item names or metadata paths.
- **Keep** to protect matching item names or paths. Separate terms with commas or line breaks.

The preview shortcut lets you inspect the selection and routing before starting a transfer.

## Transfer speed

AffinityFlow creates an inventory transfer plan when the hotkey is pressed. It checks the planned slot and stack as the transfer progresses, advancing as soon as the game confirms each successful move.

Choose a speed preset based on the responsiveness of your client and connection.

| Preset | Intended use |
| --- | --- |
| Turbo | Fast response on a stable, responsive client. |
| Balanced | General-purpose transfers and tab navigation. |
| High latency | Longer confirmation windows for slower connections or clients. |

Fine-tune start delay, item hover delay, confirmation polling, pauses between items, tab hover delay, navigation timeout, arrow settling, and retry count. Item and tab hover delays can be set as low as 0 ms. The failed-transfer timeout can be set as low as 80 ms and successful transfers do not wait for it to expire. Arrow batch size controls the maximum grouped navigation steps toward a destination.

The transfer can be interrupted by the configured key, Esc, other input or when the necessary stash and inventory data cannot be verified. Items that cannot be transferred remain in the inventory and are reported by the plugin. Mouse position restoration is optional.

## Türkçe hızlı başlangıç

GameHelper'da **Add from GitHub** ile kur. Stash ve çantanı aç, yan tab listesinin görünür olduğundan emin ol. Ayarlardan JEWELS, DUMP, Unique Collection ve Unique overflow gibi hedefleri, aktarmak istediğin eşya kategorilerini ve hız profilini seç. `Shift+F3` ile önizle, `F3` ile aktarımı başlat veya durdur.

## Development

Build with the .NET 10 SDK and an extracted GameHelper installation.

```powershell
dotnet build Source/AffinityFlow.csproj -c Release -p:GameHelperRoot="C:/Games/GameHelper"
```

The **Publish release** workflow builds against the selected GameHelper tag and packages the plugin DLL and manifest. Local stash names and player settings are excluded from release packages.

See [GitHub Releases](https://github.com/Glouthe/AffinityFlow/releases) for version history and release-specific changes. This README is the general product and usage guide.
