using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Groundwork;

// Cultivator recipes and their optional harvest seed. Respawn overrides remain in pickables.yml.
internal static class CultivationSystem
{
    private const string PieceDescription = "$groundwork_cultivation_description";
    internal static readonly int PlantedKey = "Groundwork.Cultivation.Planted".GetStableHashCode();
    private static readonly MethodInfo? UpdateKnownRecipes = AccessTools.Method(typeof(Player), "UpdateKnownRecipesList");
    private static readonly MethodInfo? UpdateAvailablePieces = AccessTools.Method(typeof(Player), "UpdateAvailablePiecesList");
    private static readonly FieldInfo? PickedTimeField = AccessTools.Field(typeof(Pickable), "m_pickedTime");
    private static readonly Dictionary<string, Entry> Rules = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Registration> Registrations = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> NaturalRemovalTargets = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> ReportedWarnings = new(StringComparer.Ordinal);
    private static readonly HashSet<string> ReportedUnmappedPrefabs = new(StringComparer.OrdinalIgnoreCase);
    private static ZNetScene? _scene;
    private static ObjectDB? _objectDb;
    private static PieceTable? _cultivatorTable;
    private static bool _originalCanRemove;
    private static bool _naturalRemovalConfigApplied;
    private static bool _appliedNaturalRemovalEnabled;
    private static string _appliedNaturalRemovalPrefabs = "";
    private static bool? _appliedPlantingEnabled;

    public sealed class Entry
    {
        public string Prefab { get; set; } = "";
        public bool Plantable { get; set; } = true;
        // Accepted from released cultivation.yml files. Never used for costs or sent to clients.
        public string[]? Resources { get; set; }
        public bool CultivatedGroundOnly { get; set; } = true;
        public float Spacing { get; set; } = 1f;
        public PlantBiomeList? Biomes { get; set; }
        public string? SeedDropChance { get; set; }
        internal CultivationSeedSystem.SeedRule? SeedDrop { get; set; }
    }

