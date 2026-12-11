# Groundwork configuration

Groundwork keeps its BepInEx settings in `BepInEx/config/sighsorry.Groundwork.cfg` and its YAML files in `BepInEx/config/Groundwork/`. Edit YAML locally in single-player or on the host or dedicated server for a shared world. Use exact prefab names in YAML.

## Cultivator recipes

The server-synced `Enable Cultivation YAML` setting under `4 - Plants and Foraging` defaults to `On`. Switch it off to stop new forage planting and seed drops from `cultivation.yml`. Existing plantings still regrow and can be harvested, and seeds already collected stay in inventories. Switch it back on to apply the current file. Ordinary crops and saplings keep their usual planting rules.

Groundwork reads `cultivation.yml` on the host and generates a default file if it is missing. Files from release 1.1.21 can stay in place. Planting costs one matching seed or spore even if the file lists other `resources`. To carry over development-build edits from `cultivation.v2.yml`, copy the desired entries into `cultivation.yml`. Install the same Groundwork build on the server and all clients so they agree on recipe costs.

```yaml
- prefab: RaspberryBush
  plantable: true
  seedDropChance: 0.01, 0.0025
  cultivatedGroundOnly: true
  spacing: 2
  biomes: [Meadows, BlackForest, Plains]
```

The generated file allows planting in Meadows, Black Forest, and Plains for every species except lingonberry. Lingonberries use `biomes: [DeepNorth]` and `cultivatedGroundOnly: false`. Remove the `biomes` field from an entry to allow planting in any biome.

Each listed species has planting and Groundwork seed drops enabled by default. Set `plantable: false` to turn both off for that species. Omitted species stay disabled. If omitted, `spacing` defaults to 1 metre between plant centres and `cultivatedGroundOnly` defaults to true.

### Seed drops

`seedDropChance` defaults to `0.01, 0.0025` per successful harvest (1% wild, 0.25% Groundwork-planted), before the Farming multiplier. This example enables the optional blue mushroom with a 2% wild chance and the usual planted chance.

```yaml
- prefab: Pickable_Mushroom_blue
  seedDropChance: 0.02, 0.0025
```

The ten active default species and the optional blue mushroom have the following seed mappings. Entries without a mapping, including royal jelly, are skipped individually.

| Harvest | Seed or spore prefab |
| --- | --- |
| Raspberry | `GW_SeedRaspberry` |
| Blueberries | `GW_SeedBlueberry` |
| Cloudberry | `GW_SeedCloudberry` |
| Lingonberry | `GW_SeedLingonberry` |
| Dandelion | `GW_SeedDandelion` |
| Mushroom | `GW_SporeMushroom` |
| Yellow mushroom | `GW_SporeYellowMushroom` |
| Blue mushroom (optional) | `GW_SporeBlueMushroom` |
| Thistle | `GW_SeedThistle` |
| Smoke puff | `GW_SporeSmokePuff` |
| Fiddlehead fern | `GW_SporeFiddlehead` |

Each successful harvest rolls once for one world item, including scythe and area harvests. Set either chance to 0 to disable that source. The synced `Seed Chance Multiplier At Farming 100` scales both probabilities linearly with the harvester's Farming level. With its default multiplier of 2, the chances rise from 1% wild and 0.25% planted at level 0 to 2% and 0.5% at level 100. The final chance caps at 100%.

**With InventorySlots Codex**, open a forage plant to see its bonus seed or spore, or open the seed to find the plant. Hover the harvest arrow or seed icon for the wild and planted chances, the chances at Farming 100, and any PoV Cuttings requirement. The Codex follows the server's active Groundwork rules.

**With Plantations**, its enabled vanilla seed drop takes priority per species. Groundwork uses one of that same Plantations seed as the planting cost. Changing the species' seed setting updates the recipe automatically. Plantations adults keep their own drops. A species whose seed provider cannot be verified or whose seed item is missing receives no Groundwork recipe.

New plantings start empty and must regrow before the first harvest. **Return Planted Forage Seed** under `4 - Plants and Foraging` defaults to `On`. When a planted forage is uprooted or destroyed, one seed or spore of the kind paid for drops at its location. The host's setting at removal time applies, even if the planting recipe has since been disabled. Wild forage, free placements and plantings from builds that did not record the seed cost give no refund. Ordinary harvests still use the configured drop chances.

**With PlantEverything**, Groundwork skips this file, including generation. PlantEverything manages its own bushes and mushrooms. Groundwork's grid and mass planting still work for ordinary crops and saplings. Switching PlantEverything on or off in an existing world does not migrate earlier plantings.

## Farming and harvesting

