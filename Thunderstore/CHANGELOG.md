# Changelog

## 1.2.6

Update Groundwork on the server and all clients.

### Path of Valheiman

- Tight Beds now lets you plant closer together on Groundwork's grid. At default settings, carrots and Magecaps both use 0.5 m spacing instead of 1 m. You can use the G grid before unlocking Broad Sowing. Mass planting uses the same spacing.
- Added `UsePoVTightBeds` under `99 - Compatibility`. This server setting defaults to on. Turn it off to keep Groundwork's usual spacing. Vines, plants that need support and forage from `cultivation.yml` keep their usual spacing either way.
- If spacing changes while CraftFrom is fetching materials, Groundwork cancels the remaining placements.

## 1.2.5

### Path of Valheiman

- Added three server settings under `99 - Compatibility`. All default to on and only apply when Path of Valheiman is installed.
- `RequirePoVToolArea` keeps the hoe and cultivator at their base terrain radius until you gain a tool area bonus. Each 10% unlocks a quarter of the distance to the configured maximum. Turn it off to use the full range.
- `RequirePoVBroadSowing` requires Broad Sowing for mass planting. Turn it off to plant up to 25 at once without the node. The main mass planting setting still applies.
- `RequirePoVCuttings` requires Cuttings for Groundwork seed and spore drops. Turn it off to skip the node requirement. A zero Cuttings chance in Path of Valheiman still disables the drops.
- Groundwork now controls the brush radius and material cost for managed terrain edits, including those paid for through CraftFrom. Path of Valheiman still handles pickaxe bonuses.
- Updated the bundled ServerSync library for Valheim 1.0.32. Update Groundwork on the server and all clients.

## 1.2.4

### Path of Valheiman

- Restored Cuttings seed drops and Groundwork's Cultivator recipes with Path of Valheiman 7.5.3. Update Groundwork on the host or dedicated server and all clients.
- Wild forage now receives the picker's regrowth bonus once per successful harvest, even when another player owns the object. Duplicate or delayed requests cannot apply the bonus again.

### Beehives

- Bees pause pollination at night and in wet weather. A single `Beehive Sleeping Honey Rate` replaces the separate night and rain settings. The default is 50% honey production, even on rainy nights. Hover over a hive to see the sleep multiplier.
- Each hive can pollinate up to 24 targets within 3 m. Use the new server setting `Enable Pollination` to turn pollination off if you previously set the radius or target limit to zero.
- The default honey production bonus per pollinated target increased from 10% to 20%. Existing configured values still apply.

### Planting configuration

- New `cultivation.yml` files show all planting and seed drop settings for each species. The default planting biomes are Meadows, Black Forest and Plains, except for lingonberries, which require the Deep North. Existing files keep their rules. Omit `biomes` to allow planting anywhere.
- Moved the explanation of planting and growth biome differences to the top of `plants.reference.yml`. To change only growth time, copy just the prefab line into `plants.yml`.

## 1.2.3

- Reduced the default grid and mass planting spacing for Magecaps from 1.6 m to 1 m so their rows line up with Jotun Puffs. Your `Mass Plant Spacing Factor` still applies. Other plants keep their existing spacing.

## 1.2.2

- Fixed single planting with CraftFrom. You can now plant blueberry bushes and other forage one at a time with the grid on or off. This also fixes single crops planted with the grid on.
- If you change the planting count while waiting for seeds from a chest, the pending placement is canceled without spending any seeds.

## 1.2.1

- Fixed mass planting with CraftFrom when using seeds from your inventory. Clicking could rotate the planting preview and leave the ground empty. Moving your aim or rotating the grid while waiting for materials from a chest cancels the pending placement.

## 1.2.0

### Updating from 1.1.21

- Updated terrain tools and soil depletion for Valheim 1.0.30 and its snow system. Install Groundwork 1.2.0 on the host or dedicated server and on every client.
- Keep your existing `cultivation.yml`. Each listed, supported forage now costs one matching seed or spore to plant. Older `resources` lists are ignored. If you used a development build with `cultivation.v2.yml`, copy the entries you want into `cultivation.yml`.
- The Cultivator can now uproot wild objects listed in `Natural Pickable Removal Prefabs`. Empty the list to allow uprooting only planted forage. If you customized `Scythe Handle Required Global Key`, reapply it under `1 - General`.

