using System;
using System.Collections.Generic;
using System.Linq;

namespace QuestMammet;

/// <summary>One quest in the levelling route, with where it leaves you.</summary>
public sealed record RouteStop(Verdict Verdict, int Round, int LevelAfter, long ExpAfter);

/// <summary>
/// The route for one EXP bar: every quest that bar can take, in rounds. Round 1 is what you can do right now;
/// each later round is what the earlier rounds opened (by level or by quest chain).
/// </summary>
public sealed record LevelPlan(
    uint Job, int StartLevel, long StartExp, int EndLevel, long EndExp, IReadOnlyList<RouteStop> Route,
    long TotalExp, int OtherJobOnly, int BlockedOtherwise, int MaxLevel)
{
    public IEnumerable<IGrouping<int, RouteStop>> Rounds => Route.GroupBy(r => r.Round);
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

        var done = new HashSet<uint>();
        var route = new List<RouteStop>();
        int lv = Math.Max(1, level), round = 0;
        long xp = exp, total = 0;
        while (true)
        {
            var doable = candidates.Where(v => !done.Contains(v.Quest.RowId) && LevelOk(v.Quest, lv)
                    && v.Blockers.Where(b => b.Kind == BlockerKind.Quest).All(b => b.AnyOf ? b.Quests.Any(done.Contains) : b.Quests.All(done.Contains)))
                .OrderBy(v => v.Quest.Zone?.ExpansionId ?? 99).ThenBy(v => v.Quest.Zone?.Name).ThenBy(v => v.Quest.Level).ToList();
            if (doable.Count == 0) break;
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
        }
        return new LevelPlan(job, level, exp, lv, xp, route, total, otherJob, blocked, MaxLevel);
    }
}
