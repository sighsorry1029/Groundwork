# Groundwork configuration

Groundwork keeps its BepInEx settings in `BepInEx/config/sighsorry.Groundwork.cfg` and its YAML files in `BepInEx/config/Groundwork/`. Edit YAML locally in single-player or on the host or dedicated server for a shared world. Use exact prefab names in YAML.

## Cultivator recipes

The server-synced `Enable Cultivation YAML` setting under `4 - Plants and Foraging` defaults to `On`. Switch it off to stop new forage planting and seed drops from `cultivation.v2.yml`. Existing plantings still regrow and can be harvested, and seeds already collected stay in inventories. Switch it back on to apply the current file. Ordinary crops and saplings keep their usual planting rules.

On the first enabled start, Groundwork generates `cultivation.v2.yml` if it is missing. The old `cultivation.yml` stays on disk and is ignored, including an old file containing only `[]`. Edit the v2 file on the server. This recipe charges one mushroom spore and 15 resin to plant on cultivated ground in any of the three listed biomes.

```yaml
- prefab: Pickable_Mushroom
  plantable: true
  resources:
    - GW_SporeMushroom, 1
    - Resin, 15
  cultivatedGroundOnly: true
  spacing: 1
  biomes: [Meadows, BlackForest, Plains]
```

Edit the existing entry for a prefab if one is present. `spacing` is the base distance in meters between plant centers and defaults to 1. Recipes require cultivated ground by default. Omit `biomes` to leave the recipe without a biome restriction.

### Seed drops

To give the mushroom above its spore drop, add this line at the same indentation as `resources`. The first probability applies to wild plants and the second to plants placed with Groundwork.

```yaml
  seedDropChance: 0.01, 0.0025
```

Groundwork selects the seed or spore by plant prefab. Changing or reordering planting ingredients leaves the drop unchanged. Omit `seedDropChance` to keep a planting recipe without a Groundwork seed roll. The standalone template enables the ten default species. Blue mushroom is available by uncommenting this optional recipe. Other forage prefabs can have planting recipes without `seedDropChance`. Royal jelly is excluded from seed drops.

```yaml
- prefab: Pickable_Mushroom_blue
  plantable: true
  seedDropChance: 0.01, 0.0025
  resources: ["GW_SporeBlueMushroom, 1", "MushroomBlue, 5"]
  cultivatedGroundOnly: true
  spacing: 1
```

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

**With Plantations**, its enabled vanilla seed drop takes priority per species. On first generation, the recipe uses the corresponding Plantations seed when that setting is on. To switch a species to Groundwork later, turn off its Plantations `Vanilla Seed Drop Enabled` setting and update its explicit YAML ingredient to match. Seed settings can change live, while existing recipe files stay as written. Plantations adults keep their own seed drops.

If Groundwork cannot identify a compatible seed provider when generating the file, the affected recipe starts with `plantable: false`. Choose a seed available on your server before enabling it.

New plantings start empty and must regrow before the first harvest. Uprooting returns no materials. Set `plantable: false` to hide one recipe or use `[]` as the entire file to disable all recipes. Existing plantings keep their harvested visuals.

**With PlantEverything**, Groundwork skips this file, including generation. PlantEverything manages its own bushes and mushrooms. Groundwork's grid and mass planting still work for ordinary crops and saplings. Switching PlantEverything on or off in an existing world does not migrate earlier plantings.

## Farming and harvesting

- **Planting batches.** `Mass Planting Enabled` can be turned off independently of grid snapping. A batch uses the nearest slots first. If a selected slot is blocked, Groundwork skips it without planting a farther slot in its place.
- **Nearby harvest.** Picking forage by hand can also collect nearby eligible targets as Farming increases. The default is `ForagingOnly`. Set `Farming Range Harvest Targets` to `ForagingAndCrops` to include mature crops. The scythe has its own harvest range.
- **Scythe Handle.** The Bog Witch sells the handle after Bonemass by default. Set `Scythe Handle Required Global Key` to `defeated_dragon` for the vanilla Moder requirement. Groundwork's default is `defeated_bonemass`. See YouAreNotWorthy for per-player progression and additional global keys.
- **Removing wild plants.** Enable `Natural Pickable Removal` to permanently uproot allowed wild objects with the Cultivator. The default list covers branches, flint, dandelions, mushrooms, and thistles. Removal gives no drops and respects placement distance, wards, build restrictions, and ownership. PlantEverything takes precedence over this setting.
- **Nearby materials with CraftFrom.** With its material transaction API, a grid, mass, or Groundwork forage planting waits for access to the containers before any plants appear. Moving or changing the selection or preview cancels a pending click. If a later placement fails, plants already placed still cost materials, stamina, and durability. Ordinary single planting with the grid off keeps its usual material handling.

The Farming entry in the Skills tab shows which Groundwork bonuses are enabled. [Scythe harvest demo](https://i.ibb.co/NdWsq8D6/Video-Project-3.gif) · [Farming screenshot](https://i.ibb.co/ycJdxWfq/Screenshot-2026-06-16-020330.png)

## Growth and respawn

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

Hives with less overhead cover produce honey faster. Nearby pollination targets can also boost honey production. Empty hives give plants the strongest growth bonus, which fades as the hive fills. Rain can speed plant growth and forage regrowth while pausing pollination. Night and rain honey production rates are configurable.

Each player can set `Crop Hover Hint`, `Foraging Hover Hint`, and `Beehive Hover Hint` separately. Choose `Compact` for timers and a short hive production summary, `Detailed` for modifiers and explanations, or `Off` to hide Groundwork's details. Growth, respawn, and honey production continue in every mode. `Beehive Pollination Preview` shows the hive's reach and highlights its assigned plants and forage when you hover. [Hive screenshot](https://i.ibb.co/1tsPyLXh/Screenshot-2026-06-16-020255.png) · [Crop timer screenshot](https://i.ibb.co/zHfv96hg/Screenshot-2026-06-16-020315.png)

## Terrain tools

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

A pickaxe starts at ×1. `radiusMax` and `depthMax` cap its radius and depth separately. Only stamina and durability scale. A specific pickaxe inherits omitted fields from `Pickaxe` and can set its own `range.enabled`.

Level Ground uses your standing height. Hold **Shift** as you click to use the height you aim at. This also applies to Paved Road when `Paved Road Smooth Height` is on. [Terrain costs](https://i.ibb.co/whdVzJdg/Screenshot-2026-06-16-020402.png) · [Terrain grid demo](https://i.ibb.co/RT1YXGnY/Video-Project-3-1.gif) · [Pickaxe digging demo](https://i.ibb.co/W42y4ZqG/Video-Project-2.gif)
