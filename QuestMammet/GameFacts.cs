using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using ClassJob = Lumina.Excel.Sheets.ClassJob;
using GamePlayerState = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState;

namespace QuestMammet;

/// <summary>One read of the character's quest state from client memory. Read on the framework thread.</summary>
public sealed unsafe class GameFacts : IPlayerFacts
{
    private readonly HashSet<uint> complete = new();
    private readonly HashSet<uint> accepted = new();
    private readonly Dictionary<uint, int> levels = new();
    private readonly Dictionary<uint, long> exps = new();
    private readonly Dictionary<uint, bool> instances = new();
    private readonly Dictionary<uint, bool> mounts = new();
    private readonly Dictionary<uint, int> beastRanks = new();
    private readonly HashSet<uint> jobs = new();
    private readonly IReadOnlySet<uint> seenOffered;
    private readonly int seenCount;
    private readonly int gcRank;

    public uint GrandCompany { get; }
    public uint FirstClass { get; }
    /// <summary>The class/job you're on now.</summary>
    public uint CurrentJob { get; }
    public int CompleteCount => complete.Count;

    private GameFacts(QuestData data, IReadOnlySet<uint> seenOffered)
    {
        this.seenOffered = seenOffered;
        seenCount = seenOffered.Count;
        var jobSheet = Plugin.DataManager.GetExcelSheet<ClassJob>();
        var qm = QuestManager.Instance();
        var ps = GamePlayerState.Instance();
        if (qm == null || ps == null || !ps->IsLoaded) throw new InvalidOperationException("Quest state is not loaded yet");
        foreach (var q in data.Quests)
        {
            if (QuestManager.IsQuestComplete(q.Id)) complete.Add(q.RowId);
            else if (qm->IsQuestAccepted(q.Id)) accepted.Add(q.RowId);
        }
        foreach (var cj in data.ClassJobAbbr.Keys)
        {
            levels[cj] = Math.Max(0, (int)ps->GetClassJobLevel((int)cj, false));
            exps[cj] = ps->GetClassJobExp(cj);
            if (jobSheet.TryGetRow(cj, out var row) && Plugin.UnlockState.IsClassJobUnlocked(row)) jobs.Add(cj);
        }
        CurrentJob = ps->CurrentClassJobId;
        GrandCompany = ps->GrandCompany;
        gcRank = ps->GetGrandCompanyRank();
        FirstClass = ps->FirstClass;
    }

    public static GameFacts Read(QuestData data, IReadOnlySet<uint> seenOffered) => new(data, seenOffered);

    /// <summary>
    /// Nothing the engine asks about differs from an earlier read of the same character, so its verdicts still stand.
    /// EXP and the current job aren't compared: the engine doesn't use them.
    /// </summary>
    public bool SameVerdicts(GameFacts old) =>
        GrandCompany == old.GrandCompany && gcRank == old.gcRank && FirstClass == old.FirstClass && seenCount == old.seenCount
        && complete.SetEquals(old.complete) && accepted.SetEquals(old.accepted) && jobs.SetEquals(old.jobs)
        && levels.All(kv => old.Level(kv.Key) == kv.Value)
        && old.instances.All(kv => InstanceDone(kv.Key) == kv.Value) && old.mounts.All(kv => MountUnlocked(kv.Key) == kv.Value)
        && old.beastRanks.All(kv => BeastRank(kv.Key) == kv.Value);

    public bool JobUnlocked(uint classJob) => jobs.Contains(classJob);
    public bool IsComplete(uint questRow) => complete.Contains(questRow);
    public bool IsAccepted(uint questRow) => accepted.Contains(questRow);
    public int Level(uint classJob) => levels.TryGetValue(classJob, out var l) ? l : 0;
    public int GrandCompanyRank(uint gc) => gc == GrandCompany ? gcRank : 0;
    /// <summary>EXP into the current level on this class/job's bar.</summary>
    public long Exp(uint classJob) => exps.TryGetValue(classJob, out var e) ? e : 0;
    public bool SeenOffered(uint questRow) => seenOffered.Contains(questRow);

    // These are asked for only by quests that reach them, so read lazily (still on the framework thread: Evaluate runs there).
    public bool InstanceDone(uint id)
    {
        if (!instances.TryGetValue(id, out var v)) instances[id] = v = UIState.IsInstanceContentCompleted(id);
        return v;
    }

    public bool MountUnlocked(uint id)
    {
        if (!mounts.TryGetValue(id, out var v)) mounts[id] = v = GamePlayerState.Instance()->IsMountUnlocked(id);
        return v;
    }

    /// <summary>BeastReputationWork.Rank; the top bit is masked off (assumed to be a flag).</summary>
    public int BeastRank(uint tribe)
    {
        if (!beastRanks.TryGetValue(tribe, out var v))
        {
            var w = QuestManager.Instance()->GetBeastReputationById(tribe);
            beastRanks[tribe] = v = w == null ? 0 : w->Rank & 0x7F;
        }
        return v;
    }
}

public static unsafe class GameMarkers
{
    /// <summary>The game's own list of unaccepted quest offers it draws on the map.</summary>
    public static List<DrawnOffer> ReadOffers()
    {
        var result = new List<DrawnOffer>();
        var map = Map.Instance();
        if (map == null) return result;
        foreach (var m in map->UnacceptedQuestMarkers)
        {
            var row = m.ObjectiveId < 0x10000 ? m.ObjectiveId + 0x10000 : m.ObjectiveId;
            var data = m.MarkerData.Count > 0 ? m.MarkerData[0] : default;
            result.Add(new DrawnOffer(row, data.TerritoryTypeId, data.MapId, data.LevelId, data.IconId, m.Label.ToString()));
        }
        return result;
    }
}
