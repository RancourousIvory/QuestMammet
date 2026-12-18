using System;
using System.Collections.Generic;
using System.Linq;

namespace QuestMammet;

public enum MismatchKind
{
    /// <summary>The engine says Available here, but the game draws no offer for it.</summary>
    ExpectedNotDrawn,
    /// <summary>The game draws an offer the engine didn't call Available.</summary>
    DrawnNotExpected,
}

[Serializable]
public sealed class Mismatch
{
    public uint Quest { get; set; }
    public string Name { get; set; } = "";
    public MismatchKind Kind { get; set; }
    public string Zone { get; set; } = "";
    /// <summary>Zone names aren't unique, so this is what ties an entry to its zone.</summary>
    public uint Territory { get; set; }
    public string EngineBucket { get; set; } = "";
    public string EngineRule { get; set; } = "";
    public string EngineReason { get; set; } = "";
    public DateTime FirstSeen { get; set; }
    public DateTime LastSeen { get; set; }
    public int Times { get; set; }
}

/// <summary>Result of comparing the engine with the game's offer markers on the current map.</summary>
public sealed record ZoneCheck(uint TerritoryId, string Zone, DateTime At, int Drawn, int Expected,
    IReadOnlyList<Verdict> ExpectedNotDrawn, IReadOnlyList<(DrawnOffer Offer, Verdict? Verdict)> DrawnNotExpected)
{
    public bool Agrees => ExpectedNotDrawn.Count == 0 && DrawnNotExpected.Count == 0;
}

/// <summary>
/// The engine's prediction for the map you're standing on against what the game draws. Each disagreement is
/// a missing or wrong rule; they're kept per character so they can be turned into rules.json entries.
/// </summary>
public static class LiveCheck
{
    /// <param name="judged">Whether the engine judges a quest at all (see <see cref="QuestData.JudgedByEngine"/>);
    /// offers for quests it doesn't (allied society, repeatable) are left out instead of logged as disagreements.</param>
    public static ZoneCheck Compare(uint territory, IReadOnlyDictionary<uint, Verdict> verdicts, IReadOnlyList<DrawnOffer> drawn, DateTime now,
        Func<uint, bool>? judged = null)
    {
        var here = verdicts.Values.Where(v => v.Quest.Zone?.Territories.Contains(territory) == true).ToList();
        // Quests given in an instanced copy of this map aren't expected here, nor ones offered only at some hours.
        var expected = here.Where(v => v.Bucket == Bucket.Available && v.Quest.IssuerTerritory == territory && !v.Quest.TimeLimited).ToList();
        // Offers on this territory; markers whose territory field is 0 are taken as this territory.
        var drawnHere = drawn.Where(d => (d.TerritoryId == territory || d.TerritoryId == 0) && (judged == null || judged(d.QuestRow))).ToList();
        var drawnIds = drawnHere.Select(d => d.QuestRow).ToHashSet();
        var zone = here.FirstOrDefault()?.Quest.Zone?.Name ?? $"territory {territory}";
        return new ZoneCheck(territory, zone, now, drawnHere.Count, expected.Count,
            expected.Where(v => !drawnIds.Contains(v.Quest.RowId)).ToList(),
            drawnHere.Where(d => verdicts.GetValueOrDefault(d.QuestRow)?.Bucket != Bucket.Available).Select(d => (d, verdicts.GetValueOrDefault(d.QuestRow))).ToList());
    }

    /// <summary>Adds a check's disagreements to the per-character log (keyed by quest and kind).</summary>
    public static void Record(ZoneCheck c, Dictionary<string, Mismatch> log)
    {
        void Add(uint quest, string name, MismatchKind kind, Verdict? v)
        {
            var key = $"{quest}:{kind}";
            if (!log.TryGetValue(key, out var m))
                log[key] = m = new Mismatch { Quest = quest, Name = name, Kind = kind, Zone = c.Zone, Territory = c.TerritoryId, FirstSeen = c.At };
            m.LastSeen = c.At;
            m.Times++;
            m.EngineBucket = v?.Bucket.ToString() ?? "(not in the quest table)";
            m.EngineRule = v?.Rule ?? "";
            m.EngineReason = v?.Reason ?? "";
        }
        foreach (var v in c.ExpectedNotDrawn) Add(v.Quest.RowId, v.Quest.Name, MismatchKind.ExpectedNotDrawn, v);
        foreach (var (d, v) in c.DrawnNotExpected) Add(d.QuestRow, v?.Quest.Name ?? d.Label, MismatchKind.DrawnNotExpected, v);
    }

    /// <summary>Drops logged disagreements for this zone that a newer check no longer shows (quest done, rule fixed, late marker).</summary>
    public static void Resolve(ZoneCheck c, Dictionary<string, Mismatch> log)
    {
        var now = c.ExpectedNotDrawn.Select(v => $"{v.Quest.RowId}:{MismatchKind.ExpectedNotDrawn}")
            .Concat(c.DrawnNotExpected.Select(x => $"{x.Offer.QuestRow}:{MismatchKind.DrawnNotExpected}")).ToHashSet();
        foreach (var key in log.Where(kv => kv.Value.Territory == c.TerritoryId && !now.Contains(kv.Key)).Select(kv => kv.Key).ToList())
            log.Remove(key);
    }
}
