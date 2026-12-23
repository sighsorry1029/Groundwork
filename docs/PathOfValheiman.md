# Path of Valheiman compatibility

[Back to Groundwork](../README.md)

Groundwork detects Path of Valheiman (PoV) as an optional dependency. It checks the required callback signatures and IL patterns before installing its compatibility hooks. A version number alone neither rejects the adapter nor produces a warning. A failed check still logs the reason, including the callback when applicable, and cancels the installation, removing hooks installed during that attempt.

The cultivation integration was originally checked with PoV **5.1.0** and the Cuttings reward with **6.0.14**. PoV **7.5.3** also supports regrowth bonuses when another player owns the harvested object. Use matching Groundwork and PoV versions on the server and clients.

## Server settings

The four switches in `[99 - Compatibility]` default to `true`. ServerSync applies the server values to everyone. Each player uses their own PoV bonuses. Without PoV these settings have no effect.

| Setting | On | Off |
| --- | --- | --- |
| `RequirePoVToolArea` | A Hoe or Cultivator terrain brush starts at the base radius within the YAML limits. Each 10% tool area bonus unlocks another quarter of the distance to the maximum. | The full YAML range is available. |
| `RequirePoVBroadSowing` | Broad Sowing unlocks batches of up to 25. | Up to 25 plants are available without the node, even at Farming 0. |
| `UsePoVTightBeds` | Tight Beds reduces grid and batch spacing for the player who unlocked it. | Groundwork keeps its usual spacing. PoV still handles crop growth. |
| `RequirePoVCuttings` | The harvester needs Cuttings for Groundwork seed and spore drops. | Groundwork rolls for drops without the node. A zero PoV Cuttings chance still disables them. |

With a 2 m base and a 5 m maximum, the brush stays at 2 m without a bonus. The selectable maximum rises to 2.75, 3.5, 4.25 and 5 m as the bonus increases. Groundwork controls the radius and material cost on managed placements with either setting. PoV keeps its normal terrain variants for other operations, including pickaxe attacks. CraftFrom retains its separate chest access rules.

## Tight Beds

Tight Beds works on the **G** grid even before you unlock Broad Sowing. Once you can plant in batches, **Left Alt + scroll** uses the same spacing. With the default settings, carrots and Magecap both go from 1 m to 0.5 m. A 2 m grid becomes 1 m.

Groundwork applies PoV's `crowding.spacing` to the usual grid and applies `Mass Plant Spacing Factor` once. The step cannot fall below the reduced growth radius or 0.25 m. Vines, plants that need a support and `cultivation.yml` forage keep their usual spacing.

PoV records the planter's bonus on each new crop and checks its growth. Existing healthy plants without that bonus, rocks and walls can still block placement. If PoV's planting or growth hook is unavailable, Groundwork uses normal spacing. Changing the setting never moves existing plants.

## Wild sowing and YAML planting

When the compatibility adapter is active and PlantEverything is absent, PoV's **`[1. Balance] Wild sowing`** setting controls Groundwork's additional Pickable recipes:

| Effective PoV setting | New planting with the Cultivator |
| --- | --- |
| `true` | Enabled species in `cultivation.yml` cost one matching seed or spore each. YAML controls placement restrictions and spacing. |
| `false` | Those additional recipes are hidden and new placement is blocked. Ordinary vanilla crops, saplings and terrain tools keep their existing behavior. |

Wild sowing defaults to `true` in PoV 5.1.0. Groundwork reads PoV's effective setting without rewriting PoV's configuration. PoV 5.1.0 synchronizes this balance setting from the host; dedicated-server operators should set it on the server. Live changes refresh the recipe menu on the next Groundwork update.

PoV's separate `PT_wild_*` planting recipes are suppressed while Groundwork supplies cultivation. They cannot provide a second, cheaper route around YAML costs or restrictions. An empty YAML file or `plantable: false` does not reopen the PoV route. PoV's prefab registration is preserved so this change does not intentionally delete existing PoV plantings. Existing Groundwork plantings also retain their growth, harvested visuals and removal behavior when Wild sowing is switched off. Neither type is converted to the other.

**Wild sowing is a setting, not the Cuttings node.** Groundwork does not require a personal Cuttings unlock to use a recipe. Cuttings controls PoV's seed drops. Players can plant seeds obtained from other players. Turning off Cuttings does not delete seeds players already own.

With Groundwork's `Enable Cultivation YAML` set to `Off`, both sets of forage planting recipes stay hidden even when Wild sowing is enabled. Cuttings uses PoV's usual seed rewards.

If **PlantEverything** is installed, Groundwork's existing PlantEverything handoff takes precedence: Groundwork does not load or generate `cultivation.yml`, and this YAML gate does not take over PoV's recipes. This does not add new PlantEverything–PoV coordination.

## Cuttings seed rewards

For an enabled Groundwork species, compatible Cuttings unlocks the Groundwork seed or spore roll. One successful harvest uses the species' configured chances and the harvester's Farming level. A frozen Farming level of 0 keeps the base chances. A zero PoV Cuttings chance disables the reward. Plantations retains priority for species whose vanilla seed drops it supplies.

With `plantable: false`, or with no entry for the species, Groundwork releases its seed claim and PoV can give its own reward. If Groundwork cannot verify the Cuttings handoff, PoV keeps its own rewards and Groundwork skips recipes that depend on that handoff. Existing seeds keep their prefab IDs.

