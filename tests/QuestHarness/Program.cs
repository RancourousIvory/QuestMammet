using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Lumina;
using Lumina.Excel;
using QuestMammet;

// Usage: QuestHarness [sqpack dir]
// Builds Quest Mammet's quest table from the installed game, runs the engine on made-up characters and checks
// the rules against quests whose answer is known. Writes review lists next to the executable's working dir.
var sqpack = args.Length > 0 ? args[0] : @"C:\Program Files (x86)\SquareEnix\FINAL FANTASY XIV - A Realm Reborn\game\sqpack";
var gd = new GameData(sqpack);
var data = new QuestData(new LuminaSheets(gd));
Rules rules;
using (var fs = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "rules.json"))) rules = new Rules(fs, data);
var engine = new Eligibility(data, rules);
var fails = 0;
void Check(bool ok, string what) { if (!ok) { fails++; Console.WriteLine($"!! FAIL {what}"); } else Console.WriteLine($"   ok {what}"); }

Console.WriteLine($"Quests {data.Quests.Count}, maps with quest givers {data.Zones.Count}");
foreach (var p in data.Problems.Concat(rules.Problems)) Console.WriteLine($"  problem: {p}");
Check(rules.Problems.Count == 0, "rules.json loads cleanly");
Check(data.Problems.Count == 0, "game data loads with no problems (every job has a ClassJobCategory column)");
var newest = data.ClassJobAbbr.OrderByDescending(kv => kv.Key).First();
var dowReqs = data.Quests.SelectMany(q => q.Levels).Where(r => r.Category is 1 or 30 or 34).ToList();
Check(dowReqs.Count > 0 && dowReqs.All(r => r.ClassJobs.Contains(data.ClassJobAbbr.First(kv => kv.Value == "BST").Key)),
    $"BST counts in All Classes / Disciple of War (or Magic) quest level requirements ({dowReqs.Count} requirements; newest job {newest.Value})");
Check(data.Quests.Count > 4500, "over 4500 tracked quests");
var societyQuest = data.ById.Values.First(q => q.AlliedSociety);
var repeatQuest = data.Quests.First(q => q.Repeatable && !q.AlliedSociety);
var plainQuest = data.Quests.First(q => !q.Repeatable);
Check(!data.JudgedByEngine(societyQuest.RowId) && !data.JudgedByEngine(repeatQuest.RowId) && data.JudgedByEngine(plainQuest.RowId),
    $"live check skips allied society ({societyQuest.Name}) and repeatable ({repeatQuest.Name}) offer icons");

// --- Review lists (read these when changing a rule) ---
Directory.CreateDirectory("review");
File.WriteAllLines("review/starting-class.txt", data.Quests.Where(q => q.ClassJobUnlock != 0)
    .Select(q => $"{(engine.IsStartingClassQuest(q) ? "STARTING" : "other   ")} {q.RowId} {q.ScriptId,-18} {q.Name,-36} unlocks {data.ClassJobAbbr.GetValueOrDefault(q.ClassJobUnlock)} prev [{string.Join(",", q.Previous)}]"));
File.WriteAllLines("review/variants.txt", engine.SameNameVariants.Keys.Select(id => data.ById[id])
    .GroupBy(q => (q.Name, q.JournalGenre)).OrderBy(g => g.First().RowId)
    .Select(g => $"{g.Key.Name} [{g.First().Genre}]: " + string.Join(" | ", g.Select(q => $"{q.RowId} {q.ScriptId} {q.Zone?.Name} cju={q.ClassJobUnlock} prev=[{string.Join(",", q.Previous)}]"))));
Console.WriteLine($"Starting-class quests: {data.Quests.Count(engine.IsStartingClassQuest)}; same-name variant groups: {engine.SameNameVariants.Keys.Select(id => (data.ById[id].Name, data.ById[id].JournalGenre)).Distinct().Count()} (review/*.txt)");

