using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using JetBrains.Annotations;
using LocalizationManager;
using ServerSync;
using UnityEngine;

namespace Groundwork;

[BepInPlugin(ModGUID, ModName, ModVersion)]
[BepInDependency(ValheimCuisineCompat.Guid, BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency(PlantEverythingCompatSystem.PluginGuid, BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency(PlantationsSeedCompat.PluginGuid, BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency(PathOfValheimanCompatSystem.PluginGuid, BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency(JewelcraftingGuid, BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency(ZenBeehiveGuid, BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency(ExpandWorldDataGuid, BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency(CraftFromCompatSystem.PluginGuid, BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency(TerrainCostProviders.AzuGuid, BepInDependency.DependencyFlags.SoftDependency)]
public class GroundworkPlugin : BaseUnityPlugin
{
    internal const string ModName = "Groundwork";
    internal const string ModVersion = "1.2.6";
    internal const string Author = "sighsorry";
    private const string ModGUID = $"{Author}.{ModName}";
    private const string JewelcraftingGuid = "org.bepinex.plugins.jewelcrafting";
    private const string ZenBeehiveGuid = "ZenDragon.ZenBeehive";
    internal const string ExpandWorldDataGuid = "expand_world_data";
    private const string TerrainToolsYamlFileName = "Groundwork.yml";
    private const string SyncedTerrainToolsYamlIdentifier = "groundwork_yaml";
    private const float YamlReloadDebounceSeconds = 0.35f;

    internal static readonly string YamlConfigDirectoryPath = Path.Combine(Paths.ConfigPath, ModName);
    private static readonly string TerrainToolsYamlFilePath =
        Path.Combine(YamlConfigDirectoryPath, TerrainToolsYamlFileName);
    private static CustomSyncedValue<string>? _syncedTerrainToolsYaml;
    private static IReadOnlyList<NormalizedTerrainToolConfig> _terrainTools = Array.Empty<NormalizedTerrainToolConfig>();
    private static bool _suppressSyncedYamlChanged;
    private static YamlAuthorityMode _yamlAuthorityMode;
    private int _configurationManagerOrder;

    private readonly Harmony _harmony = new(ModGUID);
    private FileSystemWatcher? _watcher;
    private Coroutine? _yamlReloadCoroutine;
    private bool _terrainFileChanged, _cuisineFileChanged;

    internal static GroundworkPlugin? Instance { get; private set; }

    public static readonly ManualLogSource ModLogger = BepInEx.Logging.Logger.CreateLogSource(ModName);
    internal static readonly ConfigSync ConfigSync = new(ModGUID) { DisplayName = ModName, CurrentVersion = ModVersion, MinimumRequiredVersion = ModVersion };
    internal static PluginSettings Settings { get; } = new();

    internal static IReadOnlyList<NormalizedTerrainToolConfig> TerrainTools => _terrainTools;

    public enum Toggle
    {
        [ConfigChoice("on")] On = 1,
        [ConfigChoice("off")] Off = 0
    }

    public enum HoverHintMode
    {
        [ConfigChoice("off")] Off,
        [ConfigChoice("compact")] Compact,
        [ConfigChoice("detailed")] Detailed
    }

    public enum SoilDepletionMode
    {
        [ConfigChoice("off")] Off = 0,
        [System.ComponentModel.Description("1×1")] On = 1,
        [System.ComponentModel.Description("3×3")] ThreeByThree = 2
    }

    public enum FarmingRangeHarvestTargetMode
    {
        [ConfigChoice("foraging_only")] ForagingOnly,
        [ConfigChoice("foraging_and_crops")] ForagingAndCrops
    }

    public enum TerrainToolRangePreviewMode
    {
        [ConfigChoice("vanilla")] Vanilla,
        [ConfigChoice("grid")] Grid
    }

    private enum YamlAuthorityMode
    {
        LocalFiles,
        SyncedOnly
    }

    public void Awake()
    {
        Instance = this;
        Localizer.Load();

        bool saveOnSet = Config.SaveOnConfigSet;
        Config.SaveOnConfigSet = false;
        try
        {
            PlantEverythingCompatSystem.Initialize(_harmony);
            PlantationsSeedCompat.Initialize();
            Settings.Bind(this);
            _ = ConfigSync.AddLockingConfigEntry(Settings.General.LockConfiguration);
            InitializeSyncedYamlValue();
            ValheimCuisineCompat.Initialize(_harmony);
            PathOfValheimanCompatSystem.Initialize(_harmony);
            GrowthOverrideSystem.Initialize(this, ConfigSync);
            GroundworkConfigLoader.EnsureLocalFileExists(YamlConfigDirectoryPath, TerrainToolsYamlFilePath);
            RefreshYamlAuthorityMode(force: true);

            Assembly assembly = Assembly.GetExecutingAssembly();
            _harmony.PatchAll(assembly);
            CraftFromCompatSystem.Initialize(_harmony);
            TerrainCostProviders.Initialize();

            Config.Save();
        }
        finally
        {
            Config.SaveOnConfigSet = saveOnSet;
        }
    }

    private void Update()
    {
        CultivationSystem.RefreshPlantingAvailability();
    }

    private void LateUpdate()
    {
        SoilDepletion.Flush();
        if (CuisineCells.Active) CuisineCells.Flush();
        else if (ValheimCuisineCompat.Installed) CuisineSoilOverlay.Flush();
    }

    public void OnDestroy()
    {
        RunShutdownStep("Harmony patches", _harmony.UnpatchSelf);
        RunShutdownStep(nameof(SoilDepletion), SoilDepletion.Clear);
        RunShutdownStep(nameof(ValheimCuisineCompat), ValheimCuisineCompat.Shutdown);
        RunShutdownStep(nameof(PlayerPlacePieceGroundworkPatch), PlayerPlacePieceGroundworkPatch.ClearContext);
        RunShutdownStep(nameof(FarmingSkillTooltipPosition), FarmingSkillTooltipPosition.Clear);
        RunShutdownStep(nameof(GrowthOverrideSystem), GrowthOverrideSystem.Shutdown);
        RunShutdownStep(nameof(CultivationSystem), CultivationSystem.Shutdown);
        RunShutdownStep(nameof(CultivatorMenuHint), CultivatorMenuHint.Clear);
        RunShutdownStep(nameof(TerrainCostHud), TerrainCostHud.Clear);
        RunShutdownStep(nameof(PieceDescriptionLayout), PieceDescriptionLayout.Clear);
        RunShutdownStep(nameof(TerrainCostProviders), TerrainCostProviders.Clear);
        RunShutdownStep(nameof(GroundworkSeedItems), GroundworkSeedItems.Shutdown);
        RunShutdownStep(nameof(PlantationsSeedCompat), PlantationsSeedCompat.Shutdown);
        RunShutdownStep(nameof(PickedVisualSystem), PickedVisualSystem.Shutdown);
        RunShutdownStep(nameof(MassPlantingSystem), MassPlantingSystem.Shutdown);
        RunShutdownStep(nameof(CraftFromCompatSystem), CraftFromCompatSystem.Shutdown);
        RunShutdownStep(nameof(TerrainToolRangeSystem), TerrainToolRangeSystem.Shutdown);
        RunShutdownStep(nameof(PickaxeTerrainScalingSystem), PickaxeTerrainScalingSystem.Shutdown);
        RunShutdownStep(nameof(TerrainDigFloatingTextSystem), TerrainDigFloatingTextSystem.Clear);
        RunShutdownStep(nameof(PickableRespawnHoverSystem), PickableRespawnHoverSystem.Shutdown);
        RunShutdownStep(nameof(FarmingSkillSystem), FarmingSkillSystem.Shutdown);
        RunShutdownStep(nameof(HarvestSkillSync), HarvestSkillSync.Shutdown);
        RunShutdownStep(nameof(ZenBeehiveCompatSystem), ZenBeehiveCompatSystem.Shutdown);
        RunShutdownStep(nameof(BeehivePollinationSystem), BeehivePollinationSystem.Shutdown);
        RunShutdownStep(nameof(ScytheHarvestSystem), ScytheHarvestSystem.Shutdown);
        RunShutdownStep(nameof(ScytheHandleUnlockSystem), ScytheHandleUnlockSystem.Shutdown);
        RunShutdownStep(nameof(ScytheToolCompatSystem), ScytheToolCompatSystem.Shutdown);
        RunShutdownStep(nameof(CameraZoomInputSuppressionSystem), CameraZoomInputSuppressionSystem.Shutdown);
        RunShutdownStep(nameof(GroundworkInputIcons), GroundworkInputIcons.Shutdown);
        RunShutdownStep(nameof(Localizer), Localizer.Unload);
        RunShutdownStep("synced YAML state", DisposeSyncedYamlValue);
        RunShutdownStep("YAML file watcher", DisposeWatcher);
        RunShutdownStep(nameof(PlantEverythingCompatSystem), PlantEverythingCompatSystem.Shutdown);
        RunShutdownStep(nameof(PathOfValheimanCompatSystem), PathOfValheimanCompatSystem.Shutdown);
        _terrainTools = Array.Empty<NormalizedTerrainToolConfig>();
        _suppressSyncedYamlChanged = false;
        _yamlAuthorityMode = default;
        if (ReferenceEquals(Instance, this))
        {
            Instance = null;
        }
    }

    private static void RunShutdownStep(string name, Action shutdown)
    {
        try
        {
            shutdown();
        }
        catch (Exception ex)
        {
            ModLogger.LogWarning(
                $"Could not fully clean up {name} while unloading Groundwork: {ex.GetBaseException().Message}");
        }
    }

    internal static void ApplyToObjectDb(ObjectDB objectDb)
    {
        if (objectDb == null)
        {
            return;
        }

        TerrainToolRangeSystem.RestoreObjectDb(objectDb);
        GroundworkSeedItems.EnsureItems(objectDb, ZNetScene.instance);
        bool scytheItemTypesChanged = ScytheToolCompatSystem.ApplyToObjectDb(objectDb);
        TerrainToolRangeSystem.ApplyToObjectDb(objectDb, TerrainTools);
        CultivationSystem.ApplyToObjectDb(objectDb);
        if (scytheItemTypesChanged)
        {
            ScytheToolCompatSystem.NotifyJewelcraftingEffectRecalcIfPresent();
        }
    }

    internal static void TryApplyPendingConfig()
    {
        Instance?.RefreshYamlAuthorityMode();
        GrowthOverrideSystem.RefreshAuthority();
    }

    private void SetupWatcher()
    {
        if (_watcher != null)
        {
            return;
        }

        Directory.CreateDirectory(YamlConfigDirectoryPath);
        _watcher = new FileSystemWatcher(YamlConfigDirectoryPath, "*.yml");
        _watcher.Changed += OnYamlFileChanged;
        _watcher.Created += OnYamlFileChanged;
        _watcher.Renamed += OnYamlFileChanged;
        _watcher.Deleted += OnYamlFileChanged;
        _watcher.IncludeSubdirectories = false;
        _watcher.SynchronizingObject = ThreadingHelper.SynchronizingObject;
        _watcher.EnableRaisingEvents = true;
    }

    private void OnYamlFileChanged(object sender, FileSystemEventArgs e)
    {
        if (_yamlAuthorityMode != YamlAuthorityMode.LocalFiles)
        {
            return;
        }

        bool Matches(string file) => string.Equals(e.Name, file, StringComparison.OrdinalIgnoreCase) ||
            e is RenamedEventArgs rename && string.Equals(rename.OldName, file, StringComparison.OrdinalIgnoreCase);
        bool terrain = Matches(TerrainToolsYamlFileName);
        bool cuisine = ValheimCuisineCompat.Installed && Matches(ValheimCuisineCompat.FileName);
        if (!terrain && !cuisine) return;
        _terrainFileChanged |= terrain;
        _cuisineFileChanged |= cuisine;
        ScheduleLocalYamlReload();
    }

    private void ScheduleLocalYamlReload()
    {
        CancelPendingYamlReload();
        _yamlReloadCoroutine = StartCoroutine(ReloadLocalYamlAfterDelay());
    }

    private IEnumerator ReloadLocalYamlAfterDelay()
    {
        yield return new WaitForSecondsRealtime(YamlReloadDebounceSeconds);
        _yamlReloadCoroutine = null;
        if (_yamlAuthorityMode == YamlAuthorityMode.LocalFiles)
        {
            if (_terrainFileChanged) ReloadLocalYaml();
            if (_cuisineFileChanged) ValheimCuisineCompat.ReloadFile();
        }
        _terrainFileChanged = _cuisineFileChanged = false;
    }

    private void CancelPendingYamlReload()
    {
        if (_yamlReloadCoroutine == null)
        {
            return;
        }

        StopCoroutine(_yamlReloadCoroutine);
        _yamlReloadCoroutine = null;
    }

    private void ReloadLocalYaml()
    {
        if (_yamlAuthorityMode != YamlAuthorityMode.LocalFiles)
        {
            return;
        }

        GroundworkConfigLoader.EnsureLocalFileExists(YamlConfigDirectoryPath, TerrainToolsYamlFilePath);
        string yamlText = File.ReadAllText(TerrainToolsYamlFilePath);
        if (!ApplyYamlText(yamlText)) return;
        if (_syncedTerrainToolsYaml != null)
        {
            _suppressSyncedYamlChanged = true;
            try
            {
                _syncedTerrainToolsYaml.AssignLocalValue(yamlText);
            }
            finally
            {
                _suppressSyncedYamlChanged = false;
            }
        }
    }

    private void OnSyncedYamlChanged()
    {
        if (_suppressSyncedYamlChanged)
        {
            return;
        }

        ApplyYamlText(_syncedTerrainToolsYaml?.Value ?? "");
    }

    private void RefreshYamlAuthorityMode(bool force = false)
    {
        YamlAuthorityMode nextMode = ZNet.instance != null && !ZNet.instance.IsServer()
            ? YamlAuthorityMode.SyncedOnly
            : YamlAuthorityMode.LocalFiles;
        if (!force && nextMode == _yamlAuthorityMode)
        {
            return;
        }

        _yamlAuthorityMode = nextMode;
        switch (nextMode)
        {
            case YamlAuthorityMode.LocalFiles:
                SetupWatcher();
                ReloadLocalYaml();
                ModLogger.LogInfo("Groundwork YAML authority mode: LocalFiles.");
                break;
            case YamlAuthorityMode.SyncedOnly:
                DisposeWatcher();
                ApplyYamlText(_syncedTerrainToolsYaml?.Value ?? "");
                ModLogger.LogInfo("Groundwork YAML authority mode: SyncedOnly.");
                break;
        }
    }

    private static bool ApplyYamlText(string yamlText)
    {
        if (!GroundworkConfigLoader.TryParseTerrainToolsYaml(yamlText, out IReadOnlyList<NormalizedTerrainToolConfig>? configs))
        {
            return false;
        }

        _terrainTools = configs ?? Array.Empty<NormalizedTerrainToolConfig>();
        if (ObjectDB.instance != null)
        {
            // Both YAML domains can target the same Piece. Cultivation must run last,
            // including after restoring costs captured by an older terrain configuration.
            ApplyToObjectDb(ObjectDB.instance);
        }
        return true;
    }

    private void InitializeSyncedYamlValue()
    {
        DisposeSyncedYamlValue();
        _syncedTerrainToolsYaml = new CustomSyncedValue<string>(ConfigSync, SyncedTerrainToolsYamlIdentifier, "");
        _syncedTerrainToolsYaml.ValueChanged += OnSyncedYamlChanged;
    }

    private void DisposeSyncedYamlValue()
    {
        if (_syncedTerrainToolsYaml != null)
        {
            _syncedTerrainToolsYaml.ValueChanged -= OnSyncedYamlChanged;
            _syncedTerrainToolsYaml = null;
        }
    }

    private void DisposeWatcher()
    {
        _terrainFileChanged = _cuisineFileChanged = false;
        CancelPendingYamlReload();
        if (_watcher == null)
        {
            return;
        }

        _watcher.Dispose();
        _watcher = null;
    }

    internal sealed class PluginSettings
    {
        internal GeneralSettings General { get; } = new();

        internal TerrainToolSettings TerrainTools { get; } = new();

        internal FarmingSettings Farming { get; } = new();

        internal void Bind(GroundworkPlugin plugin)
        {
            General.Bind(plugin);
            TerrainTools.Bind(plugin);
            Farming.Bind(plugin);
            Compatibility.Bind(plugin);
        }
    }

    internal static class Compatibility
    {
        internal static ConfigEntry<bool>? RequirePoVToolArea;
        internal static ConfigEntry<bool>? RequirePoVBroadSowing;
        internal static ConfigEntry<bool>? UsePoVTightBeds;
        internal static ConfigEntry<bool>? RequirePoVCuttings;

        internal static void Bind(GroundworkPlugin plugin)
        {
            const string compatibility = "99 - Compatibility";
            RequirePoVToolArea = plugin.config(compatibility, nameof(RequirePoVToolArea), true, synchronizedSetting: true);
            RequirePoVBroadSowing = plugin.config(compatibility, nameof(RequirePoVBroadSowing), true, synchronizedSetting: true);
            UsePoVTightBeds = plugin.config(compatibility, nameof(UsePoVTightBeds), true, synchronizedSetting: true);
            RequirePoVCuttings = plugin.config(compatibility, nameof(RequirePoVCuttings), true, synchronizedSetting: true);
        }
    }

    internal sealed class GeneralSettings
    {
        internal ConfigEntry<Toggle> LockConfiguration = null!;
        internal ConfigEntry<string> ScytheHandleRequiredGlobalKey = null!;

        internal void Bind(GroundworkPlugin plugin)
        {
            const string group = "1 - General";
            LockConfiguration = plugin.config(group, "Lock Configuration", Toggle.On);
            ScytheHandleRequiredGlobalKey = plugin.config(group, "Scythe Handle Required Global Key", "defeated_bonemass", synchronizedSetting: true);
        }
    }

    internal sealed class TerrainToolSettings
    {
        internal ConfigEntry<float> TerrainToolRangeStep = null!;
        internal ConfigEntry<TerrainToolRangePreviewMode> DefaultPreviewMode = null!;
        internal ConfigEntry<KeyboardShortcut> TerrainToolPreviewToggleHotkey = null!;
        internal ConfigEntry<Toggle> ToolHud = null!;
        internal ConfigEntry<Toggle> TerrainHeightHint = null!;
        internal ConfigEntry<Toggle> PavedRoadSmoothHeight = null!;
        internal ConfigEntry<KeyboardShortcut> ToolWheelModifierHotkey = null!;

        internal void Bind(GroundworkPlugin plugin)
        {
            const string group = "2 - Terrain Tools";
            TerrainToolRangeStep = plugin.config(group, "Terrain Tool Range Step", 0.5f, new AcceptableValueRange<float>(0.05f, 5f), synchronizedSetting: false);
            DefaultPreviewMode = plugin.config(group, "Terrain Tool Default Preview Mode", TerrainToolRangePreviewMode.Vanilla, synchronizedSetting: false);
            TerrainToolPreviewToggleHotkey = plugin.config(group, "Terrain Tool Preview Toggle Hotkey", new KeyboardShortcut(KeyCode.G), new AcceptableShortcuts(), synchronizedSetting: false);
            ToolHud = plugin.config(group, "Tool HUD", Toggle.On, synchronizedSetting: false);
            TerrainHeightHint = plugin.config(group, "Terrain Height Hint", Toggle.On, synchronizedSetting: false);
            PavedRoadSmoothHeight = plugin.config(group, "Paved Road Smooth Height", Toggle.On, synchronizedSetting: false);
            ToolWheelModifierHotkey = plugin.config(group, "Tool Wheel Modifier Hotkey", new KeyboardShortcut(KeyCode.LeftAlt), new AcceptableShortcuts(), synchronizedSetting: false);
        }
    }

    internal sealed class FarmingSettings
    {
        internal ConfigEntry<Toggle> MassPlantingEnabled = null!;
        internal ConfigEntry<float> MassPlantSpacingFactor = null!;
        internal ConfigEntry<float> MassPlantSkillGainFactor = null!;
        internal ConfigEntry<KeyboardShortcut> ToggleGridPlantingHotkey = null!;
        internal ConfigEntry<float> ForagingPickupMaxRange = null!;
        internal ConfigEntry<FarmingRangeHarvestTargetMode> RangeHarvestTargets = null!;
        internal ConfigEntry<string> NaturalPickableRemovalPrefabs = null!;
        internal ConfigEntry<float> ForagingRespawnSpeedFactor = null!;
        internal ConfigEntry<float> PlantGrowSpeedFactor = null!;
        internal ConfigEntry<float> SeedChanceMultiplier = null!;
        internal ConfigEntry<Toggle> EnableCultivationYaml = null!;
        internal ConfigEntry<SoilDepletionMode> DepleteSoilOnMaturity = null!;
        internal ConfigEntry<Toggle> ReturnForageSeed = null!;
        internal ConfigEntry<Toggle> EnableFertilizer = null!;
        internal ConfigEntry<HoverHintMode> CropHoverHint = null!;
        internal ConfigEntry<HoverHintMode> ForagingHoverHint = null!;
        internal ConfigEntry<HoverHintMode> BeehiveHoverHint = null!;
        internal ConfigEntry<int> BeehiveCapacityFarmingLevelsPerBonusHoney = null!;
        internal ConfigEntry<float> BeehiveFarmingSkillGainPerHoney = null!;
        internal ConfigEntry<float> BeehiveCoverMaxSpeedMultiplier = null!;
        internal ConfigEntry<float> BeehiveSleepingHoneyRate = null!;
        internal ConfigEntry<Toggle> BeehivePollinationPreview = null!;
        internal ConfigEntry<Toggle> EnablePollination = null!;
        internal ConfigEntry<float> BeehivePollinationPlantGrowSpeedFactor = null!;
        internal ConfigEntry<float> BeehivePollinationForagingRespawnSpeedFactor = null!;
        internal ConfigEntry<float> BeehivePollinationHoneySpeedBonusPercentPerTarget = null!;

        internal void Bind(GroundworkPlugin plugin)
        {
            const string massPlantingGroup = "3 - Mass Planting";
            const string plantsAndForagingGroup = "4 - Plants and Foraging";
            const string beehivesGroup = "5 - Beehives";
            const string pollinationGroup = "6 - Pollination";
            MassPlantingEnabled = plugin.config(massPlantingGroup, "Mass Planting Enabled", Toggle.On, synchronizedSetting: true);
            ToggleGridPlantingHotkey = plugin.config(massPlantingGroup, "Toggle Grid Planting Hotkey", new KeyboardShortcut(KeyCode.G), new AcceptableShortcuts(), synchronizedSetting: false);
            MassPlantSpacingFactor = plugin.config(massPlantingGroup, "Mass Plant Spacing Factor", 1.0f, new AcceptableValueRange<float>(0.25f, 3f), synchronizedSetting: true);
            MassPlantSkillGainFactor = plugin.config(massPlantingGroup, "Mass Plant Skill Gain Factor", 0.5f, new AcceptableValueRange<float>(0f, 5f), synchronizedSetting: true);

            EnableCultivationYaml = plugin.config(plantsAndForagingGroup, "Enable Cultivation YAML", Toggle.On, synchronizedSetting: true);
            ReturnForageSeed = plugin.config(plantsAndForagingGroup, "Return Planted Forage Seed", Toggle.On, synchronizedSetting: true);
            EnableFertilizer = plugin.config(plantsAndForagingGroup, "Enable Fertilizer", Toggle.On, synchronizedSetting: true);
            DepleteSoilOnMaturity = plugin.config(plantsAndForagingGroup, "Deplete Soil On Maturity", SoilDepletionMode.Off, synchronizedSetting: true);
            SeedChanceMultiplier = plugin.config(plantsAndForagingGroup, "Seed Chance Multiplier At Farming 100", 2f, new AcceptableValueRange<float>(1f, 100f), synchronizedSetting: true);

            PlantGrowSpeedFactor = plugin.config(plantsAndForagingGroup, "Plant Grow Speed Factor", 2.5f, new AcceptableValueRange<float>(0f, 10f), synchronizedSetting: true);
            ForagingPickupMaxRange = plugin.config(plantsAndForagingGroup, "Foraging Pickup Max Range", 5f, new AcceptableValueRange<float>(0f, 10f), synchronizedSetting: true);
            RangeHarvestTargets = plugin.config(plantsAndForagingGroup, "Farming Range Harvest Targets", FarmingRangeHarvestTargetMode.ForagingOnly, synchronizedSetting: true);
            NaturalPickableRemovalPrefabs = plugin.config(plantsAndForagingGroup, "Natural Pickable Removal Prefabs", "Pickable_Branch, Pickable_Flint, Pickable_Dandelion, Pickable_Mushroom, Pickable_Thistle", synchronizedSetting: true);
            ForagingRespawnSpeedFactor = plugin.config(plantsAndForagingGroup, "Foraging Respawn Speed Factor", 5f, new AcceptableValueRange<float>(0f, 20f), synchronizedSetting: true);
            CropHoverHint = plugin.config(plantsAndForagingGroup, "Crop Hover Hint", HoverHintMode.Detailed, synchronizedSetting: false);
            ForagingHoverHint = plugin.config(plantsAndForagingGroup, "Foraging Hover Hint", HoverHintMode.Detailed, synchronizedSetting: false);

            BeehiveHoverHint = plugin.config(beehivesGroup, "Beehive Hover Hint", HoverHintMode.Detailed, synchronizedSetting: false);
            BeehiveCapacityFarmingLevelsPerBonusHoney = plugin.config(beehivesGroup, "Beehive Capacity Farming Levels Per Bonus Honey", 20, new AcceptableValueRange<int>(0, 100), synchronizedSetting: true);
            BeehiveFarmingSkillGainPerHoney = plugin.config(beehivesGroup, "Beehive Farming Skill Gain Per Honey", 0.25f, new AcceptableValueRange<float>(0f, 5f), synchronizedSetting: true);
            BeehiveCoverMaxSpeedMultiplier = plugin.config(beehivesGroup, "Beehive Cover Max Speed Multiplier", 3f, new AcceptableValueRange<float>(1f, 10f), synchronizedSetting: true);
            BeehiveSleepingHoneyRate = plugin.config(beehivesGroup, "Beehive Sleeping Honey Rate", 0.5f, new AcceptableValueRange<float>(0f, 1f), synchronizedSetting: true);
            BeehivePollinationPreview = plugin.config(pollinationGroup, "Beehive Pollination Preview", Toggle.On, synchronizedSetting: false);
            EnablePollination = plugin.config(pollinationGroup, "Enable Pollination", Toggle.On, synchronizedSetting: true);
            BeehivePollinationPlantGrowSpeedFactor = plugin.config(pollinationGroup, "Beehive Pollination Plant Grow Speed Factor", 2f, new AcceptableValueRange<float>(1f, 10f), synchronizedSetting: true);
            BeehivePollinationForagingRespawnSpeedFactor = plugin.config(pollinationGroup, "Beehive Pollination Foraging Respawn Speed Factor", 4f, new AcceptableValueRange<float>(1f, 10f), synchronizedSetting: true);
            BeehivePollinationHoneySpeedBonusPercentPerTarget = plugin.config(pollinationGroup, "Beehive Pollination Honey Speed Bonus Percent Per Target", 20f, new AcceptableValueRange<float>(0f, 100f), synchronizedSetting: true);
        }
    }

    private ConfigEntry<T> config<T>(string group, string name, T value, AcceptableValueBase? acceptableValues = null, bool synchronizedSetting = true)
    {
        var attributes = new ConfigurationManagerAttributes(group, name, synchronizedSetting, -_configurationManagerOrder++);
        ConfigEntry<T> configEntry = Config.Bind(group, name, value,
            new ConfigDescription(attributes.EnglishDescription, acceptableValues, attributes));
        SyncedConfigEntry<T> syncedConfigEntry = ConfigSync.AddConfigEntry(configEntry);
        syncedConfigEntry.SynchronizedConfig = synchronizedSetting;
        return configEntry;
    }

    private class AcceptableShortcuts() : AcceptableValueBase(typeof(KeyboardShortcut))
    {
        public override object Clamp(object value) => value;
        public override bool IsValid(object value) => true;

        public override string ToDescriptionString() => $"# Acceptable values: {string.Join(", ", UnityInput.Current.SupportedKeyCodes)}";
    }

    private sealed class ConfigChoiceAttribute(string choice) : System.ComponentModel.DescriptionAttribute
    {
        private readonly string _key = "groundwork_config_value_" + choice;
        public override string Description => Localizer.DisplayText(_key);
    }

    private sealed class ConfigurationManagerAttributes
    {
        private readonly string _categoryKey, _nameKey, _descriptionKey, _scopeKey;
        [UsedImplicitly] public int? CategoryOrder { get; }
        [UsedImplicitly] public int? Order { get; }
        [UsedImplicitly] public string Category => Localizer.DisplayText(_categoryKey);
        [UsedImplicitly] public string DispName => Localizer.DisplayText(_nameKey);
        [UsedImplicitly] public string Description => Localizer.DisplayText(_descriptionKey) + " " + Localizer.DisplayText(_scopeKey);
        internal string EnglishDescription => Localizer.EnglishText(_descriptionKey) + " " + Localizer.EnglishText(_scopeKey);

        internal ConfigurationManagerAttributes(string group, string name, bool synced, int order)
        {
            // The numbered English section and option name are the persisted BepInEx identifiers.
            int separator = group.IndexOf(" - ", StringComparison.Ordinal);
            int sectionNumber = int.Parse(group.Substring(0, separator), System.Globalization.CultureInfo.InvariantCulture);
            _categoryKey = "groundwork_config_category_" + KeyPart(group.Substring(separator + 3));
            string prefix = "groundwork_config_" + KeyPart(name);
            _nameKey = prefix + "_name";
            _descriptionKey = prefix + "_description";
            _scopeKey = synced ? "groundwork_config_scope_server" : "groundwork_config_scope_client";
            CategoryOrder = -sectionNumber;
            Order = order;
        }

        private static string KeyPart(string text) => text.ToLowerInvariant().Replace(' ', '_');
    }
}

public static class KeyboardExtensions
{
    public static bool IsKeyDown(this KeyboardShortcut shortcut)
    {
        return shortcut.MainKey != KeyCode.None &&
               Input.GetKeyDown(shortcut.MainKey) &&
               shortcut.Modifiers.All(Input.GetKey);
    }

    public static bool IsKeyHeld(this KeyboardShortcut shortcut)
    {
        return shortcut.MainKey != KeyCode.None &&
               Input.GetKey(shortcut.MainKey) &&
               shortcut.Modifiers.All(Input.GetKey);
    }
}
