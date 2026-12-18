using System;
using System.Collections.Generic;
using System.Linq;

namespace QuestMammet;

/// <summary>Exactly one per quest. Only Available, Locked and InProgress stand between a map and clear.</summary>
public enum Bucket
{
    /// <summary>Completed.</summary>
    Done,
    /// <summary>Accepted, not finished: the map shows its objective, not an offer.</summary>
    InProgress,
    /// <summary>Every gate the engine knows is met: an offer icon should be on the map now.</summary>
    Available,
    /// <summary>Will be offered once its blockers are met.</summary>
    Locked,
    /// <summary>Repeatable: comes back after you do it, so it never clears.</summary>
    Repeatable,
    /// <summary>Can never be done on this character (seasonal, other Grand Company, other starting class, locked out).</summary>
    Unavailable,
    /// <summary>Offered without a map icon (no issuer location, or an icon type with no map icon).</summary>
    NoIcon,
}

public enum BlockerKind { Quest, Level, GrandCompany, GrandCompanyRank, ClassJob, Instance, BeastRank, Mount, Hidden }

/// <summary>One unmet gate. Quest blockers list the quests that would meet it (any one of them when AnyOf).</summary>
public sealed record Blocker(BlockerKind Kind, string Text, uint[] Quests, bool AnyOf = false);

public sealed record Verdict(QuestInfo Quest, Bucket Bucket, string Rule, string Reason, IReadOnlyList<Blocker> Blockers)
{
    public bool Counts => Bucket is Bucket.Available or Bucket.Locked or Bucket.InProgress or Bucket.Done;
}

/// <summary>The character facts the engine needs. GameFacts reads them in game; the harness fakes them.</summary>
public interface IPlayerFacts
{
    bool IsComplete(uint questRow);
    bool IsAccepted(uint questRow);
    /// <summary>Level of a class/job, 0 when not unlocked.</summary>
    int Level(uint classJob);
    /// <summary>The class/job itself is unlocked (a job shares its class's level, so a level alone doesn't show it).</summary>
    bool JobUnlocked(uint classJob);
    uint GrandCompany { get; }
    int GrandCompanyRank(uint gc);
    /// <summary>The class the character was created as (ClassJob row).</summary>
    uint FirstClass { get; }
    bool InstanceDone(uint instanceContent);
    bool MountUnlocked(uint mount);
    /// <summary>BeastReputationRank row reached with a tribe, 0 when none.</summary>
    int BeastRank(uint tribe);
    /// <summary>The game drew an offer icon for this quest during this session (live marker check).</summary>
    bool SeenOffered(uint questRow);
}

/// <summary>
/// Puts every quest in one bucket and names the rule that put it there. Rule ids appear in the UI, in snapshots
/// and in rules.json evidence, so keep them stable.
/// </summary>
public sealed class Eligibility
{
    private readonly QuestData data;
    private readonly Rules rules;
    private readonly Dictionary<uint, uint[]> sameNameVariants;
    private readonly HashSet<uint> startTownQuests;

    public Eligibility(QuestData data, Rules rules)
    {
        this.data = data;
        this.rules = rules;
        // Same name in the same journal genre: alternative versions of one quest (Close to Home per starting class,
        // Way of the Archer for starting and non-starting archers). Doing one closes the others.
        sameNameVariants = data.Quests.Where(q => !q.Repeatable && q.Festival == 0)
            .GroupBy(q => (q.Name, q.JournalGenre)).Where(g => g.Count() > 1)
            .SelectMany(g => g.Select(q => (q.RowId, others: g.Where(o => o.RowId != q.RowId).Select(o => o.RowId).ToArray())))
            .ToDictionary(t => t.RowId, t => t.others);
        startTownQuests = rules.ExclusiveGroups.Where(g => g.Id == "start-town").SelectMany(g => g.Quests).ToHashSet();
    }

    public IReadOnlyDictionary<uint, uint[]> SameNameVariants => sameNameVariants;

    /// <summary>
    /// A quest that only the character's starting class gets: it unlocks a class (ClassJobUnlock) and needs nothing
    /// but the starting-city arrival quest. E.g. ClsArc000 "Way of the Archer" (cju 5), ManFst003 "Close to Home" (cju 5).
    /// </summary>
    /// Guild pick-up quests ("So You Want to Be a Gladiator": cju 1, no previous, open to All Classes) are not this.
    public bool IsStartingClassQuest(QuestInfo q) => q.ClassJobUnlock != 0 && q.Previous.All(startTownQuests.Contains)
        && (q.Previous.Length > 0 || q.Levels.Any(l => l.ClassJobs.Length == 1 && l.ClassJobs[0] == q.ClassJobUnlock));