// --- Scenario A: did the main scenario through the latest patch and nothing else; started as Archer in Gridania ---
var msq = data.Quests.Where(q => q.EventIcon == 3 && q.Section.StartsWith("Main Scenario")).ToList();
var last = msq.OrderByDescending(q => q.ExpansionId).ThenByDescending(q => q.RowId).First();
var done = new HashSet<uint>();
void Close(uint id)
{
    if (!data.ById.TryGetValue(id, out var q) || !done.Add(id)) return;
    if (q.PreviousAll) foreach (var p in q.Previous) Close(p);
    else if (q.Previous.Length > 0) Close(q.Previous.Contains(65575u) ? 65575u : q.Previous[0]);
}
Close(last.RowId);
var closeToHome = done.Select(id => data.ById[id]).Where(q => q.Name == "Close to Home").ToList();
Console.WriteLine($"\nScenario A: MSQ chain to '{last.Name}' ({last.RowId}) = {done.Count} quests; arrived via {string.Join(",", closeToHome.Select(q => q.ScriptId))}");
// Swap whatever Close to Home the walk picked for the Archer one, so the character is a Gridanian archer.
foreach (var q in closeToHome) done.Remove(q.RowId);
done.Remove(65643); done.Remove(66130);
done.Add(65575); done.Add(65659);
var a = new FakeFacts(done) { FirstClass = 5, GrandCompany = 2, AllLevels = 100, GcRank = 9, BeastRankAll = 0 };
var va = engine.Evaluate(a);
PrintBuckets(va);
Check(va[65659].Bucket == Bucket.Done, "Close to Home (ARC) done");
Check(va[65621].Bucket == Bucket.Unavailable && va[65621].Rule == "variant-done", "Close to Home (LNC, Gridania) closed by the ARC version");
Check(va[65644].Bucket == Bucket.Unavailable, $"Close to Home (Limsa) unavailable [{va[65644].Rule}: {va[65644].Reason}]");
Check(va[65643].Bucket == Bucket.Unavailable && va[65643].Rule == "group:start-town", "Coming to Limsa Lominsa unavailable (other start town)");
Check(va[65559].Bucket == Bucket.Unavailable && va[65559].Rule == "starting-class", "Way of the Lancer (starting-lancer version) unavailable for an archer");
Check(va[65557].Bucket != Bucket.Unavailable, $"Way of the Archer (starting version) open for an archer [{va[65557].Bucket}: {va[65557].Reason}]");
Check(va[66236].Bucket != Bucket.Unavailable && va[66237].Bucket == Bucket.Locked && va[66237].Blockers.Any(b => b.Kind == BlockerKind.GrandCompany), "My Little Chocobo: own GC open, Maelstrom version needs the Maelstrom");
Check(va.Values.All(v => v.Bucket != Bucket.Available || v.Quest.Zone != null), "every available quest has a map");
var plan = new Planner(data, va);
Console.WriteLine("  Next best (opens now / leads to / maps):");
foreach (var f in plan.NextBest().Take(12)) Console.WriteLine($"    {f.OpensNow,3} {f.LeadsTo,4} {f.Zones,3}  {f.Verdict.Quest.Name} ({f.Verdict.Quest.RowId}) lv{f.Verdict.Quest.Level} @ {f.Verdict.Quest.Zone?.Name}");
Console.WriteLine("  Maps with the most left:");
foreach (var z in plan.Zones.OrderByDescending(z => z.Remaining).Take(8)) Console.WriteLine($"    {z.Zone.Expansion,-16} {z.Zone.Region,-18} {z.Zone.Name,-28} done {z.Done,3} avail {z.Available,3} locked {z.Locked,3}  {z.Clear:P0}");
var gridania = plan.Zones.OrderByDescending(z => z.Available).First();
Console.WriteLine($"  Stops in {gridania.Zone.Name}:");
foreach (var s in Planner.Stops(plan.InZone(gridania.Zone.MapId).Where(v => v.Bucket == Bucket.Available)).Take(5))
    Console.WriteLine($"    ({s.MapX:0.0}, {s.MapY:0.0}) {s.Quests.Count}: {string.Join(", ", s.Quests.Take(4).Select(v => v.Quest.Name))}");
Check(plan.Zones.All(z => z.Zone.Name != "" && z.Zone.Expansion != ""), "every map has a name and an expansion");

// A map belongs to its own territory, not to whichever quest giver was read first.
foreach (var (map, terr, name) in new (uint, uint, string)[] { (11, 128, "Limsa Lominsa Upper Decks"), (12, 129, "Limsa Lominsa Lower Decks"), (2, 132, "New Gridania"), (13, 130, "Steps of Nald") })
    Check(data.Zones[map].TerritoryId == terr, $"{name} is territory {terr} (got {data.Zones[map].TerritoryId})");
Check(data.Zones[1025].Territories.IsSupersetOf([1269u, 1278u]), "Phantom Village covers both of its territories");
Check(data.Quests.All(q => q.Zone == null || q.Zone.Territories.Contains(q.IssuerTerritory)), "every quest giver stands in one of its map's territories");

// Live check: exactly the available quests of Limsa Upper Decks drawn means agreement; one missing or one extra doesn't.
var limsa = va.Values.Where(v => v.Bucket == Bucket.Available && v.Quest.IssuerTerritory == 128 && !v.Quest.TimeLimited)
    .Select(v => new DrawnOffer(v.Quest.RowId, 128, 11, 0, 0, v.Quest.Name)).ToList();