### Farming and forage

- Harvest berries, mushrooms, and other forage for a chance to find seeds or spores. Ten species are enabled in a fresh configuration, with blue mushrooms available as an optional entry. Default chances per harvest are 1% for wild forage and 0.25% for planted forage. Both double at Farming 100 by default. Set `plantable: false` to disable planting and seed drops for one species, or turn off `Enable Cultivation YAML` for all species.
- Uprooting or destroying planted forage drops the seed spent planting it by default, including seeds spent during batch planting. The host can disable this with `Return Planted Forage Seed`. Free placements and older plantings with no recorded seed cost give no refund. The Cultivator menu now shows the uproot control.
- Use Pukeberries or Rotten Meat from the hotbar to advance plant growth or forage regrowth. Each use spends only as much of the selected stack as needed. Fertilizer is enabled by default. Set the time saved per item in `fertilizer.yml`, which also includes FineDining's Rotten Produce and Rotten Food.
- Enable `Deplete Soil On Maturity` to turn the root cell or an eligible 3×3 area into dark grass when a crop or planted forage ripens. Harvest the ripe plant as usual, then till again for the next planting or forage harvest. Regrowth time continues to count on spent soil. Overdue forage now shows that a regrowth check is pending until it can actually be picked.
- Beehives remember the highest Farming level of their builder or honey collectors until dismantled. Removed the separate rain bonuses for crop growth and forage regrowth. Rain still affects honey production and pollination.

### Terrain tools and mod compatibility

- Terrain recipes accept `cost: !or` for alternative materials. Groundwork uses the first fully affordable material in inventory slot order, then checks accessible CraftFrom or AzuCraftyBoxes storage if needed. The build panel puts the selected material first with a gold border. Compatible CraftFrom versions can also supply grid, batch, and forage planting.
- ValheimCuisine special soils now support the adjustable brush and grid preview. Replace or deplete individual cells, including on tessellated terrain. Cultivating a spent cell restores its special soil. On first generation, `groundwork.valheimcuisine.yml` copies Cuisine's active soil costs for the host to customize. Keep Groundwork installed to use newly painted cell-based beds.
- With compatible Path of Valheiman versions, Cuttings unlocks Groundwork's seed roll for supported forage and Wild sowing controls planting. Plantations can supply its own seed for a shared species. Compatible InventorySlots versions can show which forage drops a seed and the wild and planted chances in the Codex.
- Added built-in German translations and localized Configuration Manager settings in English, Korean, and German. Terrain controls now show the radius beside the wheel shortcut, and long build descriptions expand upward as needed.

## 1.1.21

- Reduced the standing-height and Shift+Click guidance above the build panel from a fixed font size of 16 to 12 for a more compact display while using Level Ground or Paved Road.
- Updated the package's BepInEx dependency to `5.4.2360`.

## 1.1.20

