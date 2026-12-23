# Groundwork

Bring wild berries and mushrooms back to your farm. Plant in rows, fertilize crops from your hotbar, and let nearby beehives pollinate your fields.

| Seeds and spores | Planting forage |
| --- | --- |
| ![Inventory slots filled with berry seeds, flower seeds, and mushroom spores](https://i.ibb.co/3y7PTrF2/groundworkseeds.png) | <img src="https://i.ibb.co/yF4rTrct/plantforagings.png" width="632" alt="A player planting raspberries beside other forage plants with the Cultivator"> |
| Wild forage can drop seeds or spores.<br>Higher Farming skill improves the odds. | Each planting costs one matching seed or spore.<br>Let it grow before the first harvest. |

| Fertilizing | Harvesting |
| --- | --- |
| ![A player using fertilizer from the hotbar on a planted field](https://i.ibb.co/H0jcH4d/fertilizer.gif) | ![A scythe harvesting several ripe plants in one swing](https://i.ibb.co/NdWsq8D6/Video-Project-3.gif) |
| Aim at a plant or regrowing forage and press the hotbar key.<br>Only the Pukeberries or Rotten Meat needed are used. | Sweep ripe crops and forage with a scythe.<br>Higher Farming levels let you gather nearby forage by hand. |

| Terrain brush | Grid preview |
| --- | --- |
| ![The Hoe's preview changing size as the player adjusts its radius](https://i.ibb.co/CKg7BVVh/Video-Project-4.gif) | ![A terrain grid marking the cells covered by the brush](https://i.ibb.co/RT1YXGnY/Video-Project-3-1.gif) |
| Hold **Left Alt** and scroll to resize a Hoe or Cultivator terrain brush. | Press **G** to switch previews and see which cells the brush covers. |

![A pickaxe digging a larger patch of ground](https://i.ibb.co/W42y4ZqG/Video-Project-2.gif)

*Hold **Left Alt** and scroll to change the size of a pickaxe strike.*

![Cultivate and Raise Ground previews with their material requirements](https://i.ibb.co/whdVzJdg/Screenshot-2026-06-16-020402.png)

*Check the material cost in the build panel before working a larger area.*

![A turnip field with a beehive and its pollination range](https://i.ibb.co/ycJdxWfq/Screenshot-2026-06-16-020330.png)

*Hives pollinate nearby crops and regrowing forage during dry daylight. Collect the honey regularly for the strongest growth bonus.*

![Beehive hover text showing honey storage and time to the next honey](https://i.ibb.co/1tsPyLXh/Screenshot-2026-06-16-020255.png)

*Each hive remembers the highest Farming level of its builder or honey collectors. Higher levels increase its honey capacity.*

![Crop hover text showing remaining growth time beside a beehive](https://i.ibb.co/zHfv96hg/Screenshot-2026-06-16-020315.png)

*Hover over a crop or harvested forage to see its timer and growth bonuses.*

## Getting started

Install Groundwork and BepInEx with your mod manager. In multiplayer, use the same Groundwork version on the host or dedicated server and every player's client.

- **Plant in rows.** Equip the Cultivator, select a plant, and press **G** to snap it to the grid at any Farming level.
- **Plant in batches.** At Farming 20, hold **Left Alt** and scroll to select five plants. Every 20 levels unlocks five more, up to 25 at Farming 100.
- **Uproot forage.** Aim the Cultivator at planted forage and middle-click. By default, it drops the seed or spore you spent planting it.

## Settings

Use Config Manager to change keybindings and hover details, or edit `BepInEx/config/sighsorry.Groundwork.cfg`. The settings screen supports English, Korean, and German.

The host sets forage and seed drops in `BepInEx/config/Groundwork/cultivation.yml`. In the same folder, `fertilizer.yml` sets how much time each item saves. Enable **Deplete Soil On Maturity** to wear out cultivated soil when crops ripen. Till it again for the next planting or forage harvest.

## Compatibility

> With **Path of Valheiman**, Tight Beds lets you plant closer together on the grid. Broad Sowing unlocks mass planting, tool area bonuses widen brushes and Cuttings unlocks seed drops. Server admins can toggle each integration under `99 - Compatibility`. PoV's Wild sowing setting controls forage planting.

- **PlantEverything** handles forage planting, uprooting, and harvested visuals. Groundwork skips `cultivation.yml`. Grid and batch planting still work for ordinary crops and saplings.
- **Plantations** supplies the planting seed for each shared species with its vanilla seed drop enabled.
- **ValheimCuisine** soils support Groundwork's adjustable brush and grid preview. Each painted cell keeps its soil effect until replaced or depleted.
- **CraftFrom** can supply planting materials from nearby containers. Both CraftFrom and **AzuCraftyBoxes** support terrain recipes with a choice of materials.
- With **FineDining**, Rotten Produce and Rotten Food also work as fertilizer.

[Settings and YAML examples](https://github.com/sighsorry1029/Groundwork/blob/main/docs/Configuration.md) · [Path of Valheiman abilities and seed guide](https://github.com/sighsorry1029/Groundwork/blob/main/docs/PathOfValheiman.md)