Check(limsa.Count > 0 && LiveCheck.Compare(128, va, limsa, DateTime.UtcNow, data.JudgedByEngine).Agrees, $"live check agrees in Limsa Upper Decks ({limsa.Count} offers)");
var missing = LiveCheck.Compare(128, va, limsa.Skip(1).ToList(), DateTime.UtcNow, data.JudgedByEngine);
Check(missing.ExpectedNotDrawn.Count == 1 && missing.DrawnNotExpected.Count == 0, "live check reports an offer the game doesn't draw");
var extra = LiveCheck.Compare(128, va, [.. limsa, new DrawnOffer(65659, 128, 11, 0, 0, "Close to Home")], DateTime.UtcNow, data.JudgedByEngine);
Check(extra.DrawnNotExpected.Count == 1 && extra.ExpectedNotDrawn.Count == 0, "live check reports an offer the engine doesn't expect");

// Map coordinates must agree with Dalamud's own MapUtil for every quest giver.
var worst = data.Quests.Where(q => q.Zone != null).Max(q => Math.Max(
    Math.Abs(q.MapX - Dalamud.Utility.MapUtil.ConvertWorldCoordXZToMapCoord(q.X, q.Zone!.SizeFactor, q.Zone.OffsetX)),
    Math.Abs(q.MapY - Dalamud.Utility.MapUtil.ConvertWorldCoordXZToMapCoord(q.Z, q.Zone!.SizeFactor, q.Zone.OffsetY))));
var adv = data.ById[65537];
Console.WriteLine($"  {adv.Name} giver at ({adv.MapX:0.0}, {adv.MapY:0.0}) on {adv.Zone?.Name}; worst difference from MapUtil {worst:0.000}");
Check(worst < 0.01, "map coordinates match Dalamud MapUtil");

// Why locked quests are locked, and the busiest map's reasons.
Console.WriteLine("  Locked by: " + string.Join(", ", va.Values.Where(v => v.Bucket == Bucket.Locked).SelectMany(v => v.Blockers.Select(b => b.Kind)).GroupBy(k => k).Select(g => $"{g.Key} {g.Count()}")));
var busiest = plan.Zones.OrderByDescending(z => z.Locked).First();
foreach (var g in plan.InZone(busiest.Zone.MapId).Where(v => v.Bucket == Bucket.Locked).GroupBy(v => v.Quest.Category).OrderByDescending(g => g.Count()).Take(5))
    Console.WriteLine($"    {busiest.Zone.Name} / {g.Key}: {g.Count()}  e.g. {g.First().Quest.Name}: {g.First().Reason}");
Check(va[65713].Bucket != Bucket.Unavailable, "So You Want to Be a Gladiator stays open to an archer");

// --- Retired quests: on no NPC's offer list. He's Got a Ticket to Ride was removed in 3.05 (Console Games Wiki, retired banner) ---
var retired = data.Quests.Where(q => !q.OnNpcList && q.IssuerNpc != 0).ToList();
Console.WriteLine("  Not on any NPC's list: " + string.Join(", ", retired.Select(q => $"{q.Name} ({q.RowId})")));
Check(va[66964].Bucket == Bucket.Unavailable && va[66964].Rule == "not-offered", "He's Got a Ticket to Ride is retired");
Check(retired.Count <= 10, "only a handful of quests are off every NPC list");

// --- Quest EXP against published rewards (ffxiv.consolegameswiki.com quest infoboxes, read 2026-11-30) ---
foreach (var (id, want) in new (uint, long)[] {
    (65537, 50), (65557, 400), (65542, 12960), (65680, 2880), (65750, 7920), (66054, 15840), (65768, 11880),
    (65770, 46800), (65588, 2340), (65569, 0), (67286, 11895), (67372, 12675), (67205, 5000), (66137, 100000),
    (67949, 216000), (68088, 10800), (68746, 448800), (69187, 22440), (69643, 994560), (70502, 248640), (70359, 0) })
    Check(data.ById[id].Exp == want, $"EXP {data.ById[id].Name} lv{data.ById[id].Level} = {want:N0} (got {data.ById[id].Exp:N0})");

// --- Allied society quests are not tracked ---
Console.WriteLine($"  Allied society quests dropped: {data.AlliedSocietyCount}");
Check(data.AlliedSocietyCount > 700 && data.Quests.All(q => !q.AlliedSociety && q.BeastTribe == 0), "no allied society quest in the tracker");
Check(data.ById.ContainsKey(66753) && !data.Quests.Any(q => q.RowId == 66753), "Peace for Thanalan (society intro, no tribe set) dropped but still named");