- With the Path of Valheiman compatibility adapter active, PoV's **Wild sowing** setting now controls new planting from Groundwork's `cultivation.yml`. When enabled, YAML defines the recipes, material costs, biome restrictions and spacing. When disabled, those additional recipes are hidden and new placement is blocked; existing plantings retain their growth and removal behavior. Ordinary crops and saplings are unaffected.
- Suppressed PoV's separate `PT_wild_*` planting route while Groundwork handles cultivation, including stale selections, so its one-item fallback cannot bypass YAML costs. Existing PoV prefab registration is preserved. PlantEverything's existing handoff still takes precedence and keeps Groundwork's cultivation inactive.
- Read PoV's effective Wild sowing setting without changing its configuration, with live recipe-menu updates. In PoV 5.1.0 this setting defaults to true and follows the host/server configuration. This is separate from the **Cuttings** node, which supplies seed drops.
- Kept existing YAML files and recipe costs unchanged. PoV seeds are **not added automatically**: add the desired seed or spore prefab explicitly to `resources`. Added a dedicated [Path of Valheiman compatibility guide](https://github.com/sighsorry1029/Groundwork/blob/main/docs/PathOfValheiman.md) with all 12 PoV 5.1.0 seed mappings and YAML examples. Lingonberry and Fiddlehead fern have no matching PoV seed in that version, so their costs remain administrator-defined.
- Removed warnings caused only by a different PoV version number. Compatibility still requires the callback signatures and IL patterns to match; actual installation failures retain warnings and roll back the attempted hooks. Matching structure is not a guarantee of unchanged behavior in future versions.
- Preserved the existing Broad Sowing mass/grid controls, key hints, harvesting, growth and hive coordination. Use the same mod versions on the server and clients.

## 1.1.19

- With Path of Valheiman's supported public stats API, the active **Broad Sowing** ability now unlocks Groundwork mass planting at 5/10/15/20/25 plants instead of using Farming level. Selection starts at single planting, and losing the ability returns it to single planting. Without PoV, the existing Farming-level requirements are unchanged.
- Kept Groundwork's Alt + mouse wheel controls (or the configured modifier), G grid toggle, planting previews, and piece-description/key hints. Grid planting remains available without Broad Sowing; locked hints now identify the required ability. PoV's own mass-plant input, preview and additional placements yield to Groundwork to avoid duplicate batches. Its width/length settings are not imported, and Groundwork's `Mass Planting Enabled` setting still disables multi-plant placement.
- Left the remaining PoV harvesting, growth, regrowth, hive and progression compatibility unchanged. PoV releases without the public stats API retain the previous planting handoff.
- Updated the release manifest helper to read UTF-8 explicitly, preserve literal file paths, and write UTF-8 without a BOM.

## 1.1.18

- Added optional compatibility with Path of Valheiman. Compatibility is selected by callback signatures and IL patterns, not an exact version number. PoV 5.0.4 is the reviewed reference; other versions receive a diagnostic warning and the same structural checks. A failed check rolls back the adapter hooks instead of leaving a partial integration. Matching structure does not guarantee unchanged behavior in newer PoV versions.
- Coordinated mass planting and area harvesting to avoid overlapping actions and nested range searches, including airborne harvesting. PoV's scythe-radius and pickaxe terrain-prefab changes run before Groundwork's corresponding changes.
- Applied explicit `plants.yml` growth times before PoV and Groundwork growth bonuses. PoV wild-regrowth bonuses now use a per-cycle rate alongside Groundwork's timers instead of backdating the harvest timestamp; PoV's existing owner eligibility is unchanged, and previously backdated timestamps are not migrated.
- Combined hive production speed and capacity calculations with PoV's node bonuses, respected Winter Hive biome permissions, and retained stored honey when effective capacity decreases. PoV's builder credit, extra rewards, and hive node behavior remain enabled.
- Preserved the planting player's Farming snapshot during Quick Replant and coordinated Bed Watch's timer with Groundwork's hover modes and remaining-time calculation. Explicit administrator biome restrictions remain enforced for matching Plant entries.
- Kept PoV's progression policy and cultivation recipes unchanged. Its default frozen vanilla skill level can still reduce Farming-based bonuses. Groundwork's `cultivation.yml` remains active unless PlantEverything is installed. Use the same mod versions on the server and clients; PoV is optional and is not bundled.

## 1.1.17

- Changed the default `LingonberryBush` recipe to `cultivatedGroundOnly: false`, allowing planting on uncultivated ground in Deep North. The Deep North biome restriction, resource costs, and 2-metre spacing are unchanged.
- Existing `cultivation.yml` files are preserved. To apply this change, set `cultivatedGroundOnly: false` in your existing `LingonberryBush` entry, including entries copied from the 1.1.16 instructions. Alternatively, stop the game/server, back up and rename the file, then restart to regenerate the defaults and reapply any custom recipes. In multiplayer, update the server's file. Groundwork's cultivation settings remain inactive while PlantEverything is installed.

## 1.1.16

- Added automatic compatibility with PlantEverything. Groundwork now loads alongside it and leaves Cultivator recipes, planting conditions, removal, and harvested visuals to PlantEverything. Groundwork's `cultivation.yml` and natural Pickable removal settings are ignored while PlantEverything is installed; existing files are preserved.
- Kept Groundwork's terrain tools, Farming effects, pollination, rain bonuses, and beehive features active. PlantEverything's live growth/respawn times remain the base unless explicitly overridden in Groundwork's `plants.yml` or `pickables.yml`.
- Unified crop and Pickable timers under Groundwork's `Off`, `Compact`, and `Detailed` hover settings without changing PlantEverything's saved settings, preventing duplicate or inaccurate timers.
- Compatibility assumes the same mod combination on the server and clients. Existing Groundwork plantings are not migrated; grid/mass planting still supports ordinary Plant crops and saplings, but not PlantEverything's additional Pickable bushes and mushrooms.

**Adding the Lingonberry recipe introduced in 1.1.15:** Updating Groundwork does not merge new recipes into an existing `BepInEx/config/Groundwork/cultivation.yml`. Without PlantEverything installed, use either of these methods:

- Paste the entry below into `cultivation.yml` as another top-level list item. If the file contains only `[]`, replace it with this entry. Do not add a second `LingonberryBush` entry if one already exists.
- To regenerate the latest defaults, stop the game/server, back up and rename the existing `cultivation.yml`, then restart. Groundwork creates a new file with the Lingonberry recipe included. Regeneration uses the default recipes, so retain your backup if you have custom settings to reapply.

In multiplayer, edit or regenerate the server's file; in single-player, use your local file. These instructions apply only without PlantEverything: while it is installed, Groundwork neither applies nor regenerates `cultivation.yml`.

```yaml
- prefab: LingonberryBush
  plantable: true
  resources:
    - Lingonberry, 30
    - RottenMeat, 15
  cultivatedGroundOnly: true
  biomes: [DeepNorth]
  spacing: 2
```

## 1.1.15

- Added `LingonberryBush` to the default `cultivation.yml` recipes. Each planting costs 30 Lingonberry and 15 Rotten Meat, requires cultivated ground in Deep North, and uses 2-metre spacing.
- Existing `cultivation.yml` files are preserved; add the Lingonberry recipe manually to enable it in an existing configuration.
- Updated the package's BepInEx dependency to `5.4.2351`.

## 1.1.14

- Removed the extra blank line between vanilla piece descriptions and Groundwork terrain-tool hints for a more compact build panel.
- Consolidated terrain grid placement state into the existing click context, preserving preview positions, per-click consumption, and placement costs.
- Reduced repeated cultivation-rule and prefab-name lookups while preserving planting eligibility, biome restrictions, and live configuration updates.
- Simplified beehive night/rain hover text composition and removed its temporary list allocation without changing displayed text or production behavior.

## 1.1.13

- Fixed dedicated-server harvest bookkeeping using an uninitialized remote `Player.Skills` instance, which could store Farming level 0 and emit a misleading Farming level 1 message even though the harvesting character retained their real level. Pickable and beehive requests now carry the acting character's Farming level and bind it to that character's current network owner.
- Added owner-authoritative request revisions and bounded honey-harvest acknowledgements so duplicate, delayed, stale, wrong-character, and wrong-owner requests cannot overwrite Farming snapshots, award honey experience twice, or repeat item creation. Existing low snapshots are replaced by the next successful attributable harvest; character skill saves and existing configuration remain unchanged.
- Prevented ZenBeehive compatibility bookkeeping from attributing a honey decrease across a hive ownership transition to the observing local player.

## 1.1.12

- Added the server-synced `Farming Range Harvest Targets` setting. The default `ForagingOnly` behavior is unchanged, while `ForagingAndCrops` extends Farming-scaled nearby harvesting to mature crops produced by Plant prefabs.
- Added opt-in Cultivator removal of natural Pickables through a server-synced prefab allowlist. The default list covers branches, flint, dandelions, mushrooms, and thistles; removal keeps Valheim's normal placement, ward, ownership, and distance checks and grants no items.
- Added the server-synced `Scythe Handle Required Global Key` setting. Groundwork now defaults the Bog Witch's `ScytheHandle` sale requirement to `defeated_bonemass` instead of Vanilla's `defeated_dragon`, while retaining Valheim's `ZoneSystem.GetGlobalKey` query so YouAreNotWorthy can apply per-player progression and provide discovery of additional global keys.

## 1.1.11

- Prevented the Plant progress checkpoint patch from calling Unity component APIs on an already destroyed `ZNetView` during zone unloading, avoiding the resulting Groundwork `NullReferenceException` while preserving checkpoints for live Plants.

## 1.1.10

- Added independent client-only `Off`, `Compact`, and `Detailed` hover-hint modes for growing crops, picked respawning forage targets, and beehives. These settings affect display only; growth, respawn, pollination, honey production, Farming effects, and forage proxy target discovery remain active.
- Replaced `Beehive Hover Explanation` with `Beehive Hover Hint`; existing values are not migrated.
- Fixed `LiberationSans SDF` missing-font warnings from pickaxe terrain-change text, the mass-planting limit label, and mouse-wheel key-hint separators by assigning the Valheim HUD font before activation.
- Fixed interrupted mass-planting batches leaving confirmed placements unpaid when another callback throws; completed placements now consume their corresponding resources, stamina, and tool durability without hiding the original error.
- Limited pickaxe terrain input updates to the local player and reduced repeated placement-ghost reflection in frequently executed placement paths.
- Restored BepInEx's original `SaveOnConfigSet` value when Groundwork initialization fails, while preserving the existing startup order and error propagation.
- Added repeatable compatibility checks against the original Valheim client and dedicated-server assemblies and the game's Unity Mono runtime.

## 1.1.9

- Updated Groundwork for Valheim 1.0.12's `PlayerProfile.s_bypassCheatChecks` field-to-property change, fixing repeated `MissingFieldException` failures when using the Hoe or Cultivator with Groundwork placement features.
- Initialized the terrain range and aimed-height TMP labels only after assigning Valheim's HUD font, preventing missing `LiberationSans SDF` warnings.

## 1.1.8

- Updated Groundwork for Valheim 1.0.7, including original game assembly references, current method signatures, hover offsets, input paths, and cached access to required non-public members.
- Updated the embedded ServerSync implementation for Valheim 1.0.7, preserving synchronized configuration initialization, administrator checks, version checks, and connection message ordering.
- Preserved adjusted hoe and pickaxe terrain operations across network ownership boundaries using a validated, versioned settings extension without mutating shared vanilla prefab settings.
- Updated mass planting for the new placement API, build statistics, Deep North snow restrictions, cheated-placement attribution, and global durability scaling.
- Prevented the Farming tooltip's custom layout from leaking into other reused Valheim 1.0.7 tooltip views.
- Updated the required BepInExPack Valheim dependency to 5.4.2350.

## 1.1.7

- readme change

## 1.1.6

- Standardized local Debug deployment on `DeployToGame=true`, copying only the final merged plugin DLL after successful compilation and merging. An unconfigured deployment destination now fails explicitly.
- Restored automatic manifest version updates and Thunderstore/Nexus ZIP packaging for ordinary Release builds, matching Mod Release Manager's ZIP-watching workflow. Debug builds do not create release packages or update the manifest.
- Updated build instructions to distinguish local game testing from Release packaging and automatic site publishing. No gameplay changes in this release.

## 1.1.5

- Added server-synced `cultivation.yml` recipes for planting respawning berry bushes, mushrooms, Dandelion, Thistle, SmokePuff, and Fiddlehead with configurable costs, spacing, cultivated-ground requirements, and EWD-aware placement biomes.
- Extended single, grid, and mass planting to configured Pickables. New plantings start empty, remember the planter's Farming level for their first respawn cycle, and can be uprooted with the Cultivator without returning materials or harvesting their contents.
- Added fixed harvested remnants for supported respawning Pickables and persistent vanilla fern foliage for Groundwork-planted Fiddlehead. Disabling a recipe preserves existing plantings and these visuals.
- Declared PlantEverything incompatible: BepInEx now skips loading Groundwork when both mods are installed.
- Changed mass planting to process slots nearest to the player first, with matching preview and placement order. Material, stamina, and durability limits select the nearest slots; invalid selected slots are skipped without extending the batch to farther slots.
- Positioned the Farming skill tooltip beside the Skills panel, aligned with its row and kept within screen bounds, while preserving existing tooltip text.
- Added native mouse-wheel icons to tool hints and descriptions, plus a default-on client setting, `Terrain Height Hint`, for standing-height and Shift+Click guidance above the build panel. This setting is independent of Tool HUD; Paved Road guidance requires Paved Road Smooth Height.
- Reduced repeated key-hint layout work, placement-preview allocations, and duplicate terrain-preview searches; simplified placement context and growth-rule normalization.
- Fixed failed growth-rule applications causing later attempts with the same YAML, or a return to the last successfully applied YAML, to be skipped. Runtime application failures are logged separately from validation failures and may leave partially updated live state until a subsequent application succeeds.
- Prevented skipped or unchanged beehive extractions from granting Farming harvest rewards; partial extractions grant rewards only for the honey removed.
- Made Release packaging opt-in with `/p:BuildPackages=true`. Normal builds produce the merged DLL without deploying it or rewriting the distribution manifest; local deployment still requires `/p:DeployLocal=true`.
- Existing `cultivation.yml` files are preserved. For configurations from unreleased builds, flatten the old `planting:` wrapper and remove all `pickedVisual:` fields; neither legacy form is migrated or accepted.

## 1.1.4

- Added a Groundwork section to the Farming skill tooltip that preserves existing and third-party text while describing enabled mass-planting, crop-growth, foraging, and beehive-capacity effects alongside bonus-yield behavior for eligible Pickables.
- Added a default-on client setting that shows short, configuration-aware explanations below a beehive's next-honey line for cover, nearby growing targets, and stored-honey growth bonuses.

## 1.1.3

- Removed the world-space post-harvest dot for respawning foraging Pickables while retaining a 0.32 m invisible hover and pollination proxy at the original position; targets without a respawn timer no longer receive a proxy, and natural or PlantEverything visuals remain untouched.

## 1.1.2

- Added a client-side beehive pollination preview with a terrain-following sphere footprint and highlights for assigned Plant and foraging Pickable targets, including active and paused coloring.
- Added small faint-gray post-harvest surface markers and respawn-factor hover details for foraging Pickables whose natural hover target disappears, while preserving natural and PlantEverything visuals and keeping hidden targets discoverable by pollination.
- Made custom circular and square terrain-tool range outlines follow slopes and heightmap seams, with a safe flat fallback.
- Changed the beehive cover honey bonus from a quadratic to a linear curve and raised the new-config default maximum multiplier from x2 to x3 at 0% cover; existing saved values remain unchanged.
- Fixed cover, pollination, night/rain, and loaded/unloaded rate changes retroactively speeding up or slowing down accumulated honey progress; the next-honey hover estimate now uses the same checkpointed progress fraction. Hives without an existing progress checkpoint adopt their current partial timer without legacy conversion, so the first honey time may shift once after upgrading.

## 1.1.1

- Reduced startup log noise by replacing per-prefab warnings for unnamed live Plant biome bits with one Debug summary, while preserving actionable warnings for other reference conflicts.

## 1.1.0

- Added optional Plant biome overrides to `plants.yml`, applying the same allowed-biome list to cultivator placement, mass planting, and planted-crop health checks while leaving other growth requirements unchanged.
- Added Expand World Data compatibility for biome names and effective nature groups, with unresolved custom names safely preserving live restrictions until EWD's synchronized biome map is available.
- Added live Plant growth biome masks to `plants.reference.yml`, including an inline warning when a cultivator placement mask differs from the reported Plant mask.
- Fixed beehive honey, pollination, and rain multiplier changes retroactively rewriting earlier Plant growth or foraging respawn progress; owner-authoritative progress now records loaded and unloaded rate segments and preserves them across zone reloads.
- Updated Plant and Pickable hover countdowns to use the segmented progress calculation.

## 1.0.9

- Added owner-grouped `pickables.reference.yml` and `plants.reference.yml`, with root-sequence `pickables.yml` and `plants.yml` overrides for Pickable respawn/Farming behavior and Plant grow-time ranges under `BepInEx/config/Groundwork/`.
- Registered `Pickable_Dandelion` and `Pickable_Thistle` as default Farming targets with range/scythe harvesting, Farming skill gain, and vanilla bonus-yield rolls.
- Applied growth overrides at runtime without permanently replacing prefab values, preserving live values from mods such as PlantEverything when override fields are omitted.
- Read and validated both Pickable and Plant override files before atomically replacing either in-memory rule set, then server-synced the normalized pair.
- Moved the generated `Groundwork.yml` terrain-tool configuration into `BepInEx/config/Groundwork/`; previous root-level YAML files and the unreleased combined/expanded Growth schemas are not migrated or parsed.
- Preserved native and configured Farming bonus VFX/SFX by supplying an interaction-scoped fallback when a Pickable has an empty `m_bonusEffect`.

## 1.0.8

- Fixed scaled terrain-tool placements so extra stamina and durability costs apply exactly once to the tool that performed the placement.
- Fixed terrain tools resetting to the vanilla radius instead of the configured `range.default`, prevented range-wheel input from also zooming the camera, and bounded oversized grid preview searches with a safe fallback.
- Hardened scalable pickaxe digs so temporary radius and depth changes stay bound to the exact terrain hit and are restored even when spawning fails.
- Fixed pollination catch-up for honey, plant growth, and forage respawn so unloaded time keeps its reduced bonus while loaded bonuses still obey night and rain restrictions.
- Fixed ranged foraging being limited by a fixed collider buffer in dense areas and removed duplicate bonus pickup effects.
- Made plant and forage hover countdowns follow the actual timing calculations and removed the potentially misleading combined speed multiplier.
- Improved mass-planting previews by rejecting overlaps with earlier preview slots, restricting rare placement fallback searches, and avoiding duplicate Grid or Mass instructions in partial key-hint layouts.
- Prevented scythe sweeps from processing the same unhealthy multi-collider crop more than once, improved Jewelcrafting recalculation, and made temporary scythe item-type changes reversible.
- Fixed stale ZenBeehive state after containers close automatically, preventing later inventory actions from being mistaken for a local honey harvest.
- Added comprehensive unload cleanup for configuration, localization, generated UI, previews, Farming state, and compatibility changes.
- Kept normal builds isolated from the live Valheim plugin directory; local deployment now requires explicitly setting `DeployLocal=true`.

## 1.0.7

- Clarified the Farming level 20 mass planting requirement in piece tooltips and build key hints, including live Farming progress, while listing always-available grid planting first.

## 1.0.6

- Fixed first-use mass planting previews stopping at five visible crops when cycling to 10, 15, 20, or 25 before the first placement.
- Reused the original renderer state of Groundwork-hidden placement ghosts when expanding a batch preview, preventing partial `3+2` layouts and repeated empty preview object creation.

## 1.0.5

- Expanded scythe harvesting to modded wild and cultivated pickables by recognizing additional collider layers and Plant-grown prefab relationships, with shared targeting for HarvestSweep compatibility.
- Added AzuCraftyBoxes-compatible resource checks for mass planting while preserving an exact resource recheck before placement.
- Fixed mass planting previews to copy only active plant renderers, preventing hidden mature growth stages from appearing in placement ghosts.
- Added client-controlled pickaxe terrain-dig tooltips showing the configured `x1~xMax` range and directing players to the live key hint.

## 1.0.4

- Improved mass planting persistence and performance by synchronizing the exact planted crop instance, with a compatibility fallback for unusual prefabs.
- Expanded pollination search buffers on demand in unusually dense fields instead of truncating targets at the initial capacity.
- Debounced `Groundwork.yml` hot reloads and simplified internal terrain tool, configuration, and Harmony state handling.

## 1.0.3

- Fixed terrain tool grid preview placement consistency so the terrain operation uses the last visible grid preview position at placement time.
- Removed orange coloring from terrain tool piece tooltip hints for a cleaner white/default tooltip style.

## 1.0.2

- Fixed grid/mass planting persistence by syncing planted crop ZDO positions and reserving batch plant spaces to prevent crops from stacking after reload.
- Disabled beehive pollination at night for both honey rate bonuses and plant/foraging growth bonuses.
- Clarified beehive capacity hover text as Max +N and kept Honey rate wording on the final next-honey line.

## 1.0.1

- Made grid planting always available independently from mass planting, while mass planting still scales by Farming level.
- Added ZenBeehive container compatibility so honey removed from beehive containers counts as Groundwork harvest.
- Minor refactoring and optimizations.

## 1.0.0

- Initial release.