    /// <summary>A guild pick-up quest that unlocks a class from scratch ("So You Want to Be a Gladiator").</summary>
    public bool IsClassPickupQuest(QuestInfo q) => q.ClassJobUnlock != 0 && q.Previous.Length == 0 && !IsStartingClassQuest(q);

    public Dictionary<uint, Verdict> Evaluate(IPlayerFacts f)
    {
        var result = new Dictionary<uint, Verdict>(data.Quests.Count);
        foreach (var q in data.Quests)
            result[q.RowId] = First(q, f);

        // A locked quest that needs a quest you can never do can never be done either. Follow each dead quest to what it opens.
        var queue = new Queue<uint>(result.Values.Where(v => v.Bucket == Bucket.Unavailable).Select(v => v.Quest.RowId));
        while (queue.Count > 0)
        {
            if (!data.Dependents.TryGetValue(queue.Dequeue(), out var dependents)) continue;
            foreach (var dependent in dependents)
            {
                var v = result[dependent];
                if (v.Bucket != Bucket.Locked) continue;
                foreach (var b in v.Blockers.Where(b => b.Kind == BlockerKind.Quest))
                {
                    var dead = b.Quests.Where(id => result.TryGetValue(id, out var p) && p.Bucket == Bucket.Unavailable).ToArray();
                    if (dead.Length == 0 || (b.AnyOf && dead.Length < b.Quests.Length)) continue;
                    var p0 = result[dead[0]];
                    result[v.Quest.RowId] = v with
                    {
                        Bucket = Bucket.Unavailable,
                        Rule = "needs-unavailable",
                        Reason = $"Needs {p0.Quest.Name}, which this character can't do ({p0.Reason})",
                    };
                    queue.Enqueue(dependent);
                    break;
                }
            }
        }
        return result;
    }

