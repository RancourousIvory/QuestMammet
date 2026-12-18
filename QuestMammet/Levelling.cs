using System;
using System.Collections.Generic;
using System.Linq;

namespace QuestMammet;

/// <summary>One quest in the levelling route, with where it leaves you.</summary>
public sealed record RouteStop(Verdict Verdict, int Round, int LevelAfter, long ExpAfter);

public sealed record RouteRound(int Number, int LevelFrom, int LevelTo, IReadOnlyList<RouteStop> Stops);

/// <summary>
/// The route for one EXP bar: every quest that bar can take, in rounds. Round 1 is what you can do right now;
/// each later round is what the earlier rounds opened (by level or by quest chain).
/// </summary>
public sealed record LevelPlan(
    uint Job, int StartLevel, long StartExp, int EndLevel, long EndExp, IReadOnlyList<RouteStop> Route,
    long TotalExp, int OtherJobOnly, int BlockedOtherwise, int MaxLevel)
{
    public IEnumerable<IGrouping<int, RouteStop>> Rounds => Route.GroupBy(r => r.Round);

    /// <summary>The rounds with the level each one starts at, grouped once for drawing.</summary>
    public IReadOnlyList<RouteRound> RoundList { get; } = BuildRounds(Route, StartLevel);

    private static List<RouteRound> BuildRounds(IReadOnlyList<RouteStop> route, int startLevel)
    {
        var rounds = new List<RouteRound>();
        foreach (var g in route.GroupBy(r => r.Round))
        {
            var stops = g.ToList();
            rounds.Add(new RouteRound(g.Key, rounds.Count == 0 ? startLevel : rounds[^1].LevelTo, stops[^1].LevelAfter, stops));
        }
        return rounds;
    }
}

public static class Levelling
{
    public const int MaxLevel = 100;

    /// <summary>Same EXP bar (a class and its job).</summary>
    public static bool SameBar(QuestData d, uint a, uint b) =>
        a == b || (d.ExpGroup.TryGetValue(a, out var x) && d.ExpGroup.TryGetValue(b, out var y) && x == y);

    /// <summary>The quest's class/job categories all allow this bar (level aside).</summary>
    public static bool JobCanTake(QuestData d, QuestInfo q, uint job) =>
        q.Levels.All(l => l.ClassJobs.Any(cj => SameBar(d, cj, job)));

    public static bool LevelOk(QuestInfo q, int level) => q.Levels.All(l => level >= l.Level);

    public static LevelPlan Plan(QuestData d, IReadOnlyDictionary<uint, Verdict> verdicts, uint job, int level, long exp)
    {
        var candidates = new List<Verdict>();
        int otherJob = 0, blocked = 0;
        foreach (var v in verdicts.Values.Where(v => v.Bucket is Bucket.Available or Bucket.Locked or Bucket.InProgress))
        {
            if (!JobCanTake(d, v.Quest, job)) { otherJob++; continue; }
            // Only level and previous-quest blockers can clear by doing quests on this bar.
            if (v.Blockers.Any(b => b.Kind is not (BlockerKind.Quest or BlockerKind.Level))) { blocked++; continue; }
            candidates.Add(v);
        }

        // Candidates whose quest prerequisites are met wait in "ready" for the level; the rest are looked at again only
        // when a quest they need gets done.
        var order = candidates.Select((v, i) => (v, i)).ToDictionary(t => t.v.Quest.RowId, t => t.i);
        var waiting = new Dictionary<uint, List<Verdict>>();
        var ready = new List<Verdict>();
        foreach (var v in candidates)
        {
            var needs = v.Blockers.Where(b => b.Kind == BlockerKind.Quest).SelectMany(b => b.Quests).Distinct().ToList();
            if (needs.Count == 0) ready.Add(v);
            foreach (var n in needs)
            {
                if (!waiting.TryGetValue(n, out var list)) waiting[n] = list = [];
                list.Add(v);
            }
        }

        var done = new HashSet<uint>();
        var readied = new HashSet<uint>();
        var route = new List<RouteStop>();
        int lv = Math.Max(1, level), round = 0;
        long xp = exp, total = 0;
        while (true)
        {
            var roundLevel = lv;
            var doable = ready.Where(v => LevelOk(v.Quest, roundLevel))
                .OrderBy(v => v.Quest.Zone?.ExpansionId ?? 99).ThenBy(v => v.Quest.Zone?.Name).ThenBy(v => v.Quest.Level)
                .ThenBy(v => order[v.Quest.RowId]).ToList();
            if (doable.Count == 0) break;
            ready.RemoveAll(v => LevelOk(v.Quest, roundLevel));
            round++;
            foreach (var v in doable)
            {
                done.Add(v.Quest.RowId);
                if (lv < MaxLevel)
                {
                    xp += v.Quest.Exp;
                    total += v.Quest.Exp;
                    while (lv < MaxLevel && d.ExpToNext.TryGetValue(lv, out var need) && need > 0 && xp >= need)
                    {
                        xp -= need;
                        lv++;
                    }
                    if (lv >= MaxLevel) xp = 0;
                }
                route.Add(new RouteStop(v, round, lv, xp));
            }
            foreach (var v in doable)
            {
                if (!waiting.TryGetValue(v.Quest.RowId, out var next)) continue;
                foreach (var n in next)
                    if (!readied.Contains(n.Quest.RowId) && n.Blockers.Where(b => b.Kind == BlockerKind.Quest)
                            .All(b => b.AnyOf ? b.Quests.Any(done.Contains) : b.Quests.All(done.Contains)))
                    {
                        readied.Add(n.Quest.RowId);
                        ready.Add(n);
                    }
            }
        }
        return new LevelPlan(job, level, exp, lv, xp, route, total, otherJob, blocked, MaxLevel);
    }
}
