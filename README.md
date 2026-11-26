# Groundwork

Plant crops in rows, grow your own berry bushes and mushrooms, and adjust how much ground your tools cover. As your Farming skill grows, you can plant more at once, grow crops faster, and store more honey in each hive.

![Berry bushes and mushrooms in the Cultivator build menu](https://i.ibb.co/yF4rTrct/plantforagings.png)

*Choose forage plants from the Cultivator menu. Each recipe sets the cost of one planting.*

![Terrain tool range and resource cost in the build panel](https://i.ibb.co/whdVzJdg/Screenshot-2026-06-16-020402.png)

*Check the cost before working a larger patch of ground.*

![Terrain tool grid preview changing as the radius is adjusted](https://i.ibb.co/CKg7BVVh/Video-Project-4.gif)

*Preview the ground your tool will affect before you use it.*

![Terrain grid marking the cells within the selected tool radius](https://i.ibb.co/RT1YXGnY/Video-Project-3-1.gif)

*Use the grid to line up the next pass.*

![Pickaxe digging a wider patch of terrain](https://i.ibb.co/W42y4ZqG/Video-Project-2.gif)

*Adjust the width and depth of a pickaxe strike.*

![Scythe harvesting several mature crops in one swing](https://i.ibb.co/NdWsq8D6/Video-Project-3.gif)

*Sweep a row of ripe crops with the scythe.*

![Beehive hover text showing honey production and time until the next honey](https://i.ibb.co/1tsPyLXh/Screenshot-2026-06-16-020255.png)

*Hover over a hive to check its capacity and the next honey time.*

![Crop hover text showing growth time and active bonuses](https://i.ibb.co/zHfv96hg/Screenshot-2026-06-16-020315.png)

*Check the remaining growth time and any active Farming or pollination bonuses.*

![Groundwork farming bonuses in the field](https://i.ibb.co/ycJdxWfq/Screenshot-2026-06-16-020330.png)

*Nearby beehives can also help harvested forage regrow.*

## Getting started

Install Groundwork and its BepInEx dependency with your Valheim mod manager. For multiplayer, install the same Groundwork version on the host or dedicated server and on every player's client.

Equip a Cultivator and select a crop. Press **G** to snap it to the planting grid at any Farming level. At Farming 20, hold **Left Alt** and scroll to select a batch of five. Every 20 levels unlocks five more, up to 25 at Farming 100.

| Tool | Default controls |
| --- | --- |
| Hoe or Cultivator with a terrain piece selected | **Left Alt + mouse wheel** changes the radius. **G** switches between the placement ghost and the terrain grid. |
| Pickaxe | **Left Alt + mouse wheel** adjusts the size of your primary dig. |
| Scythe | Swing to harvest mature crops and eligible forage within reach. |

Harvest wild berries, mushrooms, and herbs for a chance to find seeds or spores. Your Farming level improves the odds. Groundwork-grown plants can also give seeds at a lower rate. Each forage planting costs one matching seed or spore.

Beehives pollinate nearby crops and regrowing forage during dry daylight. Collect honey regularly for a stronger pollination bonus. Hover over a crop, a foraging target, or a hive to see when it will be ready.

## Settings

Change hotkeys and hover text in `BepInEx/config/sighsorry.Groundwork.cfg`. Each player can set crop, foraging, and beehive hints to `Off`, `Compact`, or `Detailed` independently.

The host or server controls the YAML files in `BepInEx/config/Groundwork/`. Edit `cultivation.yml` for planting recipes, `plants.yml` for crop growth, `pickables.yml` for forage, and `Groundwork.yml` for terrain tools.

Fertilizer is enabled by default for healthy growing plants and regrowing forage. Aim at one target and press the item's hotbar key. It uses only as many items as needed from that stack. Each Pukeberry advances the timer by 16m 40s and each piece of Rotten Meat by 8m 20s. With FineDining installed, Rotten Produce gives 8m 20s and Rotten Food gives 16m 40s. Edit `fertilizer.yml` to change the seconds per item or add item prefab names. Plants must have passed their initial 10-second health check. Forage with a separate regrowth condition, such as vineberries, keeps its normal cycle. Server admins can turn it off with **Enable Fertilizer**.

## Compatibility

> **Path of Valheiman** — Broad Sowing unlocks planting batches up to 25. Wild sowing controls access to the YAML recipes. With compatible Cuttings support, the node unlocks the configured Groundwork seed drops.

**PlantEverything** takes over forage planting, removal, and harvested visuals. Groundwork skips `cultivation.yml`. Grid planting for ordinary crops and saplings, terrain tools, and beehive bonuses remain available.

**Plantations** keeps its own seedlings and adult plants. Its per-species vanilla seed setting takes priority on shared forage.

**CraftFrom** can supply materials from nearby containers for grid planting, mass planting, and Groundwork's forage recipes when its material transaction API is available.

## Guides

- [Settings and YAML examples](https://github.com/sighsorry1029/Groundwork/blob/main/docs/Configuration.md)
- [Path of Valheiman abilities, seed list, and recipes](https://github.com/sighsorry1029/Groundwork/blob/main/docs/PathOfValheiman.md)
