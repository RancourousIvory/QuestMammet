using System;
using System.Collections.Generic;
using System.Linq;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace QuestMammet;

/// <summary>Where the game data comes from: Dalamud in game, Lumina in the test harness.</summary>
public interface ISheets
{
    ExcelSheet<T> Sheet<T>() where T : struct, IExcelRow<T>;

    /// <summary>A sheet by name, untyped: for columns Lumina's generated structs don't have yet (a new job).</summary>
    ExcelSheet<RawRow> Raw(string name);
}

#if !QUESTMAMMET_HARNESS
public sealed class DalamudSheets(Dalamud.Plugin.Services.IDataManager data) : ISheets
{
    public ExcelSheet<T> Sheet<T>() where T : struct, IExcelRow<T> => data.GetExcelSheet<T>();
    public ExcelSheet<RawRow> Raw(string name) => data.Excel.GetSheet<RawRow>(name: name);
}
#endif

/// <summary>One map (Map sheet row): the unit you clear. Expansion comes from the map's territory.</summary>
public sealed record Zone(
    uint MapId, uint TerritoryId, string Name, string Region, uint ExpansionId, string Expansion,
    ushort SizeFactor, short OffsetX, short OffsetY)
{
    /// <summary>
    /// Every territory this map's quest givers stand in. Usually just TerritoryId, but some maps are shared with an
    /// instanced copy (Limsa Lominsa Upper Decks: 128, and 181 for the opening).
    /// </summary>
    public HashSet<uint> Territories { get; } = [TerritoryId];

    /// <summary>World X/Z to the map coordinates the game shows (same maths as Dalamud's MapUtil).</summary>
    public float ToMap(float world, short offset) => 0.02f * offset + 2048f / SizeFactor + 0.02f * world + 1f;
}

/// <summary>A level requirement: ClassJobLevel[i] on any class/job in ClassJobCategory[i].</summary>
public sealed record LevelReq(int Level, uint Category, string CategoryName, uint[] ClassJobs);

/// <summary>Everything Quest Mammet uses from one Quest sheet row.</summary>
public sealed class QuestInfo
{
    public uint RowId { get; init; }
    /// <summary>The 16-bit id the client's QuestManager uses (RowId - 0x10000).</summary>
    public ushort Id => (ushort)(RowId & 0xFFFF);
    public string Name { get; init; } = "";
    public string ScriptId { get; init; } = "";
    public uint ExpansionId { get; init; }
    public string Expansion { get; init; } = "";
    public string Section { get; init; } = "";
    public string Category { get; init; } = "";
    public string Genre { get; init; } = "";
    public uint JournalGenre { get; init; }
    public int Level => Levels.Count > 0 ? Levels[0].Level : 0;
    public IReadOnlyList<LevelReq> Levels { get; init; } = [];
    public uint[] Previous { get; init; } = [];
    /// <summary>PreviousQuestJoin: 1 = all of them, 2 = any one of them.</summary>
    public bool PreviousAll { get; init; } = true;
    public uint[] Locks { get; init; } = [];
    public uint[] Instances { get; init; } = [];
    public bool InstancesAll { get; init; } = true;
    public uint IssuerLevel { get; init; }
    public uint IssuerNpc { get; init; }
    public Zone? Zone { get; init; }
    /// <summary>The territory the quest giver stands in; can differ from Zone.TerritoryId (see Zone.Territories).</summary>
    public uint IssuerTerritory { get; init; }
    public float X { get; init; }
    public float Z { get; init; }
    public uint EventIcon { get; init; }
    /// <summary>EventIconType.MapIconAvailable is non-zero: this kind of quest draws an offer icon on the map.</summary>
    public bool IconKindHasMapIcon { get; init; }
    public bool Repeatable { get; init; }
    public uint Festival { get; init; }
    /// <summary>Only offered for part of the Eorzean day (Quest.BellStart/BellEnd).</summary>
    public bool TimeLimited { get; init; }
    public uint GrandCompany { get; init; }
    public uint GrandCompanyRank { get; init; }
    public uint BeastTribe { get; init; }
    public uint BeastRank { get; init; }
    public uint Mount { get; init; }
    public bool HouseRequired { get; init; }
    public uint ClassJobRequired { get; init; }
    public uint ClassJobUnlock { get; init; }
    /// <summary>Quest.Unknown12: set on the 100 or so quests that have no issuer location (they start from a duty, an item or another quest).</summary>
    public bool NoIssuerFlag { get; init; }
    public ushort ExpFactor { get; init; }
    /// <summary>
    /// EXP reward: ExpFactor x ParamGrow.QuestExpModifier x ParamGrow.ScaledQuestXP / 100 at the quest's level.
    /// Matches the published reward of 21 quests from level 1 to 100 (tests/QuestHarness).
    /// </summary>
    public long Exp { get; init; }
    /// <summary>Allied society quest (BeastTribe set, or filed under an "Allied Society Quests" journal section).</summary>
    public bool AlliedSociety { get; init; }
    /// <summary>
    /// Some NPC lists this quest among the events it offers (ENpcBase.ENpcData). Retired quests keep their Quest row but
    /// drop off every list, e.g. He's Got a Ticket to Ride (removed in 3.05).
    /// </summary>
    public bool OnNpcList { get; init; } = true;