// --- Scenario B: everything done ---
var vb = engine.Evaluate(new FakeFacts(data.Quests.Select(q => q.RowId).ToHashSet()) { AllLevels = 100 });
Check(vb.Values.All(v => v.Bucket == Bucket.Done), "all complete -> all Done");

// --- Scenario C: brand-new Limsa marauder, level 1 ---
var vc = engine.Evaluate(new FakeFacts([]) { FirstClass = 3, Levels = { [3] = 1 } });
PrintBuckets(vc);
Check(vc[65643].Bucket == Bucket.Available, "Coming to Limsa Lominsa offered to a new character");
Check(vc[65537].Bucket == Bucket.Locked, "Gridania sidequest locked for a new character");
Check(vc[65715].Bucket == Bucket.Unavailable && vc[65715].Rule == "starting-class-pickup", "So You Want to Be a Marauder closed to a starting marauder");
Console.WriteLine("  New character's available: " + string.Join(", ", vc.Values.Where(v => v.Bucket == Bucket.Available).GroupBy(v => v.Quest.Category).Select(g => $"{g.Key} {g.Count()}")));

// --- Levelling: scenario A character's lowest bar, and a brand-new Limsa marauder ---
foreach (var (label, verdicts, job, level) in new[] { ("Scenario A as a level 1 culinarian", va, 15u, 1), ("New marauder", vc, 3u, 1) })
{
    var lp = Levelling.Plan(data, verdicts, job, level, 0);
    Console.WriteLine($"  {label}: {lp.Route.Count} quests, {lp.TotalExp:N0} EXP, level {lp.StartLevel} -> {lp.EndLevel}; other jobs only {lp.OtherJobOnly}, blocked otherwise {lp.BlockedOtherwise}");
    foreach (var r in lp.Rounds.Take(4))
        Console.WriteLine($"    round {r.Key}: {r.Count()} quests, {r.Sum(x => x.Verdict.Quest.Exp):N0} EXP -> lv{r.Last().LevelAfter}  e.g. {string.Join(", ", r.Take(3).Select(x => $"lv{x.Verdict.Quest.Level} {x.Verdict.Quest.Name} ({x.Verdict.Quest.Exp:N0})"))}");
    Check(lp.Route.All(x => Levelling.JobCanTake(data, x.Verdict.Quest, job)), $"{label}: every route quest fits the job");
    Check(lp.Route.Select(x => x.LevelAfter).Zip(lp.Route.Skip(1).Select(x => x.LevelAfter)).All(t => t.First <= t.Second), $"{label}: level never goes down along the route");
}
var lpA = Levelling.Plan(data, va, 15u, 1, 0);
Check(lpA.Route.Select((r, i) => (r, before: i == 0 ? lpA.StartLevel : lpA.Route[i - 1].LevelAfter)).All(t => Levelling.LevelOk(t.r.Verdict.Quest, t.before)),
    "Scenario A: no quest taken above the level you had when you took it");

Console.WriteLine(fails == 0 ? "\nALL CHECKS PASSED" : $"\n{fails} CHECK(S) FAILED");
return fails == 0 ? 0 : 1;

void PrintBuckets(Dictionary<uint, Verdict> v) =>
    Console.WriteLine("  " + string.Join("  ", Enum.GetValues<Bucket>().Select(b => $"{b} {v.Values.Count(x => x.Bucket == b)}"))
        + "\n  rules: " + string.Join(", ", v.Values.GroupBy(x => x.Rule.Split(':')[0] == "group" ? x.Rule : x.Rule).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} {g.Count()}")));

sealed class FakeFacts(HashSet<uint> done) : IPlayerFacts
{
    public uint FirstClass { get; init; }
    public uint GrandCompany { get; init; }
    public int AllLevels { get; init; }
    public Dictionary<uint, int> Levels { get; } = new();
    public int GcRank { get; init; }
    public int BeastRankAll { get; init; }
    public bool IsComplete(uint q) => done.Contains(q);
    public bool IsAccepted(uint q) => false;
    public int Level(uint cj) => Levels.TryGetValue(cj, out var l) ? l : AllLevels;
    public int GrandCompanyRank(uint gc) => gc == GrandCompany ? GcRank : 0;
    public bool JobUnlocked(uint cj) => Level(cj) > 0;
    public bool InstanceDone(uint i) => true;
    public bool MountUnlocked(uint m) => true;
    public int BeastRank(uint t) => BeastRankAll;
    public bool SeenOffered(uint q) => false;
}

sealed class LuminaSheets(GameData gd) : ISheets
{
    public ExcelSheet<T> Sheet<T>() where T : struct, IExcelRow<T> => gd.GetExcelSheet<T>()!;
    public ExcelSheet<RawRow> Raw(string name) => gd.Excel.GetSheet<RawRow>(name: name);
}
