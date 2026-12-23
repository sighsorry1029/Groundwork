using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Configuration;
using BepInEx.Bootstrap;
using HarmonyLib;
using UnityEngine;

namespace Groundwork;

// PoV owns progression; Groundwork can provide planting controls for its MassPlant ability.
internal static class PathOfValheimanCompatSystem
{
    internal const string PluginGuid = "treextr.pathofvalheiman";
    private static readonly int RespawnRateKey = "Groundwork_PoVRespawnRate".GetStableHashCode();
    private static RoutedWildRegrowth? _routedRegrowth;
    internal static bool IsPresent { get; private set; }
    private static Action<string>? _seedWarning;
    internal static bool IsActive { get; private set; }
    internal static Player? ReplantPlayer { get; private set; }
    private static Func<bool>? _massPlantAllowed;
    private static Func<string, bool>? _hasPovStat;
    private static Func<bool, float>? _tightBeds;
    private static Func<float>? _toolArea;
    private static bool _areaWarningLogged;
    private static Func<string, float>? _povTunable;
    private static ConfigEntry<bool>? _wildSowingEnabled;
    private static Func<float>? _pickupRadius;
    private static AccessTools.FieldRef<bool>? _massPicking;
    private static Func<Beehive, int>? _hiveCapacity;
    private static Func<Beehive, float>? _meadowBonus;
    private static Func<ZNetView, string, float>? _creditBonus;
    private static Func<Beehive, bool>? _checkBiome;

    internal static void Initialize(Harmony harmony)
    {
        if (!Chainloader.PluginInfos.TryGetValue(PluginGuid, out var plugin)) return;
        TryInstall(harmony, plugin.Instance.GetType().Assembly, plugin.Metadata.Version,
            GroundworkPlugin.ModLogger.LogInfo, GroundworkPlugin.ModLogger.LogWarning);
    }

    internal static bool TryInstall(Harmony harmony, Assembly assembly, System.Version version,
        Action<string> logInfo, Action<string> logWarning)
    {
        IsPresent = true;
        try
        {
            Install(harmony, assembly);
            TryBindTightBeds(assembly, logWarning);
            TryInstallSeedDrops(harmony, assembly, logWarning);
            TryInstallToolArea(harmony, assembly, logWarning);
            logInfo($"Path of Valheiman {version} compatibility active after callback checks: shared planting/harvesting, growth and hive calculations coordinated; " +
                    (UsesCultivation ? "Wild sowing controls cultivation.yml planting; each planting costs one matching seed or spore." : "cultivation remains with PlantEverything/PoV."));
            return true;
        }
        catch (Exception ex)
        {
            logWarning($"Path of Valheiman {version} compatibility hook installation failed: {ex.Message}");
            return false;
        }
    }