    public float MapX => Zone == null ? 0 : Zone.ToMap(X, Zone.OffsetX);
    public float MapY => Zone == null ? 0 : Zone.ToMap(Z, Zone.OffsetY);
    public override string ToString() => $"{Name} ({RowId})";
}

/// <summary>The Quest sheet and the sheets it points at, flattened once at load.</summary>
public sealed class QuestData
{
    /// <summary>Quests the tracker covers: every named quest except allied society quests.</summary>
    public IReadOnlyList<QuestInfo> Quests { get; }
    /// <summary>Every named quest, allied society ones included (for names and for previous-quest links).</summary>
    public IReadOnlyDictionary<uint, QuestInfo> ById { get; }
    public int AlliedSocietyCount { get; }

    /// <summary>
    /// Whether the engine has a verdict to compare with an offer icon for this quest: not for allied society quests
    /// (not tracked) or repeatable ones (never counted). Their icons are on the map but aren't disagreements.
    /// </summary>
    public bool JudgedByEngine(uint questRow) =>
        !ById.TryGetValue(questRow, out var q) || (!q.AlliedSociety && !q.Repeatable);
    /// <summary>ParamGrow.ExpToNext by level.</summary>
    public IReadOnlyDictionary<int, long> ExpToNext { get; }
    /// <summary>ClassJob → ExpArrayIndex: a class and its job (ARC and BRD) share one level and one EXP bar.</summary>
    public IReadOnlyDictionary<uint, int> ExpGroup { get; }
    /// <summary>Classes and jobs with a level, for the levelling planner's picker (ClassJob row, name).</summary>
    public IReadOnlyList<(uint Id, string Name)> LevelledJobs { get; }
    public IReadOnlyDictionary<uint, Zone> Zones { get; }
    /// <summary>For each quest, the quests that list it as a previous quest.</summary>
    public IReadOnlyDictionary<uint, uint[]> Dependents { get; }
    public IReadOnlyDictionary<uint, string> ClassJobAbbr { get; }
    public IReadOnlyDictionary<uint, string> GrandCompanies { get; }
    public IReadOnlyDictionary<uint, string> BeastTribes { get; }
    public IReadOnlyDictionary<uint, string> BeastRanks { get; }
    public IReadOnlyDictionary<uint, string> GcRanks { get; }
    public IReadOnlyDictionary<uint, string> InstanceNames { get; }
    public IReadOnlyDictionary<uint, string> Mounts { get; }
    public IReadOnlyList<string> Problems { get; }