- **Planting batches.** `Mass Planting Enabled` can be turned off independently of grid snapping. A batch uses the nearest slots first. If a selected slot is blocked, Groundwork skips it without planting a farther slot in its place.
- **Nearby harvest.** Picking forage by hand can also collect nearby eligible targets as Farming increases. The default is `ForagingOnly`. Set `Farming Range Harvest Targets` to `ForagingAndCrops` to include mature crops. The scythe has its own harvest range.
- **Scythe Handle.** The Bog Witch sells the handle after Bonemass by default. In `1 - General`, set `Scythe Handle Required Global Key` to `defeated_dragon` for the vanilla Moder requirement. Groundwork's default is `defeated_bonemass`. See YouAreNotWorthy for per-player progression and additional global keys.
- **Uprooting forage.** The Cultivator menu shows your remove binding (middle click by default). Aim at planted forage and use that binding to uproot it. The same binding uproots wild objects listed in `Natural Pickable Removal Prefabs`. Leave the list empty to allow only planted forage. The default list covers branches, flint, dandelions, mushrooms, and thistles. Wild removal gives no drops and respects placement distance, wards, build restrictions, and ownership. PlantEverything takes precedence over this setting.
- **Nearby materials with CraftFrom.** With its material transaction API, a grid, mass, or Groundwork forage planting waits for access to the containers before any plants appear. Moving or changing the selection or preview cancels a pending click. If a later placement fails, plants already placed still cost materials, stamina, and durability. Ordinary single planting with the grid off keeps its usual material handling.