These are PoV's fallback seed mappings by harvested **item prefab**. PoV may select a registered seedling's ingredient first, including from another mod. The first twelve entries also exist in 5.1.0.

| Harvested item prefab | PoV ingredient prefab |
| --- | --- |
| `Raspberry` | `PT_SeedRaspberry` |
| `Blueberries` | `PT_SeedBlueberry` |
| `Cloudberry` | `PT_SeedCloudberry` |
| `Mushroom` | `PT_SporeMushroom` |
| `MushroomYellow` | `PT_SporeYellowMushroom` |
| `MushroomBlue` | `PT_SporeBlueMushroom` |
| `MushroomJotunPuffs` | `PT_SporeJotunPuff` |
| `MushroomMagecap` | `PT_SporeMagecap` |
| `MushroomSmokePuff` | `PT_SporeSmokePuff` |
| `Thistle` | `PT_SeedThistle` |
| `Dandelion` | `PT_SeedDandelion` |
| `Vineberry` | `PT_SeedVineberry` |
| `Lingonberry` | `PT_SeedLingonberry` (6.0.14) |
| `Fiddleheadfern` | `PT_SporeFiddlehead` (6.0.14) |

These PoV items are useful for identifying existing inventory and native Cuttings rewards. Groundwork's Cultivator recipes automatically use one matching Groundwork or Plantations seed. A `PT_Seed*` or `PT_Spore*` entry in an old `resources` list does not change that cost. Ordinary crops and saplings retain their usual recipes.

### Lingonberry example

```yaml
- prefab: LingonberryBush
  cultivatedGroundOnly: false
  biomes: [DeepNorth]
  spacing: 2
```

This enables planting and seed drops for Lingonberry. The default chances are 1% wild and 0.25% planted, before the Farming multiplier. Wild sowing must be enabled for new planting.

## Other compatibility behavior

- **Progression:** PoV's skill progression policy remains authoritative. Its default `Disable vanilla progression = true` and `Frozen skill level = 0` can reduce Groundwork's other Farming-based bonuses. Groundwork does not substitute saved skill levels or tree levels.
- **Mass and grid planting** follow Groundwork's controls. If Broad Sowing is required, refunding it returns selection to single planting. The G grid remains available. `Mass Planting Enabled` still controls all batches. With PoV's stats API, Groundwork suppresses PoV's own batch input, preview and extra placements. Older versions without the API keep their previous handoff. Without PoV, Farming level determines batch size.
- **Harvesting:** PoV's area-pickup ability handles automatic range harvesting when available. Additional calls from Groundwork's scythe/range harvest or PoV's airborne harvest do not start another area search.
- **Tools:** PoV's scythe radius and pickaxe terrain-prefab selection run before Groundwork's corresponding changes. Node bonuses remain PoV's calculations.
- Explicit `plants.yml` grow times are applied before PoV's growth bonus and Groundwork's effects. With PoV 7.5.3, the wild-regrowth multiplier travels with the picker's harvest request. The object owner records it once after a successful pick. The actual harvest time is preserved, and regrowth, fertilizer and hover text use the same cycle. Older PoV releases that grant the bonus only on locally owned targets retain that behavior.
- **Hives:** Node bonuses and Groundwork effects share production-time and capacity calculations. Winter Hive's biome permission is respected. Builder credit, extra rewards, Hive Chain, Swarm Split and other PoV node behavior remain enabled. Stored honey is preserved when effective capacity decreases.
- **Replanting and hints:** Quick Replant supplies its actual player to Groundwork's planting-skill snapshot. Bed Watch uses Groundwork's remaining-time calculation; only its duplicate timer is suppressed when Groundwork displays one. Other PoV credit/planter text is retained.
- **Biome rules:** Explicit administrator restrictions take precedence over PoV's planting unlock for matching `plants.yml` entries. That unlock is not extended to Groundwork's `cultivation.yml` Pickable recipes.

## Validation scope

For wild regrowth the picker reports their local PoV multiplier. The object owner verifies the sender's character, target, harvest revision and successful pick before applying it. PoV's stats API exposes the local character's tree. The owner cannot independently read another player's tree through that API.

The placement gate covers the normal player planting path. Other mods can supply their own direct placement APIs.

The Mono checks use original game and PoV assemblies to cover configuration transitions, duplicate recipe suppression, existing registration retention, PlantEverything handoff and rollback on an incompatible callback.

`build/Native/Test-PovIntegration.ps1` runs a separate isolated dedicated server with Groundwork, PoV, Jotunn and CraftFrom. It needs the local GameTest runtime, Debug builds of both mods and their test projects, and a `-Plugins` directory containing PoV and Jotunn. The test supplies a local character, PoV stats and aim. It compares the quoted and stored material counts with terrain edits and crop creation, and checks berry harvest rewards. Real input, remote clients and ownership transfer need separate testing.

Before deploying to an existing multiplayer world, verify:

1. Wild sowing on/off on the host, including a client joining after a change and a previously selected recipe.
2. Exact material consumption for single and mass planting with and without sufficient matching seeds; no alternative PoV recipe appears.
3. Existing Groundwork and PoV plantings after save/reload, harvest, removal and network-owner changes.
4. Broad Sowing unlock/refund, simultaneous harvests, and the server's YAML synchronization mode.
