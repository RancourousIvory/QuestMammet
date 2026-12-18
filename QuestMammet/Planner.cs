using System;
using System.Collections.Generic;
using System.Linq;

namespace QuestMammet;

/// <summary>What doing one available quest opens up.</summary>
public sealed record Frontier(Verdict Verdict, int OpensNow, int LeadsTo, int Zones, IReadOnlyList<uint> OpensNowIds);

/// <summary>A cluster of available quests whose givers stand close together on one map.</summary>
public sealed record Stop(float MapX, float MapY, IReadOnlyList<Verdict> Quests);

public sealed record ZoneSummary(Zone Zone, int Done, int Available, int Locked, int InProgress, int Repeatable, int Unavailable, int NoIcon)
{
    /// <summary>Quests that stand between this map and clear.</summary>
    public int Remaining => Available + Locked + InProgress;
    public int Total => Done + Remaining;
    public float Clear => Total == 0 ? 1f : (float)Done / Total;
}

/// <summary>Views over one evaluation: per-zone counts, the next-best list and route stops.</summary>
public sealed class Planner
{
    /// <summary>Quest givers within this many map units share a stop.</summary>
    public const float StopRadius = 2.5f;

    public IReadOnlyDictionary<uint, Verdict> Verdicts { get; }
    public IReadOnlyList<ZoneSummary> Zones { get; }
    public IReadOnlyDictionary<uint, ZoneSummary> ZoneById { get; }
    private readonly QuestData data;
    private readonly Dictionary<uint, Frontier> frontier = new();
    private readonly Dictionary<uint, List<Verdict>> byMap;
    private readonly ILookup<Bucket, Verdict> byBucket;
    private List<Frontier>? nextBest;

    public Planner(QuestData data, IReadOnlyDictionary<uint, Verdict> verdicts)
    {
        this.data = data;
        Verdicts = verdicts;
        byMap = verdicts.Values.Where(v => v.Quest.Zone != null).GroupBy(v => v.Quest.Zone!.MapId).ToDictionary(g => g.Key, g => g.ToList());
        byBucket = verdicts.Values.ToLookup(v => v.Bucket);
        Zones = verdicts.Values.Where(v => v.Quest.Zone != null).GroupBy(v => v.Quest.Zone!)
            .Select(g => new ZoneSummary(g.Key,
                g.Count(v => v.Bucket == Bucket.Done), g.Count(v => v.Bucket == Bucket.Available), g.Count(v => v.Bucket == Bucket.Locked),
                g.Count(v => v.Bucket == Bucket.InProgress), g.Count(v => v.Bucket == Bucket.Repeatable),
                g.Count(v => v.Bucket == Bucket.Unavailable), g.Count(v => v.Bucket == Bucket.NoIcon)))
            .OrderBy(z => z.Zone.ExpansionId).ThenBy(z => z.Zone.Region).ThenBy(z => z.Zone.Name).ToList();
        ZoneById = Zones.ToDictionary(z => z.Zone.MapId);
    }

    public IReadOnlyList<Verdict> InZone(uint mapId) => byMap.TryGetValue(mapId, out var vs) ? vs : [];

    public IEnumerable<Verdict> In(Bucket bucket) => byBucket[bucket];

    /// <summary>
    /// OpensNow: locked quests whose only remaining blocker is this quest. LeadsTo: every locked quest reachable
    /// through previous-quest links from it (whatever else they need). Zones: maps those quests are on.
    /// </summary>
    public Frontier FrontierOf(Verdict v)
    {
        if (frontier.TryGetValue(v.Quest.RowId, out var f)) return f;
        var opens = new List<uint>();
        var seen = new HashSet<uint>();
        var queue = new Queue<uint>();
        queue.Enqueue(v.Quest.RowId);
        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            if (!data.Dependents.TryGetValue(id, out var deps)) continue;
            foreach (var d in deps)
            {
                if (!Verdicts.TryGetValue(d, out var dv) || dv.Bucket != Bucket.Locked || !seen.Add(d)) continue;
                queue.Enqueue(d);
                if (id == v.Quest.RowId && dv.Blockers.Count == 1 && dv.Blockers[0] is { Kind: BlockerKind.Quest } b
                    && (b.AnyOf ? b.Quests.Contains(id) : b.Quests.Length == 1 && b.Quests[0] == id))
                    opens.Add(d);
            }
        }
        var zones = seen.Select(id => Verdicts[id].Quest.Zone?.MapId ?? 0).Where(m => m != 0).Distinct().Count();
        return frontier[v.Quest.RowId] = new Frontier(v, opens.Count, seen.Count, zones, opens);
    }

    /// <summary>Available quests, the ones that open the most first.</summary>
    public IReadOnlyList<Frontier> NextBest() => nextBest ??= In(Bucket.Available)
        .Select(FrontierOf).OrderByDescending(f => f.OpensNow).ThenByDescending(f => f.LeadsTo).ThenBy(f => f.Verdict.Quest.Level).ToList();

    /// <summary>Greedy clusters of available quests on one map, biggest first.</summary>
    public static List<Stop> Stops(IEnumerable<Verdict> available)
    {
        var stops = new List<(float x, float y, List<Verdict> qs)>();
        foreach (var v in available.OrderBy(v => v.Quest.MapX).ThenBy(v => v.Quest.MapY))
        {
            var s = stops.FindIndex(s => MathF.Abs(s.x - v.Quest.MapX) <= StopRadius && MathF.Abs(s.y - v.Quest.MapY) <= StopRadius);
            if (s < 0) stops.Add((v.Quest.MapX, v.Quest.MapY, [v]));
            else stops[s].qs.Add(v);
        }
        return stops.Select(s => new Stop(s.qs.Average(v => v.Quest.MapX), s.qs.Average(v => v.Quest.MapY), s.qs.OrderBy(v => v.Quest.Level).ToList()))
            .OrderByDescending(s => s.Quests.Count).ToList();
    }
}