    internal static List<Entry> NormalizeEntries(IEnumerable<Entry> entries, Action<string>? warnUnsupported)
    {
        List<Entry> result = [];
        if (!GrowthOverrideSystem.UsesCultivationYaml)
        {
            return result;
        }

        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        foreach (Entry entry in entries)
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.Prefab) || entry.Prefab.Contains(","))
            {
                throw new InvalidDataException("Each cultivation entry requires one prefab name without a time tuple.");
            }

            string prefab = entry.Prefab.Trim();
            var recipe = Array.Find(DefaultRecipes, r => string.Equals(r.Plant, prefab, StringComparison.OrdinalIgnoreCase));
            if (recipe.Seed == null)
            {
                if (entry.Plantable && warnUnsupported != null && ReportedUnmappedPrefabs.Add(prefab))
                {
                    warnUnsupported($"Skipping cultivation for '{prefab}': no seed or spore is mapped to this prefab.");
                }
                continue;
            }
            prefab = recipe.Plant;
            if (!names.Add(prefab))
            {
                throw new InvalidDataException($"Duplicate cultivation prefab '{prefab}'.");
            }

            Entry normalized = new()
            {
                Prefab = prefab,
                Plantable = entry.Plantable,
                CultivatedGroundOnly = entry.CultivatedGroundOnly,
                Spacing = entry.Spacing,
                Biomes = GrowthOverrideSystem.NormalizeBiomeList(entry.Biomes, prefab)
            };
            if (entry.Plantable)
            {
                normalized.SeedDrop = CultivationSeedSystem.SeedRule.Parse(prefab, recipe.Seed, entry.SeedDropChance ?? DefaultChances);
                normalized.SeedDropChance = normalized.SeedDrop.ChancePair;
            }
            if (!IsFinitePositive(entry.Spacing) || entry.Spacing > 100f)
            {
                throw new InvalidDataException($"Cultivation '{prefab}': spacing must be greater than 0 and at most 100 metres.");
            }

            result.Add(normalized);
        }

        return result;
    }

    // Called only after the complete growth document has passed normalization.
    internal static void ApplyNormalizedRules(IReadOnlyList<Entry> entries)
    {
        Rules.Clear();
        CultivationSeedSystem.ClearRules();
        if (PlantEverythingCompatSystem.IsActive)
        {
            return;
        }

        foreach (Entry entry in entries)
        {
            Rules.Add(entry.Prefab, entry);
        }

        ReportedWarnings.Clear();
        SynchronizeRegistrations();
    }

    internal static void OnZNetSceneReady(ZNetScene scene)
    {
        if (PlantEverythingCompatSystem.IsActive)
        {
            return;
        }

        if (_scene != scene)
        {
            RestoreRegistrations(preservePlanted: true);
            _scene = scene;
        }

        SynchronizeRegistrations();
    }

    internal static void ApplyToObjectDb(ObjectDB objectDb)
    {
        if (PlantEverythingCompatSystem.IsActive)
        {
            return;
        }

        _objectDb = objectDb;
        SynchronizeRegistrations();
    }

    internal static bool TryGetPlanting(Piece piece, out float spacing)
    {
        spacing = 0f;
        Entry? rule = GetPlantingRule(piece);
        if (rule == null)
        {
            return false;
        }

        spacing = rule.Spacing;
        return true;
    }

    internal static bool BlocksPlacement(Piece? piece)
    {
        if (piece == null || PlantEverythingCompatSystem.IsActive)
            return false;
        if (piece.m_description == PieceDescription)
            return !GrowthOverrideSystem.UsesCultivationYaml || !PathOfValheimanCompatSystem.CultivationEnabled ||
                   _seedProvidersChanged || GetPlantingRule(piece) == null;
        if (!PathOfValheimanCompatSystem.UsesCultivation) return false;
        string prefab = PrefabName(piece);
        // Also reject a stale PoV selection after its menu entry has been removed.
        if (prefab.StartsWith("PT_wild_", StringComparison.Ordinal))
            return true;
        return Registrations.ContainsKey(prefab) &&
               (!PathOfValheimanCompatSystem.CultivationEnabled || GetPlantingRule(piece) == null);
    }

    private static volatile bool _seedProvidersChanged;
    internal static void InvalidateSeedProviders() => _seedProvidersChanged = true;

    // External config changes are coalesced on Unity's main thread.
    internal static void RefreshPlantingAvailability()
    {
        if (_cultivatorTable == null)
            return;
        if (_seedProvidersChanged)
        {
            _seedProvidersChanged = false;
            SynchronizeRegistrations();
            return;
        }
        bool enabled = GrowthOverrideSystem.UsesCultivationYaml && PathOfValheimanCompatSystem.CultivationEnabled;
        if (_appliedPlantingEnabled == enabled)
            return;
        foreach (Registration registration in Registrations.Values)
        {
            if (!registration.AddedToPieceTable || registration.Piece == null)
                continue;
            registration.Piece.m_enabled = enabled;
            bool inTable = _cultivatorTable.m_pieces.Contains(registration.Prefab);
            if (enabled && !inTable)
                _cultivatorTable.m_pieces.Add(registration.Prefab);
            else if (!enabled && inTable)
                _cultivatorTable.m_pieces.Remove(registration.Prefab);
        }
        _appliedPlantingEnabled = enabled;
        RefreshAvailablePieces();
    }

    internal static void RefreshAvailablePieces()
    {
        Player? player = Player.m_localPlayer;
        if (player != null && Game.instance != null)
        {
            UpdateKnownRecipes?.Invoke(player, null);
            // Vanilla refreshes every category and rebuilds the placement ghost.
            UpdateAvailablePieces?.Invoke(player, null);
        }
    }

    private static Entry? GetPlantingRule(Piece piece)
    {
        if (PlantEverythingCompatSystem.IsActive || piece == null)
        {
            return null;
        }

        string prefab = PrefabName(piece);
        return Registrations.TryGetValue(prefab, out var registration) && registration.AddedToPieceTable &&
               Rules.TryGetValue(prefab, out Entry? rule) && rule.Plantable
            ? rule
            : null;
    }

    internal static bool IsPlantedPickable(Pickable? pickable)
    {
        if (PlantEverythingCompatSystem.IsActive)
        {
            return false;
        }

        ZNetView? view = pickable != null ? pickable.GetComponent<ZNetView>() : null;
        return view != null && view.IsValid() && view.GetZDO().GetBool(PlantedKey);
    }

    internal static bool RequiresSoilForRegrowth(Pickable pickable) =>
        IsPlantedPickable(pickable) && RequiresSoilForSpecies(PrefabName(pickable));

    internal static bool RequiresSoilForSpecies(string prefab) => GrowthOverrideSystem.UsesCultivationYaml &&
        Rules.TryGetValue(prefab, out var rule) && rule.Plantable && rule.CultivatedGroundOnly;

    internal static bool HasPlacementBiomeOverride(Piece piece)
    {
        return GetPlantingRule(piece)?.Biomes != null;
    }

    internal static bool IsPlacementBiomeAllowed(Piece piece, Heightmap? heightmap, Vector3 position)
    {
        Heightmap.Biome mask = piece.m_onlyInBiome;
        Entry? rule = GetPlantingRule(piece);
        if (rule?.Biomes != null)
        {
            if (!GrowthOverrideSystem.TryResolveBiomeMask(rule.Prefab, rule.Biomes, out mask))
            {
                // An explicit restriction must never become unrestricted while EWD loads,
                // or when a configured biome name is misspelled.
                return false;
            }
        }

        return GrowthOverrideSystem.IsBiomeAllowed(mask, heightmap, position);
    }

    internal static void InitializePlacedPickable(Piece piece, Player player)
    {
        if (player == null || !TryGetPlanting(piece, out _) || piece.GetCreator() != player.GetPlayerID())
        {
            return;
        }

        Pickable? pickable = piece.GetComponent<Pickable>();
        ZNetView? view = piece.GetComponent<ZNetView>();
        if (pickable == null || view == null || !view.IsValid() || !view.IsOwner() ||
            view.GetZDO().GetBool(PlantedKey))
        {
            return;
        }

        view.GetZDO().Set(PlantedKey, true);
        ForageSeedRefund.TrackPlacement(player, piece, view.GetZDO(), Registrations[PrefabName(piece)].Piece.m_resources);
        FarmingSkillSystem.RememberCultivationPlanter(pickable, player);
        // Ordinary state transition starts the first cycle now, without dropping any items.
        view.InvokeRPC(ZNetView.Everybody, "RPC_SetPicked", true);
        RestorePickedTimeCache(pickable);
    }

    internal static void RestorePickedTimeCache(Pickable pickable)
    {
        if (PickedTimeField == null || !IsPlantedPickable(pickable) ||
            (long)PickedTimeField.GetValue(pickable) != 0L)
        {
            return;
        }

        // A peer can receive the empty state before its first ZDO timestamp, then become owner.
        // Use the persisted cycle instead of vanilla's random initial elapsed-time fallback.
        long ticks = pickable.GetComponent<ZNetView>().GetZDO().GetLong(ZDOVars.s_pickedTime, 0L);
        if (ticks > 0L)
        {
            PickedTimeField.SetValue(pickable, ticks);
        }
    }

    internal static void EnsurePersistedPlantedPiece(Pickable pickable)
    {
        if (!IsPlantedPickable(pickable))
        {
            return;
        }

        if (_cultivatorTable != null)
        {
            _cultivatorTable.m_canRemovePieces = true;
        }

        Piece? piece = pickable.GetComponent<Piece>();
        if (piece == null)
        {
            piece = pickable.gameObject.AddComponent<Piece>();
            ConfigurePiece(piece, pickable, Array.Empty<Piece.Requirement>(), true, null);
        }
    }

    internal static void RefreshNaturalRemovalConfig()
    {
        bool enabled = GroundworkToolsDomain.NaturalPickableRemovalEnabled;
        string prefabs = GroundworkToolsDomain.NaturalPickableRemovalPrefabs;
        if (_naturalRemovalConfigApplied && enabled == _appliedNaturalRemovalEnabled &&
            string.Equals(prefabs, _appliedNaturalRemovalPrefabs, StringComparison.Ordinal))
        {
            return;
        }

        SynchronizeRegistrations();
    }

    internal static void Shutdown()
    {
        ForageSeedRefund.ClearPayments();
        CultivationSeedSystem.ClearRules();
        RestoreRegistrations(preservePlanted: false);
        CultivationPieceIcons.Shutdown();
        Rules.Clear();
        ReportedWarnings.Clear();
        ReportedUnmappedPrefabs.Clear();
        NaturalRemovalTargets.Clear();
        _naturalRemovalConfigApplied = false;
        _seedProvidersChanged = false;
        _appliedNaturalRemovalEnabled = false;
        _appliedNaturalRemovalPrefabs = "";
        _scene = null;
        _objectDb = null;
    }

    private static void SynchronizeRegistrations()
    {
        CultivationSeedSystem.ClearRules();
        if (_scene == null || _objectDb == null)
        {
            return;
        }

        ItemDrop? cultivator = FindItem(_objectDb, "Cultivator");
        PieceTable? table = cultivator?.m_itemData?.m_shared?.m_buildPieces;
        if (table == null)
        {
            return;
        }

        if (_cultivatorTable != table)
        {
            RestoreRegistrations(preservePlanted: true);
            _cultivatorTable = table;
            _originalCanRemove = table.m_canRemovePieces;
        }

        HashSet<string> desiredNaturalRemovalTargets = GetDesiredNaturalRemovalTargets();
        foreach (Registration registration in Registrations.Values.ToArray())
        {
            bool planting = Rules.TryGetValue(registration.Name, out Entry? rule) && rule.Plantable;
            bool removalOnly = !planting && desiredNaturalRemovalTargets.Contains(registration.Name);
            if ((!planting && !removalOnly) || registration.AddedToPieceTable != planting)
            {
                RestoreRegistration(registration, preservePlanted: true);
                Registrations.Remove(registration.Name);
            }
        }

        foreach (Entry rule in Rules.Values)
        {
            if (!rule.Plantable)
            {
                continue;
            }

            try
            {
                if (!ApplyPlantingRule(rule, table))
                {
                    RemoveRegistration(rule.Prefab);
                }
            }
            catch (Exception ex)
            {
                RemoveRegistration(rule.Prefab);
                Warn(rule.Prefab, ex.GetBaseException().Message);
            }
        }

        NaturalRemovalTargets.Clear();
        foreach (string prefab in desiredNaturalRemovalTargets)
        {
            if (Registrations.ContainsKey(prefab))
            {
                NaturalRemovalTargets.Add(prefab);
                continue;
            }

            try
            {
                if (ApplyNaturalRemovalTarget(prefab, table))
                {
                    NaturalRemovalTargets.Add(prefab);
                }
            }
            catch (Exception ex)
            {
                RemoveRegistration(prefab);
                WarnNaturalRemoval(prefab, ex.GetBaseException().Message);
            }
        }

        // Retain removal for saved planted objects even when their recipe is no longer configured.
        Pickable[] loadedPickables = Object.FindObjectsByType<Pickable>(FindObjectsSortMode.None);
        table.m_canRemovePieces = Registrations.Values.Any(r => r.AddedToPieceTable) ||
                                  NaturalRemovalTargets.Count > 0 || loadedPickables.Any(IsPlantedPickable) ||
                                  _originalCanRemove;
        RefreshLoadedPieces(loadedPickables);
        RefreshNaturalRemovalPieces(loadedPickables);
        _appliedNaturalRemovalEnabled = GroundworkToolsDomain.NaturalPickableRemovalEnabled;
        _appliedNaturalRemovalPrefabs = GroundworkToolsDomain.NaturalPickableRemovalPrefabs;
        _naturalRemovalConfigApplied = true;
        _appliedPlantingEnabled = null;
        RefreshPlantingAvailability();
    }

    private static bool ApplyPlantingRule(Entry rule, PieceTable table)
    {
        GameObject? prefab = FindPrefab(rule.Prefab);
        Pickable? pickable = prefab != null ? prefab.GetComponent<Pickable>() : null;
        if (prefab == null || pickable == null || prefab.GetComponent<Plant>() != null ||
            prefab.GetComponent<ZNetView>() == null || prefab.GetComponent<WearNTear>() != null ||
            prefab.GetComponent<Character>() != null)
        {
            Warn(rule.Prefab, "planting requires a networked Pickable without Plant, WearNTear, or Character components");
            return false;
        }

        if (!FarmingSkillSystem.TryGetPickableRespawnTiming(pickable, out _) || pickable.m_respawnTimeMinutes <= 0f)
        {
            Warn(rule.Prefab, "planting requires a positive effective respawn time and a repeating native respawn timer");
            return false;
        }

        string? seedName = PlantationsSeedCompat.PlantingSeed(rule.Prefab, rule.SeedDrop!.Item);
        if (seedName == null)
        {
            Warn(rule.Prefab, "no compatible seed provider is available");
            return false;
        }

        GameObject? seed = GroundworkSeedItems.IsBuiltIn(seedName)
            ? GroundworkSeedItems.Resolve(seedName, _objectDb, _scene)
            : _objectDb!.GetItemPrefab(seedName);
        var item = seed != null ? seed.GetComponent<ItemDrop>() : null;
        if (item == null || seed!.name != seedName || _scene!.GetPrefab(seedName) != seed || seed.GetComponent<ZNetView>() == null)
        {
            Warn(rule.Prefab, $"seed '{seedName}' is not a registered network item");
            return false;
        }

        if (!Registrations.TryGetValue(rule.Prefab, out Registration? registration))
        {
            if (table.m_pieces.Any(candidate => candidate != null &&
                string.Equals(Utils.GetPrefabName(candidate), rule.Prefab, StringComparison.OrdinalIgnoreCase)))
            {
                Warn(rule.Prefab, "already registered with the cultivator; its existing recipe is preserved");
                return false;
            }

            Piece? existing = prefab.GetComponent<Piece>();
            Piece piece = existing != null ? existing : prefab.AddComponent<Piece>();
            registration = new Registration(rule.Prefab, prefab, piece, existing == null, addedToPieceTable: true);
            Registrations.Add(rule.Prefab, registration);
            table.m_pieces.Add(prefab);
        }

        ConfigurePiece(registration.Piece, pickable, [new Piece.Requirement { m_resItem = item, m_amount = 1, m_amountPerLevel = 0, m_recover = false }],
            rule.CultivatedGroundOnly, FindPlacementEffects(table));
        CultivationSeedSystem.Register(rule, prefab, _objectDb!, _scene!);
        return true;
    }

    private static bool ApplyNaturalRemovalTarget(string name, PieceTable table)
    {
        if (Registrations.ContainsKey(name))
        {
            return true;
        }

        GameObject? prefab = FindPrefab(name);
        Pickable? pickable = prefab != null ? prefab.GetComponent<Pickable>() : null;
        if (prefab == null || pickable == null || prefab.GetComponent<Plant>() != null ||
            prefab.GetComponent<ZNetView>() == null || prefab.GetComponent<WearNTear>() != null ||
            prefab.GetComponent<Character>() != null)
        {
            WarnNaturalRemoval(name,
                "removal requires a networked Pickable without Plant, WearNTear, or Character components");
            return false;
        }

        if (pickable.m_respawnTimeMinutes <= 0f)
        {
            WarnNaturalRemoval(name, "removal is limited to Pickables with a repeating native respawn timer");
            return false;
        }

        Piece? existing = prefab.GetComponent<Piece>();
        if (existing != null)
        {
            WarnNaturalRemoval(name, "the prefab already has a Piece owned outside Groundwork cultivation");
            return false;
        }

        Piece piece = prefab.AddComponent<Piece>();
        Registration registration = new(name, prefab, piece, added: true, addedToPieceTable: false);
        Registrations.Add(name, registration);
        ConfigurePiece(piece, pickable, Array.Empty<Piece.Requirement>(), false, FindPlacementEffects(table));
        return true;
    }

    private static void RemoveRegistration(string name)
    {
        if (Registrations.TryGetValue(name, out Registration? registration))
        {
            RestoreRegistration(registration, preservePlanted: true);
            Registrations.Remove(name);
        }
    }

    private static void RefreshLoadedPieces(IEnumerable<Pickable> loadedPickables)
    {
        foreach (Pickable pickable in loadedPickables)
        {
            if (!IsPlantedPickable(pickable))
            {
                continue;
            }

            EnsurePersistedPlantedPiece(pickable);
            if (Registrations.TryGetValue(PrefabName(pickable), out Registration? registration) &&
                registration.AddedToPieceTable)
            {
                Piece piece = pickable.GetComponent<Piece>();
                ConfigurePiece(piece, pickable, registration.Piece.m_resources,
                    registration.Piece.m_cultivatedGroundOnly, registration.Piece.m_placeEffect);
            }
        }
    }

    private static void RefreshNaturalRemovalPieces(IEnumerable<Pickable> loadedPickables)
    {
        foreach (Pickable pickable in loadedPickables)
        {
            string name = PrefabName(pickable);
            if (!NaturalRemovalTargets.Contains(name) || IsPlantedPickable(pickable))
            {
                continue;
            }

            Registration? registration = null;
            if (!Registrations.TryGetValue(name, out registration))
            {
                continue;
            }

            Piece? piece = pickable.GetComponent<Piece>();
            bool added = piece == null;
            piece ??= pickable.gameObject.AddComponent<Piece>();
            if (piece.GetCreator() != 0L)
            {
                if (added)
                {
                    Object.DestroyImmediate(piece);
                }

                continue;
            }

            ConfigurePiece(piece, pickable, Array.Empty<Piece.Requirement>(), false,
                registration.Piece.m_placeEffect);
        }
    }

    private static void ConfigurePiece(Piece piece, Pickable pickable, Piece.Requirement[] requirements,
        bool cultivatedGroundOnly, EffectList? placeEffects)
    {
        ItemDrop? drop = pickable.m_itemPrefab != null ? pickable.m_itemPrefab.GetComponent<ItemDrop>() : null;
        piece.m_name = PickableRespawnHoverSystem.GetSafeHoverName(pickable);
        piece.m_description = PieceDescription;
        piece.m_icon = CultivationPieceIcons.Get(PrefabName(pickable)) ?? drop?.m_itemData?.GetIcon();
        piece.m_category = Piece.PieceCategory.Misc;
        piece.m_enabled = true;
        piece.m_groundPiece = true;
        piece.m_groundOnly = true;
        piece.m_cultivatedGroundOnly = cultivatedGroundOnly;
        piece.m_noInWater = true;
        piece.m_canBeRemoved = true;
        piece.m_targetNonPlayerBuilt = false;
        piece.m_randomTarget = false;
        piece.m_resources = requirements;
        piece.m_craftingStation = null;
        if (placeEffects != null)
        {
            piece.m_placeEffect = placeEffects;
        }
    }


    private static GameObject? FindPrefab(string name)
    {
        GameObject? prefab = _scene!.GetPrefab(name);
        if (prefab != null)
        {
            return prefab;
        }

        return GameAccess.NamedPrefabs(_scene).Values.FirstOrDefault(candidate => candidate != null &&
            string.Equals(Utils.GetPrefabName(candidate), name, StringComparison.OrdinalIgnoreCase));
    }

    private static ItemDrop? FindItem(ObjectDB objectDb, string name)
    {
        GameObject? prefab = objectDb.GetItemPrefab(name);
        prefab ??= objectDb.m_items.FirstOrDefault(candidate => candidate != null &&
            string.Equals(candidate.name, name, StringComparison.OrdinalIgnoreCase));
        return prefab != null ? prefab.GetComponent<ItemDrop>() : null;
    }

    private static EffectList? FindPlacementEffects(PieceTable table)
    {
        foreach (GameObject prefab in table.m_pieces)
        {
            if (prefab != null && prefab.GetComponent<Plant>() != null)
            {
                return prefab.GetComponent<Piece>()?.m_placeEffect;
            }
        }

        return null;
    }

    private static void RestoreRegistrations(bool preservePlanted)
    {
        foreach (Registration registration in Registrations.Values)
        {
            RestoreRegistration(registration, preservePlanted);
        }

        Registrations.Clear();
        NaturalRemovalTargets.Clear();
        if (_cultivatorTable != null)
        {
            _cultivatorTable.m_canRemovePieces = _originalCanRemove;
        }

        _cultivatorTable = null;
        _appliedPlantingEnabled = null;
    }

    private static void RestoreRegistration(Registration registration, bool preservePlanted)
    {
        if (_cultivatorTable != null && registration.AddedToPieceTable)
        {
            _cultivatorTable.m_pieces.Remove(registration.Prefab);
        }

        foreach (Piece piece in Object.FindObjectsByType<Piece>(FindObjectsSortMode.None))
        {
            if (piece == null || piece == registration.Piece || piece.m_description != PieceDescription ||
                !string.Equals(PrefabName(piece), registration.Name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Pickable? pickable = piece.GetComponent<Pickable>();
            if (preservePlanted && pickable != null && IsPlantedPickable(pickable))
            {
                piece.m_resources = Array.Empty<Piece.Requirement>();
                continue;
            }

            registration.Restore(piece);
        }

        if (registration.Piece != null)
        {
            registration.Restore(registration.Piece);
        }
    }

    private static string PrefabName(Component component) => Utils.GetPrefabName(component.gameObject);

    private static bool IsFinitePositive(float value) => value > 0f && !float.IsNaN(value) && !float.IsInfinity(value);

    internal static string[] NormalizeNaturalRemovalPrefabList(string prefabs) =>
        (prefabs ?? "").Split(',')
        .Select(name => name.Trim())
        .Where(name => name.Length > 0)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    private static HashSet<string> GetDesiredNaturalRemovalTargets() =>
        GroundworkToolsDomain.NaturalPickableRemovalEnabled
            ? new HashSet<string>(
                NormalizeNaturalRemovalPrefabList(GroundworkToolsDomain.NaturalPickableRemovalPrefabs),
                StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);


    private static void Warn(string prefab, string reason)
    {
        string message = $"Skipping cultivation planting for '{prefab}': {reason}.";
        if (ReportedWarnings.Add(message))
        {
            GroundworkPlugin.ModLogger.LogWarning(message);
        }
    }

    private static void WarnNaturalRemoval(string prefab, string reason)
    {
        string message = $"Skipping natural Pickable removal for '{prefab}': {reason}.";
        if (ReportedWarnings.Add(message))
        {
            GroundworkPlugin.ModLogger.LogWarning(message);
        }
    }

    internal static bool IsManagedPiece(Piece piece) => piece != null &&
        (Registrations.ContainsKey(PrefabName(piece)) ||
         IsPlantedPickable(piece.GetComponent<Pickable>()));

    internal static bool CanRemoveNaturalPickable(Player player, Piece? piece)
    {
        if (piece == null)
        {
            return false;
        }

        Pickable? pickable = piece.GetComponent<Pickable>();
        ZNetView? view = piece.GetComponent<ZNetView>();
        return GroundworkToolsDomain.NaturalPickableRemovalEnabled && IsUsingCultivator(player) &&
               pickable != null && view != null && view.IsValid() && !IsPlantedPickable(pickable) &&
               piece.GetCreator() == 0L &&
               NaturalRemovalTargets.Contains(PrefabName(piece));
    }

    internal static bool RestrictsCultivatorRemoval(Player player) =>
        !_originalCanRemove && IsUsingCultivator(player);

    internal static bool HasNaturalRemovalTargets => NaturalRemovalTargets.Count > 0;

    internal static bool IsUsingCultivator(Player player) =>
        _cultivatorTable != null && GameAccess.RightItem(player)?.m_shared?.m_buildPieces == _cultivatorTable;

    private sealed class Registration
    {
        internal readonly string Name;
        internal readonly GameObject Prefab;
        internal readonly Piece Piece;
        internal readonly bool AddedToPieceTable;
        private readonly bool _added;
        private readonly string _name;
        private readonly string _description;
        private readonly Sprite _icon;
        private readonly Piece.PieceCategory _category;
        private readonly bool _enabled, _groundPiece, _groundOnly, _cultivatedGroundOnly, _noInWater,
            _canBeRemoved, _targetNonPlayerBuilt, _randomTarget;
        private readonly Piece.Requirement[] _resources;
        private readonly CraftingStation _craftingStation;
        private readonly EffectList _placeEffect;

        internal Registration(string name, GameObject prefab, Piece piece, bool added, bool addedToPieceTable)
        {
            Name = name;
            Prefab = prefab;
            Piece = piece;
            AddedToPieceTable = addedToPieceTable;
            _added = added;
            _name = piece.m_name;
            _description = piece.m_description;
            _icon = piece.m_icon;
            _category = piece.m_category;
            _enabled = piece.m_enabled;
            _groundPiece = piece.m_groundPiece;
            _groundOnly = piece.m_groundOnly;
            _cultivatedGroundOnly = piece.m_cultivatedGroundOnly;
            _noInWater = piece.m_noInWater;
            _canBeRemoved = piece.m_canBeRemoved;
            _targetNonPlayerBuilt = piece.m_targetNonPlayerBuilt;
            _randomTarget = piece.m_randomTarget;
            _resources = piece.m_resources;
            _craftingStation = piece.m_craftingStation;
            _placeEffect = piece.m_placeEffect;
        }

        internal void Restore(Piece piece)
        {
            if (_added)
            {
                Object.DestroyImmediate(piece);
                return;
            }

            piece.m_name = _name;
            piece.m_description = _description;
            piece.m_icon = _icon;
            piece.m_category = _category;
            piece.m_enabled = _enabled;
            piece.m_groundPiece = _groundPiece;
            piece.m_groundOnly = _groundOnly;
            piece.m_cultivatedGroundOnly = _cultivatedGroundOnly;
            piece.m_noInWater = _noInWater;
            piece.m_canBeRemoved = _canBeRemoved;
            piece.m_targetNonPlayerBuilt = _targetNonPlayerBuilt;
            piece.m_randomTarget = _randomTarget;
            piece.m_resources = _resources;
            piece.m_craftingStation = _craftingStation;
            piece.m_placeEffect = _placeEffect;
        }
    }

    private const string DefaultChances = "0.01, 0.0025";
    internal static GameObject? ResolveRefundSeed(int plantHash, int seedHash, ObjectDB db, ZNetScene scene)
    {
        string? plant = scene.GetPrefab(plantHash)?.name;
        foreach (var recipe in DefaultRecipes)
        {
            if (recipe.Plant != plant) continue;
            if (recipe.Seed.GetStableHashCode() == seedHash)
                return GroundworkSeedItems.Resolve(recipe.Seed, db, scene);
            string? external = PlantationsSeedCompat.RegisteredSeed(plant);
            if (external == null || external.GetStableHashCode() != seedHash) return null;
            GameObject? prefab = db.GetItemPrefab(seedHash);
            return prefab != null && prefab == scene.GetPrefab(seedHash) && prefab.name == external &&
                   prefab.GetComponent<ItemDrop>() != null && prefab.GetComponent<ZNetView>() != null ? prefab : null;
        }
        return null;
    }
    private static readonly (string Plant, string Seed, int Spacing)[] DefaultRecipes =
    [
        ("RaspberryBush", "GW_SeedRaspberry", 2),
        ("Pickable_Mushroom", "GW_SporeMushroom", 1),
        ("Pickable_Dandelion", "GW_SeedDandelion", 1),
        ("BlueberryBush", "GW_SeedBlueberry", 2),
        ("Pickable_Mushroom_yellow", "GW_SporeYellowMushroom", 1),
        ("Pickable_Thistle", "GW_SeedThistle", 1),
        ("CloudberryBush", "GW_SeedCloudberry", 2),
        ("Pickable_SmokePuff", "GW_SporeSmokePuff", 1),
        ("Pickable_Fiddlehead", "GW_SporeFiddlehead", 1),
        ("LingonberryBush", "GW_SeedLingonberry", 2),
        ("Pickable_Mushroom_blue", "GW_SporeBlueMushroom", 1)
    ];

    internal static string DefaultTemplate()
    {
        List<string> sections =
        [
            "# Edit on the server (single-player: edit locally).\n" +
            "# Each planting costs one matching seed or spore and starts empty. See Return Planted Forage Seed in the server config.\n" +
            "# Omit plantable to enable planting and seed drops. Set it to false to turn both off.\n" +
            $"# Optional seedDropChance: {DefaultChances} (wild, planted; before the Farming multiplier).\n" +
            "# Respawn times and Farming settings: pickables.yml."
        ];

        foreach (var recipe in DefaultRecipes)
        {
            bool deepNorth = recipe.Plant == "LingonberryBush";
            string entry = $"- prefab: {recipe.Plant}\n" +
                           $"  spacing: {recipe.Spacing}";
            if (deepNorth) entry += "\n  cultivatedGroundOnly: false\n  biomes: [DeepNorth]";
            if (recipe.Plant == "RaspberryBush")
                entry += "\n  # spacing defaults to 1 metre between plant centers; grid and mass planting use the same distance.\n" +
                         "  # biomes: [Meadows, BlackForest, Plains] # Omit for unrestricted planting.\n" +
                         "  # biomes: [Mistlands] # Also allows EWD biomes with Mistlands nature.\n" +
                         "  # biomes: [MyIndependentBiome] # Independent EWD biome without a nature/terrain alias.";
            if (recipe.Plant == "Pickable_Mushroom_blue")
                entry = "# Optional blue mushroom (not normally available as a vanilla resource; no generated cut remnant):\n# " +
                        entry.Replace("\n", "\n# ");
            sections.Add(entry);
        }

        return string.Join("\n\n", sections) + "\n";
    }
}

[HarmonyPatch(typeof(Pickable), "Awake")]
internal static class PickableCultivationPersistencePatch
{
    private static bool Prepare() => !PlantEverythingCompatSystem.IsActive;

    private static void Postfix(Pickable __instance) => CultivationSystem.EnsurePersistedPlantedPiece(__instance);
}

[HarmonyPatch(typeof(Pickable), "UpdateRespawn")]
internal static class PickableCultivationFirstCyclePatch
{
    private static bool Prepare() => !PlantEverythingCompatSystem.IsActive;

    private static void Prefix(Pickable __instance)
    {
        CultivationSystem.RestorePickedTimeCache(__instance);
        if (string.Equals(Utils.GetPrefabName(__instance.gameObject), PickedVisualSystem.FiddleheadPrefabName, StringComparison.OrdinalIgnoreCase))
        {
            // A peer can receive RPC_SetPicked before the planted marker's ZDO update.
            // Reuse vanilla's periodic call (including non-owners) to restore its foliage.
            PickableRespawnHoverSystem.RefreshHoverProxy(__instance);
        }
    }
}

[HarmonyPatch(typeof(Player), "CheckCanRemovePiece")]
internal static class CultivationRemoveProtectionPatch
{
    private static bool Prepare() => !PlantEverythingCompatSystem.IsActive;

    private static bool Prefix(Player __instance, Piece piece, ref bool __result)
    {
        bool managed = CultivationSystem.IsManagedPiece(piece);
        if (!managed && !CultivationSystem.RestrictsCultivatorRemoval(__instance))
        {
            return true;
        }

        if (managed && (CultivationSystem.IsPlantedPickable(piece.GetComponent<Pickable>()) ||
                        CultivationSystem.CanRemoveNaturalPickable(__instance, piece)))
        {
            return true;
        }

        __result = false;
        return false;
    }
}

// Include pickable/proxy colliders only for this action; keep vanilla distance, ward and removal checks.
[HarmonyPatch(typeof(Player), "RemovePiece")]
internal static class CultivationRemovalRayPatch
{
    private static bool Prepare() => !PlantEverythingCompatSystem.IsActive;

    private static readonly FieldInfo? RemoveMask = AccessTools.Field(typeof(Player), "m_removeRayMask");

    private static void Prefix(Player __instance, out int? __state)
    {
        __state = null;
        if (RemoveMask == null || GameAccess.RightItem(__instance)?.m_shared?.m_name != "$item_cultivator")
        {
            return;
        }

        CultivationSystem.RefreshNaturalRemovalConfig();
        int mask = (int)RemoveMask.GetValue(__instance);
        __state = mask;
        RemoveMask.SetValue(__instance, mask | LayerMask.GetMask("item"));
    }

    private static void Finalizer(Player __instance, int? __state)
    {
        if (__state.HasValue)
        {
            RemoveMask?.SetValue(__instance, __state.Value);
        }
    }
}
