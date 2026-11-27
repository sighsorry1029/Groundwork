using System;
using System.Collections.Generic;
using System.Linq;
using Row = (string Plant, string Seed, float WildChance, float PlantedChance, float Farming100, bool RequiresCuttings);

namespace Groundwork;

/// <summary>Read-only forage harvest information for optional integrations. Call on the game thread.</summary>
public static class CultivationSeedCatalog
{
    private sealed class Snapshot(Row[] rows)
    {
        internal readonly Row[] Rows = rows;
    }

    private static readonly List<Row> Pending = new();
    private static Snapshot _current = new([]);

    /// <summary>An opaque token. Compare by reference to detect changes in the visible rules.</summary>
    public static object GetRevision() => Read();

    /// <summary>Visits each enabled bonus drop of one seed. Arguments are the harvested prefab ID,
    /// seed item ID, wild and Groundwork-planted base probabilities (0 to 1), multiplier at Farming
    /// level 100, and whether the harvesting player needs PoV Cuttings. The final chance caps at 1.</summary>
    public static void VisitHarvestSeeds(Action<string, string, float, float, float, bool> visit)
    {
        if (visit == null) throw new ArgumentNullException(nameof(visit));
        foreach (var row in Read().Rows)
            visit(row.Plant, row.Seed, row.WildChance, row.PlantedChance, row.Farming100, row.RequiresCuttings);
    }

    private static Snapshot Read()
    {
        // Read live provider settings only when requested. Call visitors on a snapshot so
        // they can query again or reload the settings without changing the rows in flight.
        Pending.Clear();
        CultivationSeedSystem.CollectHarvestSeeds(Collect);
        if (Pending.Count != _current.Rows.Length || !Pending.SequenceEqual(_current.Rows))
            _current = new Snapshot(Pending.ToArray());
        return _current;
    }

    private static void Collect(string plant, string seed, float wild, float planted, float multiplier, bool cuttings) =>
        Pending.Add((plant, seed, wild, planted, multiplier, cuttings));
}