    // Separate from plugin discovery so the actual supplied DLL can be checked in isolated Mono.
    internal static void Install(Harmony harmony, Assembly assembly)
    {
        var installed = new List<MethodInfo>();
        MethodInfo Find(string type, string name, Type result, params Type[] args)
        {
            MethodInfo? method = AccessTools.DeclaredMethod(assembly.GetType("PassiveTree." + type, true), name, args);
            if (method == null || !method.IsStatic || method.ReturnType != result)
                throw new MissingMethodException(type, name);
            return method;
        }
        void Patch(MethodInfo method, string? prefix = null, string? finalizer = null, string? transpiler = null, string? postfix = null)
        {
            HarmonyMethod? Hook(string? name) => name == null ? null : new HarmonyMethod(typeof(PathOfValheimanCompatSystem), name);
            installed.Add(method);
            try { harmony.Patch(method, Hook(prefix), Hook(postfix), Hook(transpiler), Hook(finalizer), null); }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"{method.DeclaringType?.FullName}.{method.Name}: {ex.GetBaseException().Message}", ex);
            }
        }

        try
        {
            FieldInfo? wildSowing = AccessTools.DeclaredField(assembly.GetType("PassiveTree.Plugin", true), "WildSowingEnabled");
            if (wildSowing == null || !wildSowing.IsStatic || wildSowing.FieldType != typeof(ConfigEntry<bool>))
                throw new MissingFieldException("PassiveTree.Plugin", "WildSowingEnabled");
            _wildSowingEnabled = wildSowing.GetValue(null) as ConfigEntry<bool> ??
                                 throw new InvalidOperationException("PoV Wild sowing configuration is not initialized.");
            MethodInfo massPlantAllowed = Find("MassPlant", "get_Allowed", typeof(bool));
            _massPlantAllowed = AccessTools.MethodDelegate<Func<bool>>(massPlantAllowed);
            Type gathering = assembly.GetType("PassiveTree.Gathering", true)!;
            _massPicking = AccessTools.StaticFieldRefAccess<bool>(AccessTools.DeclaredField(gathering, "massPicking"));
            Type stat = assembly.GetType("PassiveTree.Stat", true)!;
            Type stats = assembly.GetType("PassiveTree.StatSet", true)!;
            var value = Expression.Variable(stats, "stats");
            _pickupRadius = Expression.Lambda<Func<float>>(Expression.Block(new[] { value },
                Expression.Assign(value, Expression.Call(Find("Gathering", "get_S", stats))),
                Expression.Condition(Expression.Equal(value, Expression.Constant(null, stats)), Expression.Constant(0f),
                    Expression.Call(value, AccessTools.DeclaredMethod(stats, "Get", new[] { stat }),
                        Expression.Constant(Enum.Parse(stat, "MassPickupRadius"), stat))))).Compile();
            _hiveCapacity = AccessTools.MethodDelegate<Func<Beehive, int>>(Find("CraftBee", "Max", typeof(int), typeof(Beehive)));
            _meadowBonus = AccessTools.MethodDelegate<Func<Beehive, float>>(Find("CraftBee", "MeadowBonus", typeof(float), typeof(Beehive)));
            _creditBonus = AccessTools.MethodDelegate<Func<ZNetView, string, float>>(Find("Credit", "Bonus", typeof(float), typeof(ZNetView), typeof(string)));
            _checkBiome = AccessTools.MethodDelegate<Func<Beehive, bool>>(AccessTools.DeclaredMethod(typeof(Beehive), "CheckBiome", Type.EmptyTypes));

            Patch(Find("Gathering+Pickable_Interact", "Postfix", typeof(void), typeof(Pickable), typeof(Humanoid), typeof(bool)),
                prefix: nameof(BeginGather), finalizer: nameof(EndGather));
            Patch(Find("AirHarvest", "Tick", typeof(void)),
                prefix: nameof(BeginAirHarvest), finalizer: nameof(EndAirHarvest));
            Patch(Find("Farming+Plant_GetGrowTime", "Postfix", typeof(void), typeof(Plant), typeof(float).MakeByRefType()),
                prefix: nameof(ApplyPlantBaseTime));
            MethodInfo wild = Find("Farming+Pickable_Interact_Wild", "Postfix", typeof(void), typeof(Pickable), typeof(Humanoid), typeof(bool));
            if (assembly.GetType("PassiveTree.Farming+Regrowth") != null)
            {
                _routedRegrowth = new RoutedWildRegrowth(wild);
                Patch(wild, transpiler: nameof(UseHarvestSnapshotForRegrowth));
            }
            else
                Patch(wild, transpiler: nameof(StoreRespawnRateInsteadOfBackdating));
            Patch(Find("CraftFarmer", "Replant", typeof(void), typeof(Pickable), typeof(Player)),
                prefix: nameof(BeginReplant), finalizer: nameof(EndReplant));
            Patch(Find("CraftFarmer+Plant_Hover", "Postfix", typeof(void), typeof(Plant), typeof(string).MakeByRefType()),
                prefix: nameof(AllowBedWatchTimer), transpiler: nameof(UseRemainingGrowthTime));
            Patch(Find("MassPlant", "Free", typeof(bool), typeof(Plant), typeof(Vector3)), postfix: nameof(CheckPlantBiome));

            Type borrowed = assembly.GetType("PassiveTree.Borrowed", true)!;
            Patch(Find("Conveniences+Beehive_UpdateBees", "Prefix", typeof(void), typeof(Beehive), borrowed.MakeByRefType()),
                transpiler: nameof(KeepHiveTimeUnmodified));
            foreach (string type in new[] { "CraftBee+Hive_Update", "CraftBee+Hive_Hover" })
                Patch(Find(type, "Prefix", typeof(void), typeof(Beehive), typeof(int).MakeByRefType()),
                    transpiler: nameof(KeepHiveCapacityUnmodified));
            Patch(Find("CraftBee", "Swarming", typeof(void), typeof(Beehive)), transpiler: nameof(UseEffectiveHiveCapacity));
            Patch(Find("CraftWorkHooks+Honey", "Postfix", typeof(void), typeof(Beehive), typeof(int)),
                transpiler: nameof(UseEffectiveHiveCapacity));

            // Older PoV releases without the public stats API keep the existing handoff.
            // Bind once, but read the live ability so refunds and character changes need no cache.
            Type? publicStats = assembly.GetType("Valheiman.Api.Stats");
            if (publicStats != null)
            {
                MethodInfo? hasStat = publicStats.GetMethod("Has", BindingFlags.Public | BindingFlags.Static,
                    null, new[] { typeof(string) }, null);
                if (hasStat == null || hasStat.ReturnType != typeof(bool))
                    throw new MissingMethodException("Valheiman.Api.Stats", "Has(string)");
                _hasPovStat = (Func<string, bool>)Delegate.CreateDelegate(typeof(Func<string, bool>), hasStat);
                Patch(massPlantAllowed, postfix: nameof(UseGroundworkPlanting));
            }
            Patch(Find("WildSowing", "Sync", typeof(void)), prefix: nameof(BeginWildSowingSync),
                postfix: nameof(EndWildSowingSync), transpiler: nameof(UseCultivationRecipes));
            IsActive = true;
        }
        catch (Exception installError)
        {
            // Never leave only the field-neutralizing half of an adapter installed.
            var errors = new List<Exception> { installError };
            foreach (MethodInfo method in installed.AsEnumerable().Reverse())
            {
                try { harmony.Unpatch(method, HarmonyPatchType.All, harmony.Id); }
                catch (Exception rollbackError) { errors.Add(rollbackError); }
            }
            ClearHooks();
            if (errors.Count > 1) throw new AggregateException("PoV hook installation and rollback failed.", errors);
            throw;
        }
    }

    internal static void Shutdown()
    {
        IsPresent = false;
        ClearHooks();
    }

    private static void ClearHooks()
    {
        IsActive = false;
        _routedRegrowth = null;
        ReplantPlayer = null;
        _massPlantAllowed = null;
        _hasPovStat = null;
        _tightBeds = null;
        _toolArea = null;
        _areaWarningLogged = false;
        _povTunable = null;
        _seedWarning = null;
        _wildSowingEnabled = null;
        _pickupRadius = null;
        _massPicking = null;
        _hiveCapacity = null;
        _meadowBonus = null;
        _creditBonus = null;
        _checkBiome = null;
    }

    internal static bool OwnsPlanting(Player player, Piece? piece = null)
    {
        if (!IsActive || UsesMassPlantingNodes || player == null || player != Player.m_localPlayer || !_massPlantAllowed!()) return false;
        GameObject? target = piece != null ? piece.gameObject : GameAccess.PlacementGhost(player);
        return target != null && target.GetComponent<Plant>() != null;
    }

    internal static bool UsesMassPlantingNodes => IsActive && _hasPovStat != null;
    internal static bool MassPlantingUnlocked => UsesMassPlantingNodes &&
        (GroundworkPlugin.Compatibility.RequirePoVBroadSowing?.Value == false || _hasPovStat!("MassPlant"));

    // PoV owns the planter's stamp and the later NoSpace recheck. Never shrink a
    // bed on the strength of a talent alone if either half is missing.
    private static void TryBindTightBeds(Assembly assembly, Action<string> warn)
    {
        if (!UsesMassPlantingNodes) return;
        try
        {
            var farming = assembly.GetType("PassiveTree.Farming", true)!;
            var share = AccessTools.DeclaredPropertyGetter(farming, "CrowdShare");
            if (share == null) return;
            var readShare = (Func<float>)share.CreateDelegate(typeof(Func<float>));
            var stamp = AccessTools.DeclaredMethod(assembly.GetType("PassiveTree.Farming+Piece_SetCreator", true),
                "Postfix", [typeof(Piece), typeof(long)]);
            var health = AccessTools.DeclaredMethod(assembly.GetType("PassiveTree.Farming+Plant_UpdateHealth", true),
                "Postfix", [typeof(Plant)]);
            var room = AccessTools.DeclaredMethod(farming, "Room", [typeof(Plant), typeof(Vector3), typeof(float)]);
            var creator = AccessTools.DeclaredMethod(typeof(Piece), nameof(Piece.SetCreator));
            var update = AccessTools.DeclaredMethod(typeof(Plant), nameof(Plant.UpdateHealth), [typeof(double)]);
            var creditStamp = AccessTools.DeclaredMethod(assembly.GetType("PassiveTree.Credit", true), "Stamp");
            var write = PatchProcessor.GetCurrentInstructions(stamp);
            var check = PatchProcessor.GetCurrentInstructions(health);
            static bool Crowd(CodeInstruction c) => c.opcode == OpCodes.Ldstr && Equals(c.operand, "crowd");
            if (!write.Any(Crowd) || !write.Any(c => c.Calls(creditStamp)) ||
                !check.Any(Crowd) || !check.Any(c => c.Calls(_creditBonus!.Method)) ||
                !check.Any(c => c.Calls(share)) || !check.Any(c => c.Calls(room)))
                throw new InvalidOperationException("Unrecognized PoV crowd stamp or growth check.");

            static bool Installed(MethodInfo target, MethodInfo hook) =>
                Harmony.GetPatchInfo(target)?.Postfixes.Count(p => p.owner == PluginGuid && p.PatchMethod == hook) == 1;
            bool Ready() => Installed(creator, stamp) && Installed(update, health);
            bool ready = Ready();
            bool warned = false;
            float Share(bool verifyHooks)
            {
                // Recheck registrations at placement, never per preview slot. The
                // current character and the host's tuning may change at any time.
                if (!_hasPovStat!("PlantCrowding")) return 1f;
                if (verifyHooks) ready = Ready();
                if (!ready && verifyHooks && !warned)
                {
                    warned = true;
                    warn("PoV Tight Beds needs both planting and growth hooks. Using normal spacing.");
                }
                float value = ready ? readShare() : 1f;
                return value > 0f && value < 1f ? value : 1f;
            }
            _tightBeds = verifyHooks =>
            {
                try { return Share(verifyHooks); }
                catch (Exception e)
                {
                    _tightBeds = null;
                    warn($"PoV Tight Beds disabled, using normal spacing: {e.GetBaseException().Message}");
                    return 1f;
                }
            };
        }
        catch (Exception e)
        {
            warn($"PoV Tight Beds unavailable, using normal spacing: {e.GetBaseException().Message}");
        }
    }

    internal static float TightBedsShare(bool verifyHooks) =>
        _tightBeds != null && GroundworkPlugin.Compatibility.UsePoVTightBeds?.Value == true ? _tightBeds(verifyHooks) : 1f;

    internal static bool HasTightBedsCredit(Plant plant) =>
        _creditBonus != null && _creditBonus(GameAccess.PlantView(plant), "crowd") > 0f;

    // Only replace PoV's terrain substitution where Groundwork will apply the brush.
    // Its terrain registration, pickaxe attack and direct PlacePiece calls stay native.
    private static bool AllowPoVSoil(Player __0, Piece __1) =>
        _toolArea == null || !TerrainToolRangeSystem.ControlsSoil(__0, __1);

    private static void TryInstallToolArea(Harmony harmony, Assembly assembly, Action<string> warn)
    {
        var soil = assembly.GetType("PassiveTree.PickaxeDigArea+PlaceSoil");
        if (soil == null) return;
        try
        {
            var hook = AccessTools.DeclaredMethod(soil, "Prefix", [typeof(Player), typeof(Piece).MakeByRefType()]);
            var place = AccessTools.DeclaredMethod(typeof(Player), nameof(Player.PlacePiece));
            if (hook == null || !hook.IsStatic || hook.ReturnType != typeof(void) ||
                Harmony.GetPatchInfo(place)?.Prefixes.Count(p => p.owner == PluginGuid && p.PatchMethod == hook) != 1)
                throw new MissingMethodException("Active PoV PlaceSoil.Prefix");

            // Match Subjects.Of(Tool).Require(Tool) once. Global AreaPct does not qualify.
            Type Pov(string name) => assembly.GetType("PassiveTree." + name, true)!;
            var subject = Pov("Subject");
            var subjects = Pov("Subjects");
            var tool = Enum.Parse(subject, "Tool");
            var list = Array.CreateInstance(subject, 1);
            list.SetValue(tool, 0);
            var scope = AccessTools.DeclaredMethod(subjects, "Of", [subject.MakeArrayType()]).Invoke(null, [list]);
            scope = AccessTools.DeclaredMethod(subjects, "Require", [subject, subject]).Invoke(scope, [tool, Enum.Parse(subject, "None")]);
            var stat = Pov("Stat");
            var stats = Pov("StatSet");
            var current = Expression.Variable(stats);
            var read = Expression.Lambda<Func<float>>(Expression.Block([current],
                Expression.Assign(current, Expression.Call(AccessTools.DeclaredPropertyGetter(Pov("Gathering"), "S"))),
                Expression.Condition(Expression.Equal(current, Expression.Constant(null, stats)), Expression.Constant(0f),
                    Expression.Call(current, AccessTools.DeclaredMethod(stats, "Get", [stat, subjects]),
                        Expression.Constant(Enum.Parse(stat, "AreaPct")), Expression.Constant(scope, subjects))))).Compile();
            harmony.Patch(hook, prefix: new HarmonyMethod(typeof(PathOfValheimanCompatSystem), nameof(AllowPoVSoil)));
            _toolArea = read;
        }
        catch (Exception error)
        {
            warn($"PoV terrain coordination unavailable, retaining original handlers: {error.GetBaseException().Message}");
        }
    }

    // Four ranks of 10% each, rounded as in PlaceSoil. Never cache the character's stats.
    internal static int ToolAreaRank()
    {
        if (_toolArea == null || GroundworkPlugin.Compatibility.RequirePoVToolArea?.Value == false) return 4;
        if (!Player.m_localPlayer) return 0;
        try { return Mathf.Clamp(Mathf.RoundToInt(_toolArea() * 100f / 10f), 0, 4); }
        catch (Exception error)
        {
            // A failing optional callback must not break placement or grant the full radius.
            if (!_areaWarningLogged)
            {
                _areaWarningLogged = true;
                GroundworkPlugin.ModLogger.LogWarning($"PoV tool area unavailable, using the base radius: {error.GetBaseException().Message}");
            }
            return 0;
        }
    }

    internal static bool CanCoordinateSeedDrops => IsActive && _povTunable != null;
    internal static bool RequiresCuttings => IsPresent && GroundworkPlugin.Compatibility.RequirePoVCuttings?.Value != false;

    private static bool CuttingsChancePositive => _povTunable!("cuttings.chance") > 0f;

    internal static bool CuttingsRewardAvailable()
    {
        // The catalog and the object owner must never query the local character's nodes.
        try { return CanCoordinateSeedDrops && CuttingsChancePositive; }
        catch (Exception) { return false; }
    }

    // Stats.Has is for the local character. Evaluate on the harvesting client, never on a remote target owner.
    internal static bool LocalCuttingsUnlocked
    {
        get
        {
            if (!CanCoordinateSeedDrops) return false;
            try { return CuttingsChancePositive && (!RequiresCuttings || _hasPovStat!("Cuttings")); }
            catch (Exception ex)
            {
                _povTunable = null;
                CultivationSystem.InvalidateSeedProviders();
                _seedWarning?.Invoke($"Cannot read Cuttings. Keeping PoV's seed drops: {ex.GetBaseException().Message}");
                return false;
            }
        }
    }

    private static void TryInstallSeedDrops(Harmony harmony, Assembly assembly, Action<string> logWarning)
    {
        if (_hasPovStat == null || PlantEverythingCompatSystem.IsActive) return;
        MethodInfo transpiler = Helper(nameof(UseCultivationSeeds));
        MethodInfo? reward = null;
        try
        {
            Type gathering = assembly.GetType("PassiveTree.Gathering+Pickable_Interact", true)!;
            MethodInfo standing = AccessTools.DeclaredMethod(gathering, "Prefix", [typeof(Pickable), typeof(bool).MakeByRefType()]);
            reward = AccessTools.DeclaredMethod(gathering, "Postfix", [typeof(Pickable), typeof(Humanoid), typeof(bool)]);
            MethodInfo interact = AccessTools.DeclaredMethod(typeof(Pickable), nameof(Pickable.Interact), [typeof(Humanoid), typeof(bool), typeof(bool)]);
            var hooks = Harmony.GetPatchInfo(interact);
            if (hooks == null || !hooks.Prefixes.Any(p => p.owner == PluginGuid && p.PatchMethod == standing) ||
                !hooks.Postfixes.Any(p => p.owner == PluginGuid && p.PatchMethod == reward))
                throw new InvalidOperationException("PoV's gathering prefix and postfix are not both installed on Pickable.Interact.");

            MethodInfo tunable = AccessTools.DeclaredMethod(assembly.GetType("PassiveTree.Tunables", true), "Of", [typeof(string)]);
            var readChance = (Func<string, float>)Delegate.CreateDelegate(typeof(Func<string, float>), tunable);
            harmony.Patch(reward, transpiler: new HarmonyMethod(transpiler) { priority = Priority.Last });
            _povTunable = readChance;
            _seedWarning = logWarning;
        }
        catch (Exception ex)
        {
            _povTunable = null;
            logWarning($"PoV Cuttings seed handoff unavailable; keeping PoV's seed drops: {ex.GetBaseException().Message}");
            // A failed seed hook must not unpatch range-harvest coordination on the same callback.
            if (reward != null && Harmony.GetPatchInfo(reward)?.Transpilers.Any(p => p.PatchMethod == transpiler) == true)
            {
                try { harmony.Unpatch(reward, transpiler); }
                catch (Exception rollback) { logWarning($"Could not remove the inactive PoV seed hook: {rollback.Message}"); }
            }
        }
    }

    private static bool AllowPovCuttings(bool unlocked, Pickable pickable) =>
        unlocked && !(CanCoordinateSeedDrops && CultivationSeedSystem.ClaimsPickable(pickable));

    private static IEnumerable<CodeInstruction> UseCultivationSeeds(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        var code = instructions.ToList();
        Assembly pov = original.Module.Assembly;
        Type stat = pov.GetType("PassiveTree.Stat", true)!;
        MethodInfo has = AccessTools.DeclaredMethod(pov.GetType("PassiveTree.StatSet", true), "Has", [stat]);
        MethodInfo tunable = AccessTools.DeclaredMethod(pov.GetType("PassiveTree.Tunables", true), "Of", [typeof(string)]);
        MethodInfo seedFor = AccessTools.DeclaredMethod(pov.GetType("PassiveTree.CraftItems", true), "SeedFor", [typeof(string)]);
        int chance = SingleMatch(code, c => c.opcode == OpCodes.Ldstr && Equals(c.operand, "cuttings.chance"));
        int seed = SingleMatch(code, c => c.Calls(seedFor));
        if (chance < 5 || chance + 2 >= code.Count || !code[chance - 4].LoadsConstant((Enum)Enum.Parse(stat, "Cuttings")) ||
            !code[chance - 3].Calls(has) || has.IsStatic || has.ReturnType != typeof(bool) ||
            (code[chance - 2].opcode != OpCodes.Brfalse && code[chance - 2].opcode != OpCodes.Brfalse_S) ||
            code[chance - 2].operand is not Label skip || !code[chance - 1].Calls(AccessTools.PropertyGetter(typeof(UnityEngine.Random), "value")) ||
            !code[chance + 1].Calls(tunable) || (code[chance + 2].opcode != OpCodes.Bge_Un && code[chance + 2].opcode != OpCodes.Bge_Un_S))
            throw new InvalidOperationException("PoV's Cuttings eligibility or probability gate changed.");

        // The disabled branch must contain only resolution of this target's seed and one bonus drop.
        // 6.0 accepts one more optional ItemData argument at the same drop site than 5.1.
        int afterDrop = code.FindIndex(seed + 1, c => c.labels.Contains(skip));
        if (seed != chance + 13 || (afterDrop != seed + 15 && afterDrop != seed + 16) ||
            !code[chance + 3].IsLdarg(0) || !code[chance + 4].LoadsField(AccessTools.Field(typeof(Pickable), nameof(Pickable.m_itemPrefab))) ||
            !code[chance + 10].IsLdarg(0) || !code[chance + 11].LoadsField(AccessTools.Field(typeof(Pickable), nameof(Pickable.m_itemPrefab))) ||
            !code[seed + 8].IsLdarg(0) || !code[seed + 9].LoadsConstant(1L) ||
            // Harmony can give distinct labels to branches landing on the very same instruction.
            code[chance + 2].operand is not Label chanceSkip || !code[afterDrop].labels.Contains(chanceSkip) ||
            code[seed + 5].operand is not Label missingSeed || !code[afterDrop].labels.Contains(missingSeed) ||
            code[afterDrop - 1].opcode != OpCodes.Call ||
            code[afterDrop - 1].operand is not MethodInfo drop || drop.DeclaringType?.FullName != "PassiveTree.Gathering" ||
            drop.Name != "BonusDrop" || !drop.IsStatic || drop.ReturnType != typeof(void))
            throw new InvalidOperationException("PoV's Cuttings seed reward changed.");
        Type[] args = drop.GetParameters().Select(p => p.ParameterType).ToArray();
        Type[] expected = [typeof(Player), typeof(GameObject), typeof(Pickable), typeof(int), typeof(Vector3?), typeof(bool)];
        if (!args.SequenceEqual(expected) && !args.SequenceEqual(expected.Append(typeof(ItemDrop.ItemData))))
            throw new InvalidOperationException("PoV's bonus drop signature changed.");
        MethodInfo exists = AccessTools.DeclaredMethod(typeof(UnityEngine.Object), "op_Inequality");
        var rewardCalls = code.Skip(chance + 3).Take(afterDrop - chance - 3)
            .Where(c => c.opcode.FlowControl == FlowControl.Call).Select(c => c.operand);
        if (!rewardCalls.SequenceEqual(new[] { exists, AccessTools.PropertyGetter(typeof(UnityEngine.Object), "name"), seedFor, exists, drop }))
            throw new InvalidOperationException("PoV's Cuttings branch contains additional or changed calls.");

        // Keep the original target, vanilla seed lookup, RNG and all other PoV rewards for unclaimed species.
        var target = new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(code[chance - 2]).MoveBlocksFrom(code[chance - 2]);
        code.InsertRange(chance - 2, [target, new CodeInstruction(OpCodes.Call, Helper(nameof(AllowPovCuttings)))]);
        return code;
    }

    // Empty/disabled YAML recipes still belong to Groundwork. They must not reopen PoV's
    // alternative recipes. PlantEverything retains its existing independent provider policy.
    internal static bool UsesCultivation => IsActive && _wildSowingEnabled != null && !PlantEverythingCompatSystem.IsActive;
    internal static bool CultivationEnabled => !UsesCultivation || _wildSowingEnabled!.Value;

    private static bool AllowPovWildSowing(bool enabled) => enabled && !UsesCultivation;

    private static void BeginWildSowingSync(bool ___inTable, out bool __state) => __state = ___inTable;

    private static void EndWildSowingSync(bool ___inTable, bool __state)
    {
        if (UsesCultivation && __state != ___inTable)
            CultivationSystem.RefreshAvailablePieces();
    }

    private static IEnumerable<CodeInstruction> UseCultivationRecipes(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        int field = SingleMatch(code, c => c.opcode == OpCodes.Ldsfld && c.operand is FieldInfo f &&
            f.DeclaringType?.FullName == "PassiveTree.Plugin" && f.Name == "WildSowingEnabled" &&
            f.FieldType == typeof(ConfigEntry<bool>));
        MethodInfo getter = AccessTools.PropertyGetter(typeof(ConfigEntry<bool>), nameof(ConfigEntry<bool>.Value));
        int read = SingleMatch(code, c => c.Calls(getter));
        if (read != field + 1)
            throw new InvalidOperationException("PoV Wild sowing configuration read changed.");
        // Filter only Sync's local decision; never write PoV's effective/server configuration.
        code.Insert(read + 1, new CodeInstruction(OpCodes.Call, Helper(nameof(AllowPovWildSowing))));
        return code;
    }

    private static void UseGroundworkPlanting(ref bool __result)
    {
        // This gate is shared by PoV's additional placements, wheel input and preview.
        // Leave its finalizers and Clear path intact; GW's toggle governs multi-plant placement.
        if (UsesMassPlantingNodes) __result = false;
    }

    internal static bool OwnsRangeHarvest => IsActive && (_massPicking!() || _pickupRadius!() > 0f);

    private static void BeginGather(out bool? __state)
    {
        __state = null;
        if (!FarmingSkillSystem.RangePickupSuppressed) return;
        __state = _massPicking!();
        _massPicking!() = true;
    }

    private static void EndGather(bool? __state)
    {
        if (__state.HasValue) _massPicking!() = __state.Value;
    }

    private static void ApplyPlantBaseTime(Plant __0, ref float __1) => FarmingSkillSystem.ApplyConfiguredPlantGrowTime(__0, ref __1);

    private static void BeginReplant(Player __1, out Player? __state)
    {
        __state = ReplantPlayer;
        ReplantPlayer = __1;
    }

    private static void EndReplant(Player? __state) => ReplantPlayer = __state;

    private static bool AllowBedWatchTimer(Plant __0) => GroundworkToolsDomain.CropHoverHintMode == GroundworkPlugin.HoverHintMode.Off ||
        __0 == null || __0.GetStatus() != Plant.Status.Healthy;

    private static void BeginAirHarvest(out FarmingSkillSystem.RangePickupSuppression __state) => __state = FarmingSkillSystem.SuppressRangePickup();
    private static void EndAirHarvest(FarmingSkillSystem.RangePickupSuppression __state) => __state.Dispose();

    private static double RemainingGrowthTime(Plant plant) => FarmingSkillSystem.TryGetPlantRemainingGrowthSeconds(plant, out float seconds)
        ? seconds : 0d;

    private static void CheckPlantBiome(Plant __0, Vector3 __1, ref bool __result)
    {
        // Only explicit administrator overrides outrank PoV's own planting policy.
        if (__result && GrowthOverrideSystem.TryGetPlantRule(__0, out var rule) && rule.HasBiomeOverride)
            __result = GrowthOverrideSystem.IsBiomeAllowed(rule.BiomeMask, Heightmap.FindHeightmap(__1), __1);
    }

    internal static int HiveBaseCapacity(Beehive hive) => IsActive ? _hiveCapacity!(hive) : hive.m_maxHoney;
    private static int EffectiveHiveCapacity(Beehive hive) => BeehivePollinationSystem.GetEffectiveMaxHoney(hive);
    internal static bool CheckHiveBiome(Beehive hive) => _checkBiome!(hive);

    internal static float HiveSpeedMultiplier(Beehive hive)
    {
        if (!IsActive) return 1f;
        float bonus = _creditBonus!(GameAccess.BeehiveView(hive), "hive") + _meadowBonus!(hive);
        // Match Borrowed.Faster, including validation of the sum rather than its individual terms.
        return bonus > 0f && !float.IsNaN(bonus) && !float.IsInfinity(bonus) ? 1f + bonus : 1f;
    }

    private static void StoreRespawnRate(ZDO zdo, int unusedKey, long unusedTime, float multiplier)
    {
        // Executed at PoV's original owner-checked write site. Keep vanilla's actual cycle start.
        zdo.Set(RespawnRateKey, ValidRate(multiplier));
    }

    internal static bool WasStanding(Pickable target, Humanoid actor) =>
        _routedRegrowth != null && actor != null && actor == Player.m_localPlayer && _routedRegrowth.Standing(target);

    internal static float HarvestRate(Pickable target, bool wasStanding) =>
        wasStanding && _routedRegrowth != null ? _routedRegrowth.HarvestRate(target) : 1f;

    internal static void ApplyHarvestRate(Pickable target, ZDO zdo, float rate)
    {
        if (_routedRegrowth == null) return;
        float current = RoutedWildRegrowth.HasBonus(rate) && _routedRegrowth.Eligible(target) ? rate : 1f;
        if (zdo.GetFloat(RespawnRateKey, 1f) != current)
            zdo.Set(RespawnRateKey, current);
    }

    private static IEnumerable<CodeInstruction> UseHarvestSnapshotForRegrowth(IEnumerable<CodeInstruction> instructions) =>
        _routedRegrowth!.ReplaceDispatch(instructions);

    private static float ValidRate(float rate) => rate > 1f && !float.IsNaN(rate) && !float.IsInfinity(rate) ? rate : 1f;

    internal static float RespawnRate(ZDO zdo) => IsActive ? ValidRate(zdo.GetFloat(RespawnRateKey, 1f)) : 1f;

    internal static void ResetRespawnRate(Pickable pickable, bool picked)
    {
        // The routed adapter commits after RPC_Pick succeeds. A repeated SetPicked(true)
        // for that same cycle must not erase it. SetPicked(false) ends the cycle.
        if (!IsActive || pickable == null || (picked && _routedRegrowth != null)) return;
        ZNetView view = GameAccess.PickableView(pickable);
        if (view != null && view.IsValid() && view.IsOwner() && view.GetZDO().GetFloat(RespawnRateKey, 1f) != 1f)
            view.GetZDO().Set(RespawnRateKey, 1f);
    }

    private static int SingleMatch(List<CodeInstruction> code, Predicate<CodeInstruction> match)
    {
        int index = code.FindIndex(match);
        if (index < 0 || code.FindIndex(index + 1, match) >= 0)
            throw new InvalidOperationException("PoV callback IL did not match the reviewed single operation.");
        return index;
    }

    private static MethodInfo Helper(string name) => AccessTools.DeclaredMethod(typeof(PathOfValheimanCompatSystem), name);

    private static IEnumerable<CodeInstruction> KeepHiveTimeUnmodified(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        int index = SingleMatch(code, c => c.opcode == OpCodes.Call && c.operand is MethodInfo m && m.IsStatic &&
            m.DeclaringType?.FullName == "PassiveTree.Borrowed" && m.ReturnType == m.DeclaringType &&
            m.Name == "Faster" && m.GetParameters().Select(p => p.ParameterType).SequenceEqual(new[] { typeof(float).MakeByRefType(), typeof(float) }));
        var pop = new CodeInstruction(OpCodes.Pop).MoveLabelsFrom(code[index]).MoveBlocksFrom(code[index]);
        code.InsertRange(index, new[] { pop, new CodeInstruction(OpCodes.Ldc_R4, 0f) });
        return code;
    }

    private static bool CallsHiveMax(CodeInstruction c) => c.opcode == OpCodes.Call && c.operand is MethodInfo m && m.IsStatic && m.DeclaringType?.FullName == "PassiveTree.CraftBee" &&
        m.Name == "Max" && m.ReturnType == typeof(int) && m.GetParameters().Select(p => p.ParameterType).SequenceEqual(new[] { typeof(Beehive) });

    private static IEnumerable<CodeInstruction> KeepHiveCapacityUnmodified(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        int index = SingleMatch(code, CallsHiveMax);
        code[index].opcode = OpCodes.Ldfld;
        code[index].operand = AccessTools.Field(typeof(Beehive), nameof(Beehive.m_maxHoney));
        return code;
    }

    private static IEnumerable<CodeInstruction> UseEffectiveHiveCapacity(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        FieldInfo capacity = AccessTools.Field(typeof(Beehive), nameof(Beehive.m_maxHoney));
        int index = SingleMatch(code, c => CallsHiveMax(c) || c.LoadsField(capacity));
        code[index].opcode = OpCodes.Call;
        code[index].operand = Helper(nameof(EffectiveHiveCapacity));
        return code;
    }

    private static IEnumerable<CodeInstruction> StoreRespawnRateInsteadOfBackdating(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        int apply = SingleMatch(code, c => (c.opcode == OpCodes.Call || c.opcode == OpCodes.Callvirt) &&
            c.operand is MethodInfo m && !m.IsStatic && m.DeclaringType?.FullName == "PassiveTree.StatSet" &&
            m.Name == "Apply" && m.ReturnType == typeof(float) && m.GetParameters() is var args && args.Length == 2 &&
            args[0].ParameterType.FullName == "PassiveTree.Stat" && args[0].ParameterType.IsEnum && args[1].ParameterType == typeof(float));
        if (apply + 1 >= code.Count)
            throw new InvalidOperationException("PoV wild growth multiplier local was not found.");
        CodeInstruction store = code[apply + 1];
        CodeInstruction load = store.opcode == OpCodes.Stloc_0 ? new CodeInstruction(OpCodes.Ldloc_0) :
            store.opcode == OpCodes.Stloc_1 ? new CodeInstruction(OpCodes.Ldloc_1) :
            store.opcode == OpCodes.Stloc_2 ? new CodeInstruction(OpCodes.Ldloc_2) :
            store.opcode == OpCodes.Stloc_3 ? new CodeInstruction(OpCodes.Ldloc_3) :
            store.opcode == OpCodes.Stloc || store.opcode == OpCodes.Stloc_S ? new CodeInstruction(OpCodes.Ldloc, store.operand) :
            throw new InvalidOperationException("PoV wild growth multiplier local was not found.");
        SingleMatch(code, c => c.LoadsField(AccessTools.Field(typeof(ZDOVars), nameof(ZDOVars.s_pickedTime))));
        int set = SingleMatch(code, c => c.Calls(AccessTools.Method(typeof(ZDO), nameof(ZDO.Set), new[] { typeof(int), typeof(long) })));
        load.MoveLabelsFrom(code[set]).MoveBlocksFrom(code[set]);
        code[set].opcode = OpCodes.Call;
        code[set].operand = Helper(nameof(StoreRespawnRate));
        code.Insert(set, load);
        return code;
    }

    private static IEnumerable<CodeInstruction> UseRemainingGrowthTime(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        int grow = SingleMatch(code, c => c.Calls(AccessTools.DeclaredMethod(typeof(Plant), "GetGrowTime")));
        if (grow + 4 >= code.Count || code[grow + 1].opcode != OpCodes.Conv_R8 || code[grow + 2].opcode != OpCodes.Ldarg_0 ||
            !code[grow + 3].Calls(AccessTools.DeclaredMethod(typeof(Plant), "TimeSincePlanted")) || code[grow + 4].opcode != OpCodes.Sub)
            throw new InvalidOperationException("PoV Bed Watch timer expression changed.");
        code[grow].opcode = OpCodes.Call;
        code[grow].operand = Helper(nameof(RemainingGrowthTime));
        for (int i = grow + 1; i <= grow + 4; i++)
        {
            code[i].opcode = OpCodes.Nop;
            code[i].operand = null;
        }
        return code;
    }
}