    private Verdict First(QuestInfo q, IPlayerFacts f)
    {
        Verdict V(Bucket b, string rule, string reason, IReadOnlyList<Blocker>? blockers = null) => new(q, b, rule, reason, blockers ?? []);

        if (f.IsComplete(q.RowId)) return V(Bucket.Done, "complete", "Completed");
        if (f.IsAccepted(q.RowId)) return V(Bucket.InProgress, "accepted", "Accepted, not finished");
        if (q.Repeatable) return V(Bucket.Repeatable, "repeatable", "Repeatable quest (comes back, never clears)");
        if (!q.OnNpcList && q.IssuerNpc != 0)
            return V(Bucket.Unavailable, "not-offered", "No NPC offers this quest any more (retired, e.g. removed in a patch)");
        if (q.Festival != 0)
            return f.SeenOffered(q.RowId)
                ? V(Bucket.Available, "seasonal-on", "Seasonal event quest, offered right now")
                : V(Bucket.Unavailable, "seasonal", "Seasonal event quest (only during its event)");

        var lockedBy = q.Locks.FirstOrDefault(f.IsComplete);
        if (lockedBy != 0) return V(Bucket.Unavailable, "quest-lock", $"Closed by {data.QuestName(lockedBy)}, which you completed");

        if (rules.GroupOf.TryGetValue(q.RowId, out var group))
        {
            var done = group.Quests.FirstOrDefault(o => o != q.RowId && f.IsComplete(o));
            if (done != 0) return V(Bucket.Unavailable, $"group:{group.Id}", $"{group.Reason} (you did {data.QuestName(done)})");
        }
        if (sameNameVariants.TryGetValue(q.RowId, out var variants))
        {
            var done = variants.FirstOrDefault(f.IsComplete);
            if (done != 0) return V(Bucket.Unavailable, "variant-done", $"Another version of this quest is done ({done})");
        }
        if (IsStartingClassQuest(q) && f.FirstClass != 0 && q.ClassJobUnlock != f.FirstClass)
            return V(Bucket.Unavailable, "starting-class",
                $"Only for characters who started as {data.ClassJobAbbr.GetValueOrDefault(q.ClassJobUnlock, "?")}");
        if (IsClassPickupQuest(q) && f.FirstClass != 0 && q.ClassJobUnlock == f.FirstClass)
            return V(Bucket.Unavailable, "starting-class-pickup",
                $"Unlocks {data.ClassJobAbbr.GetValueOrDefault(q.ClassJobUnlock, "?")}, your starting class (you got the starting version instead)");

        if (q.Zone == null || q.NoIssuerFlag || !q.IconKindHasMapIcon)
            return V(Bucket.NoIcon, "no-map-icon",
                q.Zone == null ? "No issuer location on a map" : q.NoIssuerFlag ? "Starts without an issuer icon" : "This quest type has no map icon");

        if (rules.GateOf.TryGetValue(q.RowId, out var gate))
        {
            var reason = $"{gate.Gate.Reason} (rules.json: {gate.Gate.Id})";
            return V(gate.Bucket, $"gate:{gate.Gate.Id}", reason,
                gate.Bucket == Bucket.Locked ? [new Blocker(BlockerKind.Hidden, gate.Gate.Reason, [])] : null);
        }

        var blockers = new List<Blocker>();
        var prevOpen = q.Previous.Where(p => !f.IsComplete(p)).ToArray();
        if (q.PreviousAll)
        {
            if (prevOpen.Length > 0)
                blockers.Add(new Blocker(BlockerKind.Quest, "Needs " + string.Join(" and ", prevOpen.Select(data.QuestName)), prevOpen));
        }
        else if (q.Previous.Length > 0 && prevOpen.Length == q.Previous.Length)
            blockers.Add(new Blocker(BlockerKind.Quest, "Needs one of " + string.Join(", ", prevOpen.Select(data.QuestName)), prevOpen, AnyOf: true));

        foreach (var lv in q.Levels)
        {
            var have = lv.ClassJobs.Length == 0 ? 0 : lv.ClassJobs.Max(f.Level);
            if (have < lv.Level)
                blockers.Add(new Blocker(BlockerKind.Level, $"Level {lv.Level} {lv.CategoryName} (you have {have})", []));
        }
        if (q.ClassJobRequired != 0 && !f.JobUnlocked(q.ClassJobRequired))
            blockers.Add(new Blocker(BlockerKind.ClassJob, $"Needs {data.ClassJobAbbr.GetValueOrDefault(q.ClassJobRequired, "?")} unlocked", []));
        if (q.GrandCompany != 0 && f.GrandCompany != q.GrandCompany)
            blockers.Add(new Blocker(BlockerKind.GrandCompany, $"Be in the {data.GrandCompanies.GetValueOrDefault(q.GrandCompany, "?")}", []));
        if (q.GrandCompanyRank != 0 && q.GrandCompany != 0 && f.GrandCompanyRank(q.GrandCompany) < q.GrandCompanyRank)
            blockers.Add(new Blocker(BlockerKind.GrandCompanyRank, $"Grand Company {data.GcRanks.GetValueOrDefault(q.GrandCompanyRank, "rank ?")}", []));
        else if (q.GrandCompanyRank != 0 && q.GrandCompany == 0 && (f.GrandCompany == 0 || f.GrandCompanyRank(f.GrandCompany) < q.GrandCompanyRank))
            blockers.Add(new Blocker(BlockerKind.GrandCompanyRank, $"Grand Company {data.GcRanks.GetValueOrDefault(q.GrandCompanyRank, "rank ?")}", []));
        if (q.Instances.Length > 0)
        {
            var open = q.Instances.Where(i => !f.InstanceDone(i)).ToArray();
            if (q.InstancesAll ? open.Length > 0 : open.Length == q.Instances.Length)
                blockers.Add(new Blocker(BlockerKind.Instance, (q.InstancesAll ? "Clear " : "Clear one of ") + string.Join(", ", open.Select(i => data.InstanceNames.GetValueOrDefault(i, $"duty {i}"))), []));
        }
        if (q.BeastTribe != 0 && q.BeastRank != 0 && f.BeastRank(q.BeastTribe) < q.BeastRank)
            blockers.Add(new Blocker(BlockerKind.BeastRank, $"{data.BeastRanks.GetValueOrDefault(q.BeastRank, "?")} with the {data.BeastTribes.GetValueOrDefault(q.BeastTribe, "?")}", []));
        if (q.Mount != 0 && !f.MountUnlocked(q.Mount))
            blockers.Add(new Blocker(BlockerKind.Mount, $"Needs the {data.Mounts.GetValueOrDefault(q.Mount, "?")} mount", []));

        if (blockers.Count > 0) return V(Bucket.Locked, "blocked", string.Join("; ", blockers.Select(b => b.Text)), blockers);
        return V(Bucket.Available, "available", q.HouseRequired ? "Offered (also needs a house, which isn't checked)" : "Offered");
    }
}