    public QuestData(ISheets sheets)
    {
        var problems = new List<string>();

        // ClassJobCategory rows are a bool column per class/job abbreviation.
        var classJobs = sheets.Sheet<ClassJob>().Where(c => c.Abbreviation.ExtractText() != "").ToList();
        ClassJobAbbr = classJobs.ToDictionary(c => c.RowId, c => c.Abbreviation.ExtractText());
        ExpGroup = classJobs.Where(c => c.ExpArrayIndex >= 0).ToDictionary(c => c.RowId, c => (int)c.ExpArrayIndex);
        // One entry per EXP bar, the job name when there is one (BRD over ARC).
        LevelledJobs = classJobs.Where(c => c.ExpArrayIndex >= 0).GroupBy(c => c.ExpArrayIndex)
            .Select(g => g.OrderByDescending(c => c.JobIndex > 0).ThenByDescending(c => c.RowId).First())
            .OrderBy(c => c.RowId).Select(c => (c.RowId, Cap(c.Name.ExtractText()))).ToList();
        var grow = sheets.Sheet<ParamGrow>().Where(p => p.RowId is > 0 and <= 200).ToDictionary(p => (int)p.RowId);
        ExpToNext = grow.ToDictionary(kv => kv.Key, kv => (long)kv.Value.ExpToNext);
        long ExpFor(int level, ushort factor) => grow.TryGetValue(level, out var g) ? (long)factor * g.QuestExpModifier * g.ScaledQuestXP / 100 : 0;
        // ClassJobCategory is a name column then one bool column per ClassJob row, in row order: column = ClassJob row + 1
        // (checked on every cell against Lumina's named properties, 2026-12-12). Read by index, not by property name, so a
        // job added in a patch (BST in 7.x) counts before Lumina's generated sheet names its column.
        var catRaw = sheets.Raw("ClassJobCategory");
        var jobColumns = classJobs.Where(cj => cj.RowId + 1 < (uint)catRaw.Columns.Count).Select(cj => cj.RowId).OrderBy(x => x).ToArray();
        foreach (var cj in classJobs.Where(cj => cj.RowId + 1 >= (uint)catRaw.Columns.Count))
            problems.Add($"ClassJobCategory has no column for {cj.Abbreviation.ExtractText()} (ClassJob {cj.RowId})");
        var catCache = new Dictionary<uint, uint[]>();
        uint[] JobsIn(ClassJobCategory cat)
        {
            if (!catCache.TryGetValue(cat.RowId, out var jobs))
            {
                var row = catRaw.GetRow(cat.RowId);
                catCache[cat.RowId] = jobs = jobColumns.Where(j => row.ReadBoolColumn((int)j + 1)).ToArray();
            }
            return jobs;
        }

        var zones = new Dictionary<uint, Zone>();
        Zone? ZoneFor(Level lv)
        {
            var mapId = lv.Map.RowId;
            if (mapId == 0 || !lv.Map.IsValid) return null;
            if (zones.TryGetValue(mapId, out var z))
            {
                if (lv.Territory.RowId != 0) z.Territories.Add(lv.Territory.RowId);
                return z;
            }
            var map = lv.Map.Value;
            // The map's own territory, not the quest giver's: a giver can stand in an instanced copy of the map.
            var ttRef = map.TerritoryType.RowId != 0 && map.TerritoryType.IsValid ? map.TerritoryType : lv.Territory;
            if (ttRef.RowId == 0 || !ttRef.IsValid) return null;
            var tt = ttRef.Value;
            var name = map.PlaceName.ValueNullable?.Name.ExtractText() ?? "";
            var sub = map.PlaceNameSub.IsValid ? map.PlaceNameSub.Value.Name.ExtractText() : "";
            if (sub != "") name += $" ({sub})";
            if (name == "") name = tt.PlaceName.ValueNullable?.Name.ExtractText() ?? "";
            var region = map.PlaceNameRegion.IsValid ? map.PlaceNameRegion.Value.Name.ExtractText() : "";
            if (region == "") region = tt.PlaceNameRegion.IsValid ? tt.PlaceNameRegion.Value.Name.ExtractText() : "Other";
            z = new Zone(mapId, tt.RowId, name, region == "" ? "Other" : region,
                tt.ExVersion.RowId, tt.ExVersion.ValueNullable?.Name.ExtractText() ?? "", map.SizeFactor, map.OffsetX, map.OffsetY);
            if (lv.Territory.RowId != 0) z.Territories.Add(lv.Territory.RowId);
            return zones[mapId] = z;
        }

        // Every quest some NPC offers. Quest event ids are 0x1XXXX, the same as Quest row ids.
        var npcOffers = new HashSet<uint>();
        foreach (var npc in sheets.Sheet<ENpcBase>())
            foreach (var e in npc.ENpcData)
                if (e.RowId >> 16 == 1) npcOffers.Add(e.RowId);

        var quests = new List<QuestInfo>();
        foreach (var q in sheets.Sheet<Quest>())
        {
            var name = q.Name.ExtractText().Trim();
            if (name == "") continue;

            var levels = new List<LevelReq>();
            if (q.ClassJobCategory0.RowId != 0 && q.ClassJobCategory0.IsValid)
                levels.Add(new LevelReq(q.ClassJobLevel[0], q.ClassJobCategory0.RowId, q.ClassJobCategory0.Value.Name.ExtractText(), JobsIn(q.ClassJobCategory0.Value)));
            if (q.ClassJobCategory1.RowId != 0 && q.ClassJobCategory1.IsValid && q.ClassJobLevel[1] > 0)
                levels.Add(new LevelReq(q.ClassJobLevel[1], q.ClassJobCategory1.RowId, q.ClassJobCategory1.Value.Name.ExtractText(), JobsIn(q.ClassJobCategory1.Value)));

            Zone? zone = null;
            uint issuerTerritory = 0;
            float x = 0, z = 0;
            if (q.IssuerLocation.RowId != 0 && q.IssuerLocation.IsValid)
            {
                var lv = q.IssuerLocation.Value;
                zone = ZoneFor(lv);
                issuerTerritory = lv.Territory.RowId != 0 ? lv.Territory.RowId : zone?.TerritoryId ?? 0;
                x = lv.X;
                z = lv.Z;
            }

            // Lumina's default rows throw on read, so walk the journal chain only through valid refs.
            string genreName = "", catName = "", section = "";
            if (q.JournalGenre.RowId != 0 && q.JournalGenre.IsValid)
            {
                var genre = q.JournalGenre.Value;
                genreName = genre.Name.ExtractText();
                if (genre.JournalCategory.RowId != 0 && genre.JournalCategory.IsValid)
                {
                    var cat = genre.JournalCategory.Value;
                    catName = cat.Name.ExtractText();
                    if (cat.JournalSection.RowId != 0 && cat.JournalSection.IsValid)
                        section = cat.JournalSection.Value.Name.ExtractText();
                }
            }
            var hasMapIcon = q.EventIconType.RowId != 0 && q.EventIconType.IsValid && q.EventIconType.Value.MapIconAvailable != 0;

            var allied = q.BeastTribe.RowId != 0 || section.StartsWith("Allied Society", StringComparison.Ordinal);
            quests.Add(new QuestInfo
            {
                RowId = q.RowId,
                Name = name,
                ScriptId = q.Id.ExtractText(),
                ExpansionId = q.Expansion.RowId,
                Expansion = q.Expansion.ValueNullable?.Name.ExtractText() ?? "",
                Section = section == "" ? "(no journal section)" : section,
                Category = catName,
                Genre = genreName,
                JournalGenre = q.JournalGenre.RowId,
                Levels = levels,
                Previous = q.PreviousQuest.Select(p => p.RowId).Where(p => p != 0).ToArray(),
                PreviousAll = q.PreviousQuestJoin != 2,
                Locks = q.QuestLock.Select(p => p.RowId).Where(p => p != 0).ToArray(),
                Instances = q.InstanceContent.Select(p => p.RowId).Where(p => p != 0).ToArray(),
                InstancesAll = q.InstanceContentJoin != 2,
                IssuerLevel = q.IssuerLocation.RowId,
                IssuerNpc = q.IssuerStart.RowId,
                Zone = zone,
                IssuerTerritory = issuerTerritory,
                X = x,
                Z = z,
                EventIcon = q.EventIconType.RowId,
                IconKindHasMapIcon = hasMapIcon,
                Repeatable = q.IsRepeatable,
                Festival = q.Festival.RowId,
                TimeLimited = q.BellStart != q.BellEnd,
                GrandCompany = q.GrandCompany.RowId,
                GrandCompanyRank = q.GrandCompanyRank.RowId,
                BeastTribe = q.BeastTribe.RowId,
                BeastRank = q.BeastReputationRank.RowId,
                Mount = q.MountRequired.RowId,
                HouseRequired = q.IsHouseRequired,
                ClassJobRequired = q.ClassJobRequired.RowId,
                ClassJobUnlock = q.ClassJobUnlock.RowId,
                NoIssuerFlag = q.Unknown12,
                ExpFactor = q.ExpFactor,
                Exp = ExpFor(q.ClassJobLevel[0], q.ExpFactor),
                AlliedSociety = allied,
                OnNpcList = npcOffers.Contains(q.RowId),
            });
        }

        Quests = quests.Where(q => !q.AlliedSociety).ToList();
        ById = quests.ToDictionary(q => q.RowId);
        AlliedSocietyCount = quests.Count - Quests.Count;
        Zones = zones;
        Dependents = Quests.SelectMany(q => q.Previous.Select(p => (p, q.RowId)))
            .GroupBy(t => t.p).ToDictionary(g => g.Key, g => g.Select(t => t.RowId).Distinct().ToArray());
        foreach (var q in Quests)
            foreach (var p in q.Previous.Concat(q.Locks))
                if (!ById.ContainsKey(p)) problems.Add($"{q} points at quest {p}, which has no name");

        GrandCompanies = sheets.Sheet<GrandCompany>().ToDictionary(g => g.RowId, g => g.Name.ExtractText());
        BeastTribes = sheets.Sheet<BeastTribe>().ToDictionary(b => b.RowId, b => Cap(b.Name.ExtractText()));
        BeastRanks = sheets.Sheet<BeastReputationRank>().ToDictionary(b => b.RowId, b => b.Name.ExtractText());
        GcRanks = sheets.Sheet<GrandCompanyRank>().ToDictionary(r => r.RowId, r => $"rank {r.Tier}");
        Mounts = sheets.Sheet<Mount>().ToDictionary(m => m.RowId, m => m.Singular.ExtractText());
        InstanceNames = sheets.Sheet<InstanceContent>().ToDictionary(i => i.RowId,
            i => i.ContentFinderCondition.IsValid && i.ContentFinderCondition.RowId != 0 ? Cap(i.ContentFinderCondition.Value.Name.ExtractText()) : $"duty {i.RowId}");
        Problems = problems;
    }

    private static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    public string QuestName(uint id) => ById.TryGetValue(id, out var q) ? q.Name : $"quest {id}";
}