The Farming entry in the Skills tab shows which Groundwork bonuses are enabled. [Scythe harvest demo](https://i.ibb.co/NdWsq8D6/Video-Project-3.gif) · [Farming screenshot](https://i.ibb.co/ycJdxWfq/Screenshot-2026-06-16-020330.png)

## Growth and respawn

`Deplete Soil On Maturity` is a server-synced setting for crops that need cultivated ground and Groundwork-planted forage with `cultivatedGroundOnly: true`.

| Configuration Manager | Value in the .cfg file | When the plant ripens |
| --- | --- | --- |
| Off (default) | `Off` | The soil stays cultivated. |
| 1×1 | `On` | The root cell turns to dark grass. Existing `On` configurations keep this behavior. |
| 3×3 | `ThreeByThree` | The root cell and up to eight cultivated neighbors turn to dark grass. A neighboring cell stays cultivated if a growing plant, a ripe crop, or Groundwork-planted forage is rooted there. |

In either active mode, a growing crop that needs cultivated soil protects a shared root cell until it matures. You can harvest ripe forage normally. Cultivate its root cell again before it can ripen or accept fertilizer for the next harvest. Its regrowth timer keeps counting while the ground is bare. Wild forage and plants that allow uncultivated ground do not trigger depletion.

Look up prefab names and live values in the generated `plants.reference.yml` and `pickables.reference.yml`. Copy the entries you want to change into the matching override file. Each file starts with a list of entries. With PlantEverything installed, its live times supply the base for Groundwork bonuses unless you override them here.

In `plants.yml`, growth times are in **seconds**. This sets a growth window for beech and changes the allowed biomes for Jotun puffs.

```yaml
- prefab: Beech_Sapling, 3000~5000
- prefab: sapling_jotunpuffs
  biomes: [Mistlands, Meadows]
```

In `pickables.yml`, a respawn override is in **minutes**. Omitting the time keeps the live value. Edible respawning forage qualifies automatically. The default file also registers dandelions and thistles. The four Farming values select the target, enable bonus yield, set its chance at Farming 100, and set the number of extra items.

```yaml
- prefab: Pickable_Dandelion
  farming: [true, true, 0.25, 1]
- prefab: Pickable_Thistle
  farming: [true, true, 0.25, 1]
```

## Beehives and hover text

Each hive uses its builder's Farming level for honey capacity. Harvesting honey raises the recorded level if the harvester's level is higher. Harvesters can earn Farming experience at any level. Existing hives keep their saved level as a starting point. Dismantling and rebuilding a hive starts a new record.

Hives with less overhead cover produce honey faster. With the server setting `Enable Pollination` on (default), each hive can pollinate up to 24 growing plants or regrowing forage within 3 m. Each assigned target adds 20% to honey production speed by default, reaching 5.8× at 24 targets. Servers can adjust this bonus and the plant growth and forage regrowth multipliers separately. Empty hives give plants the strongest growth bonus, which fades as the hive fills.

Bees sleep at night or in wet weather. Pollination pauses, and `Beehive Sleeping Honey Rate` applies once to honey production. Its default is 0.5, including on rainy nights. Set it to 0 to pause honey production during sleep or 1 to keep full speed. When catching up an unloaded hive, Groundwork estimates half the time at full speed and half at the sleeping rate.

Each player can set `Crop Hover Hint`, `Foraging Hover Hint`, and `Beehive Hover Hint` separately. Choose `Compact` for timers and a short hive production summary, `Detailed` for modifiers and explanations, or `Off` to hide Groundwork's details. Growth, respawn, and honey production continue in every mode. `Beehive Pollination Preview` shows the hive's reach and highlights its assigned plants and forage when you hover. [Hive screenshot](https://i.ibb.co/1tsPyLXh/Screenshot-2026-06-16-020255.png) · [Crop timer screenshot](https://i.ibb.co/zHfv96hg/Screenshot-2026-06-16-020315.png)

## Terrain tools

Groundwork fits build descriptions between 10 and 14 points. If the text still overflows at 10 points, the panel grows upward one line at a time. It can gain up to its original height, within the space below the open build menu. Text beyond that limit ends with an ellipsis.

With ValheimCuisine installed, the host creates `BepInEx/config/Groundwork/groundwork.valheimcuisine.yml` if the file is missing when the world opens. It copies the server's current recipes for all six soils, including disabled soils. Each `cost:` takes priority over later Cuisine price changes. Remove a soil's `cost` to follow its live Cuisine price, set `cost: {}` to make it free, or use `cost: !or` to pay with any one of the listed materials. If a Cuisine price contains an unknown item, an invalid amount or duplicate ingredients, Groundwork leaves that soil's `cost` out and reports the reason in the log. A valid YAML cost can supply a recipe even when the Cuisine price is invalid. Cuisine still controls soil availability, effects, mushroom recipes and harvest returns.

New files enable Alt + wheel from 1 to 8 metres for each soil, starting at Cuisine's native radius. G toggles the preview. Larger brushes scale costs by area using the same factors as other Groundwork tools. Use `range: {enabled: false}` for Cuisine's native brush size and preview. Existing files are read as written. To generate a fresh snapshot, move your file out of the configuration folder.

With compatible versions of Groundwork and Cuisine on the server and clients, special soil follows the terrain cells you paint. A different soil replaces just the painted part of a bed. Ordinary cultivation, paths and grass can clear individual cells. A tool that only raises or levels the ground keeps the soil underneath. A crop keeps the soil bonus it received when planted.

When the host opens an existing world, Groundwork reads Cuisine's saved markers using their original radius and placement order. New strokes are saved on terrain tiles. If you later remove Groundwork, Cuisine can still read the old markers and the bonuses on existing crops. It cannot display new cell-based beds or apply their effects to future plantings. Terrain editors that write the paint texture directly can bypass cell tracking.

Groundwork checks Cuisine's soil restrictions at each grid or batch planting position. Cuisine can allow a crop outside its usual biome unless the server sets an explicit biome in `plants.yml`.

`Deplete Soil On Maturity` controls ordinary and compatible Cuisine soils together. It defaults to Off. Choose 1×1 for the root cell or 3×3 to include eligible neighbors. A spent cell loses its soil texture and effect. Its ripe crop can still be harvested. Use ordinary Cultivate on a spent cell to restore the original soil and allow planted forage to regrow. The same stroke turns healthy special soil within its footprint back into ordinary cultivated soil.

`Groundwork.yml` groups settings by tool and action. This example sets the base price of Raise Ground to two stone and allows a radius from 1 to 5 meters. It also increases the digging caps for the Blackmetal Pickaxe.

```yaml
Hoe:
  raise_v2:
    cost:
      Stone: 2
    range:
      enabled: true
      min: 1
      max: 5
      materialCostFactor: 1
      staminaCostFactor: 1
      durabilityFactor: 1

Pickaxe:
  terrainDig:
    range:
      enabled: true
      radiusMax: 1.5
      depthMax: 1.5
      staminaCostFactor: 1
      durabilityFactor: 1

PickaxeBlackMetal:
  terrainDig:
    range:
      radiusMax: 2
      depthMax: 2
```

For a terrain piece, `cost` replaces its material recipe. Use `cost: {}` for a free recipe. Set `range.default` to choose a starting radius within the limits. Cost factors scale the extra materials, stamina, or durability used above the base range. A factor of 0 keeps that cost at its base value.

To pay with **one** of several materials, write `cost: !or` and list each item and its required amount directly beneath it. This example sets the price of the Cultivator's Cultivate action.

```yaml
Cultivator:
  cultivate_v2:
    cost: !or
      Resin: 3
      BoneFragments: 2
      Pukeberries: 1
      RottenMeat: 1
```

Each choice scales with the selected radius. Groundwork first looks for a material you can pay for entirely from your inventory, scanning slots from top left to bottom right. Stacks of the same material count together. If none qualifies, Groundwork checks the choices in YAML order using your inventory and storage accessible to CraftFrom or AzuCraftyBoxes. The storage mod handles withdrawals. The build menu shows the selected material first with a gold border and separates the choices with “or”. If you cannot afford any choice, none is highlighted.

Use positive whole numbers for the amounts. An untagged `cost:` requires every listed material.

A pickaxe starts at ×1. `radiusMax` and `depthMax` cap its radius and depth separately. Only stamina and durability scale. A specific pickaxe inherits omitted fields from `Pickaxe` and can set its own `range.enabled`.

Level Ground uses your standing height. Hold **Shift** as you click to use the height you aim at. This also applies to Paved Road when `Paved Road Smooth Height` is on. [Terrain costs](https://i.ibb.co/whdVzJdg/Screenshot-2026-06-16-020402.png) · [Terrain grid demo](https://i.ibb.co/RT1YXGnY/Video-Project-3-1.gif) · [Pickaxe digging demo](https://i.ibb.co/W42y4ZqG/Video-Project-2.gif)
