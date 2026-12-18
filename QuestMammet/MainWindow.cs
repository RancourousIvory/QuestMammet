using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using RancourousIvory.Theme;

namespace QuestMammet;

/// <summary>/questmammet window: maps to clear, what to do next, what can't be cleared, and the self-checks.</summary>
public sealed class MainWindow : ThemedWindow
{
    private static readonly Vector4 Grey = MammetTheme.Muted;
    private static readonly Vector4 Green = MammetTheme.Good;
    private static readonly Vector4 Amber = MammetTheme.Warn;
    private static readonly Vector4 Red = MammetTheme.Bad;

    private readonly Plugin plugin;
    private string status = "";
    private List<(uint Quest, string Before, string After)>? diff;
    private string diffWhat = "";
    private ulong diffFor;
    private bool selectSettings;

    // Filtered zone view, rebuilt when the evaluation or a filter changes.
    private Planner? viewFor;
    private string viewKey = "";
    private List<ZoneSummary> view = [];

    // Levelling plan, rebuilt when the evaluation, the job or its level changes.
    private Planner? levelFor;
    private string levelKey = "";
    private LevelPlan? levelPlan;

    public MainWindow(Plugin plugin) : base("Quest Mammet###QuestMammetMain")
    {
        this.plugin = plugin;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(520, 360), MaximumSize = new Vector2(1800, 1600) };
        Size = new Vector2(820, 680);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void OnOpen() => plugin.Refresh();

    /// <summary>The installer's settings button: always opens, on the Settings tab.</summary>
    public void OpenSettings()
    {
        selectSettings = true;
        IsOpen = true;
        BringToFront();
    }

    public override void Draw()
    {
        var plan = plugin.Plan;
        if (diffFor != plugin.ContentId)
        {
            // Another character's results.
            diffFor = plugin.ContentId;
            diff = null;
            status = "";
        }
        if (plan == null) ImGui.TextColored(Grey, "Log in to a character to see its quests.");
        if (!ImGui.BeginTabBar("tabs")) return;
        if (plan != null)
        {
            Tab("Levelling", () => DrawLevelling(plan));
            Tab("Maps", () => DrawMaps(plan));
            Tab("Next best", () => DrawNextBest(plan));
            Tab("Can't clear", () => DrawOther(plan));
            Tab("Checks", () => DrawChecks(plan));
        }
        Tab("Settings", DrawSettings, selectSettings);
        selectSettings = false;
        ImGui.EndTabBar();
    }

    private static void Tab(string name, Action draw, bool select = false)
    {
        if (!ImGui.BeginTabItem(name, select ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None)) return;
        if (ImGui.BeginChild($"##{name}", Vector2.Zero)) draw();
        ImGui.EndChild();
        ImGui.EndTabItem();
    }

    private void DrawSettings()
    {
        var cfg = plugin.Config;
        var dtr = cfg.ShowServerInfoBar;
        if (ImGui.Checkbox("Show remaining quests for this map in the server info bar", ref dtr)) { cfg.ShowServerInfoBar = dtr; cfg.Save(); }
        var live = cfg.LiveCheck;
        if (ImGui.Checkbox("Compare with the game's quest offer icons on the map you're on", ref live)) { cfg.LiveCheck = live; cfg.Save(); }
        ImGui.TextColored(Grey, "The results of the comparison are on the Checks tab.");
    }

    /// <summary>Runs a button's file work; a locked file or full disk becomes a status line instead of breaking the frame.</summary>
    private void FileAction(string what, Action action)
    {
        try { action(); }
        catch (Exception e)
        {
            Plugin.Log.Error(e, $"{what} failed");
            status = $"{what} failed: {e.GetType().Name} (details in /xllog)";
        }
    }

    private bool InLevel(Verdict v) => v.Quest.Level >= plugin.Config.LevelMin && v.Quest.Level <= plugin.Config.LevelMax;

    private void DrawFilters(Planner plan)
    {
        var c = plugin.Config;
        var changed = false;
        var expansions = plan.Zones.Select(z => (z.Zone.ExpansionId, z.Zone.Expansion)).Distinct().OrderBy(e => e.ExpansionId).ToList();
        var current = c.ExpansionFilter == uint.MaxValue ? "All expansions" : expansions.FirstOrDefault(e => e.ExpansionId == c.ExpansionFilter).Expansion ?? "?";
        ImGui.SetNextItemWidth(170);
        if (ImGui.BeginCombo("##exp", current))
        {
            if (ImGui.Selectable("All expansions", c.ExpansionFilter == uint.MaxValue)) { c.ExpansionFilter = uint.MaxValue; changed = true; }
            foreach (var (id, name) in expansions)
                if (ImGui.Selectable(name, c.ExpansionFilter == id)) { c.ExpansionFilter = id; changed = true; }
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        ImGui.SetNextItemWidth(160);
        int lo = c.LevelMin, hi = c.LevelMax;
        if (ImGui.DragIntRange2("Level##lv", ref lo, ref hi, 0.2f, 1, 100))
        {
            c.LevelMin = Math.Clamp(lo, 1, 100);
            c.LevelMax = Math.Clamp(Math.Max(hi, c.LevelMin), 1, 100);
            changed = true;
        }
        ImGui.SameLine();
        var showClear = c.ShowClearMaps;
        if (ImGui.Checkbox("Clear maps", ref showClear)) { c.ShowClearMaps = showClear; changed = true; }
        ImGui.SameLine();
        var showLocked = c.ShowLocked;
        if (ImGui.Checkbox("Locked quests", ref showLocked)) { c.ShowLocked = showLocked; changed = true; }
        if (changed) c.Save();
    }

    private List<ZoneSummary> ZoneView(Planner plan)
    {
        var c = plugin.Config;
        var key = $"{c.ExpansionFilter}/{c.LevelMin}/{c.LevelMax}/{c.ShowClearMaps}";
        if (viewFor == plan && viewKey == key) return view;
        viewFor = plan;
        viewKey = key;
        view = plan.Verdicts.Values.Where(v => v.Quest.Zone != null && InLevel(v)
                && (c.ExpansionFilter == uint.MaxValue || v.Quest.Zone.ExpansionId == c.ExpansionFilter))
            .GroupBy(v => v.Quest.Zone!)
            .Select(g => new ZoneSummary(g.Key, g.Count(v => v.Bucket == Bucket.Done), g.Count(v => v.Bucket == Bucket.Available),
                g.Count(v => v.Bucket == Bucket.Locked), g.Count(v => v.Bucket == Bucket.InProgress), g.Count(v => v.Bucket == Bucket.Repeatable),
                g.Count(v => v.Bucket == Bucket.Unavailable), g.Count(v => v.Bucket == Bucket.NoIcon)))
            .Where(z => z.Total > 0 && (c.ShowClearMaps || z.Remaining > 0))
            .OrderBy(z => z.Zone.ExpansionId).ThenBy(z => z.Zone.Region).ThenBy(z => z.Zone.Name).ToList();
        return view;
    }

    private static string Exp(long exp) => exp == 0 ? "0 EXP" : $"{exp:N0} EXP";

    private uint LevelJob() => plugin.Config.LevelJob != 0 ? plugin.Config.LevelJob : plugin.Facts?.CurrentJob ?? 0;

    private string JobName(uint job) =>
        plugin.Data.LevelledJobs.Where(j => Levelling.SameBar(plugin.Data, j.Id, job)).Select(j => j.Name).FirstOrDefault()
        ?? plugin.Data.ClassJobAbbr.GetValueOrDefault(job, "?");

    private void DrawLevelling(Planner plan)
    {
        var cfg = plugin.Config;
        var facts = plugin.Facts;
        if (facts == null) return;
        var job = LevelJob();
        ImGui.SetNextItemWidth(240);
        var label = cfg.LevelJob == 0 ? $"Job I'm on ({JobName(job)})" : JobName(job);
        if (ImGui.BeginCombo("##job", label))
        {
            if (ImGui.Selectable($"Job I'm on ({JobName(facts.CurrentJob)})", cfg.LevelJob == 0)) { cfg.LevelJob = 0; cfg.Save(); }
            foreach (var (id, name) in plugin.Data.LevelledJobs.Where(j => facts.Level(j.Id) > 0).OrderBy(j => facts.Level(j.Id)).ThenBy(j => j.Name))
                if (ImGui.Selectable($"{name}  (lv {facts.Level(id)})", cfg.LevelJob == id)) { cfg.LevelJob = id; cfg.Save(); }
            ImGui.EndCombo();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Lowest level first. Pick one to plan for it whatever job you're on.");
        ImGui.SameLine();
        var hideZero = cfg.HideZeroExp;
        if (ImGui.Checkbox("Hide 0 EXP quests", ref hideZero)) { cfg.HideZeroExp = hideZero; cfg.Save(); }

        var level = facts.Level(job);
        var exp = facts.Exp(job);
        if (level == 0)
        {
            ImGui.TextColored(Amber, $"{JobName(job)} isn't unlocked on this character.");
            return;
        }
        var key = $"{job}/{level}/{exp}";
        if (levelFor != plan || levelKey != key || levelPlan == null)
        {
            levelFor = plan;
            levelKey = key;
            levelPlan = Levelling.Plan(plugin.Data, plan.Verdicts, job, level, exp);
        }
        var lp = levelPlan;
        var need = plugin.Data.ExpToNext.GetValueOrDefault(level);
        ImGui.TextUnformatted($"{JobName(job)} level {level}" + (level < Levelling.MaxLevel ? $", {exp:N0} / {need:N0} EXP" : " (max)"));
        IReadOnlyList<RouteStop> now = lp.RoundList.Count > 0 ? lp.RoundList[0].Stops : [];
        ImGui.TextColored(Green, now.Count == 0
            ? "Nothing to do right now at this level on this job."
            : $"Do now: {now.Count} quests, {Exp(now.Sum(r => r.Verdict.Quest.Exp))} → level {now[^1].LevelAfter}");
        ImGui.TextColored(Grey, $"Whole route: {lp.Route.Count} quests, {Exp(lp.TotalExp)} → level {lp.EndLevel}. " +
                                $"Not counted: {lp.OtherJobOnly} for other jobs only, {lp.BlockedOtherwise} needing more than level and quests.");
        ImGui.TextColored(Grey, "Each round is what the rounds before it open, by level or by quest chain. 'Level after' is where the route leaves you.");
        ImGui.Separator();

        foreach (var round in lp.RoundList)
        {
            var rows = round.Stops.Where(r => !cfg.HideZeroExp || r.Verdict.Quest.Exp > 0).ToList();
            if (rows.Count == 0) continue;
            var title = round.Number == 1 ? "Do now" : $"Round {round.Number}";
            var openFlag = round.Number == 1 ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None;
            if (!ImGui.CollapsingHeader($"{title}: {rows.Count} quests, {Exp(rows.Sum(r => r.Verdict.Quest.Exp))}, level {round.LevelFrom} → {round.LevelTo}###round{round.Number}", openFlag))
                continue;
            foreach (var map in rows.GroupBy(r => r.Verdict.Quest.Zone?.Name ?? "(no map)"))
            {
                if (!ImGui.TreeNodeEx($"{map.Key}: {map.Count()} quests, {Exp(map.Sum(r => r.Verdict.Quest.Exp))}###r{round.Number}{map.Key}", openFlag))
                    continue;
                if (ImGui.BeginTable($"t{round.Number}{map.Key}", 5, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit))
                {
                    ImGui.TableSetupColumn("Lv");
                    ImGui.TableSetupColumn("Quest", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupColumn("EXP");
                    ImGui.TableSetupColumn("Where");
                    ImGui.TableSetupColumn("Level after");
                    ImGui.TableHeadersRow();
                    foreach (var r in map.OrderBy(r => r.Verdict.Quest.Level))
                    {
                        var q = r.Verdict.Quest;
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn(); ImGui.TextColored(Amber, q.Level.ToString());
                        ImGui.TableNextColumn();
                        ImGui.PushID((int)q.RowId);
                        if (ImGui.SmallButton("Flag")) plugin.FlagOnMap(q);
                        ImGui.PopID();
                        ImGui.SameLine();
                        ImGui.TextUnformatted(r.Verdict.Bucket == Bucket.InProgress ? $"{q.Name} (accepted)" : q.Name);
                        if (ImGui.IsItemHovered()) ImGui.SetTooltip($"{q.Category}\n{r.Verdict.Reason}");
                        ImGui.TableNextColumn(); ImGui.TextUnformatted(q.Exp.ToString("N0"));
                        ImGui.TableNextColumn(); ImGui.TextColored(Grey, $"({q.MapX:0.0}, {q.MapY:0.0})");
                        ImGui.TableNextColumn(); ImGui.TextUnformatted(r.LevelAfter.ToString());
                    }
                    ImGui.EndTable();
                }
                ImGui.TreePop();
            }
        }
    }


    private void DrawMaps(Planner plan)
    {
        DrawFilters(plan);
        var zones = ZoneView(plan);
        var all = plan.Zones.Where(z => plugin.Config.ExpansionFilter == uint.MaxValue || z.Zone.ExpansionId == plugin.Config.ExpansionFilter).ToList();
        ImGui.TextColored(Grey, $"{zones.Sum(z => z.Available)} offered now · {zones.Sum(z => z.Locked)} locked · {zones.Sum(z => z.InProgress)} in progress · " +
                                $"{all.Count(z => z.Remaining == 0)} of {all.Count} maps clear (all levels)");
        ImGui.Separator();
        var here = Plugin.ClientState.TerritoryType;
        foreach (var exp in zones.GroupBy(z => (z.Zone.ExpansionId, z.Zone.Expansion)))
        {
            if (!ImGui.CollapsingHeader($"{exp.Key.Expansion}  ({exp.Sum(z => z.Available)} offered, {exp.Sum(z => z.Locked)} locked)###exp{exp.Key.ExpansionId}"))
                continue;
            foreach (var region in exp.GroupBy(z => z.Zone.Region))
            {
                ImGui.TextColored(Grey, region.Key);
                ImGui.Indent();
                foreach (var z in region)
                {
                    var label = $"{z.Zone.Name}{(z.Zone.Territories.Contains(here) ? "  ◀ you are here" : "")}";
                    var stats = z.Remaining == 0 ? "clear" : $"{z.Available} offered · {z.Locked} locked{(z.InProgress > 0 ? $" · {z.InProgress} in progress" : "")} · {z.Clear:P0}";
                    if (z.Remaining == 0) ImGui.PushStyleColor(ImGuiCol.Text, Green);
                    var open = ImGui.TreeNode($"{label}   {stats}###z{z.Zone.MapId}");
                    if (z.Remaining == 0) ImGui.PopStyleColor();
                    if (open)
                    {
                        DrawZone(plan, z.Zone);
                        ImGui.TreePop();
                    }
                }
                ImGui.Unindent();
            }
        }
    }

    private void DrawZone(Planner plan, Zone zone)
    {
        var qs = plan.InZone(zone.MapId).Where(InLevel).ToList();
        var stops = Planner.Stops(qs.Where(v => v.Bucket == Bucket.Available));
        foreach (var (s, i) in stops.Select((s, i) => (s, i)))
        {
            ImGui.TextColored(Grey, $"Stop {i + 1} near ({s.MapX:0.0}, {s.MapY:0.0}) – {s.Quests.Count} quests, lv {s.Quests.Min(v => v.Quest.Level)}–{s.Quests.Max(v => v.Quest.Level)}, {Exp(s.Quests.Sum(v => v.Quest.Exp))}");
            foreach (var v in s.Quests) QuestRow(v, plan);
        }
        foreach (var v in qs.Where(v => v.Bucket == Bucket.InProgress))
        {
            ImGui.TextColored(Green, "In progress:");
            ImGui.SameLine();
            QuestRow(v, plan);
        }
        if (!plugin.Config.ShowLocked) return;
        var locked = qs.Where(v => v.Bucket == Bucket.Locked).OrderBy(v => v.Quest.Level).ToList();
        if (locked.Count > 0 && ImGui.TreeNode($"Locked ({locked.Count})###lk{zone.MapId}"))
        {
            foreach (var v in locked)
            {
                ImGui.TextColored(Amber, $"Lv {v.Quest.Level,3}");
                ImGui.SameLine();
                ImGui.TextUnformatted($"{v.Quest.Name}  {Exp(v.Quest.Exp)}");
                ImGui.SameLine();
                ImGui.TextColored(Grey, v.Reason);
            }
            ImGui.TreePop();
        }
    }

    private void QuestRow(Verdict v, Planner plan)
    {
        ImGui.PushID((int)v.Quest.RowId);
        if (ImGui.SmallButton("Flag")) plugin.FlagOnMap(v.Quest);
        ImGui.PopID();
        ImGui.SameLine();
        ImGui.TextColored(Amber, $"Lv {v.Quest.Level,3}");
        ImGui.SameLine();
        ImGui.TextUnformatted(v.Quest.Name);
        ImGui.SameLine();
        var f = plan.FrontierOf(v);
        ImGui.TextColored(Grey, $"{Exp(v.Quest.Exp)} · {v.Quest.Category}{(f.OpensNow > 0 ? $" · opens {f.OpensNow}" : "")}");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"{v.Quest.ScriptId} (quest {v.Quest.RowId})\n{v.Reason}" +
                (f.OpensNowIds.Count > 0 ? "\nOpens: " + string.Join(", ", f.OpensNowIds.Select(plugin.Data.QuestName)) : ""));
    }

    private void DrawNextBest(Planner plan)
    {
        DrawFilters(plan);
        ImGui.TextColored(Grey, "Offered quests, ranked by how many locked quests each opens (opens now = it's their last blocker; leads to = everything after it).");
        if (!ImGui.BeginTable("next", 7, ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable | ImGuiTableFlags.BordersInnerV)) return;
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Opens now", ImGuiTableColumnFlags.WidthFixed, 70);
        ImGui.TableSetupColumn("Leads to", ImGuiTableColumnFlags.WidthFixed, 60);
        ImGui.TableSetupColumn("Maps", ImGuiTableColumnFlags.WidthFixed, 40);
        ImGui.TableSetupColumn("Quest", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("Lv", ImGuiTableColumnFlags.WidthFixed, 30);
        ImGui.TableSetupColumn("EXP", ImGuiTableColumnFlags.WidthFixed, 80);
        ImGui.TableSetupColumn("Map", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableHeadersRow();
        var c = plugin.Config;
        foreach (var f in plan.NextBest().Where(f => InLevel(f.Verdict) && (c.ExpansionFilter == uint.MaxValue || f.Verdict.Quest.Zone?.ExpansionId == c.ExpansionFilter)).Take(150))
        {
            var q = f.Verdict.Quest;
            ImGui.TableNextRow();
            ImGui.TableNextColumn(); ImGui.TextUnformatted(f.OpensNow.ToString());
            if (f.OpensNow > 0 && ImGui.IsItemHovered()) ImGui.SetTooltip(string.Join("\n", f.OpensNowIds.Select(plugin.Data.QuestName)));
            ImGui.TableNextColumn(); ImGui.TextUnformatted(f.LeadsTo.ToString());
            ImGui.TableNextColumn(); ImGui.TextUnformatted(f.Zones.ToString());
            ImGui.TableNextColumn();
            ImGui.PushID((int)q.RowId);
            if (ImGui.SmallButton("Flag")) plugin.FlagOnMap(q);
            ImGui.PopID();
            ImGui.SameLine(); ImGui.TextUnformatted(q.Name);
            ImGui.TableNextColumn(); ImGui.TextUnformatted(q.Level.ToString());
            ImGui.TableNextColumn(); ImGui.TextUnformatted(q.Exp.ToString("N0"));
            ImGui.TableNextColumn(); ImGui.TextUnformatted($"{q.Zone?.Name} ({q.MapX:0.0}, {q.MapY:0.0})");
        }
        ImGui.EndTable();
    }

    private void DrawOther(Planner plan)
    {
        ImGui.TextColored(Grey, $"Allied society quests ({plugin.Data.AlliedSocietyCount}) aren't tracked at all.");
        ImGui.TextWrapped("These don't count against a map. Each line is the rule that put the quest here; if one is wrong, the Checks tab's live check should catch it.");
        foreach (var bucket in new[] { Bucket.Unavailable, Bucket.Repeatable, Bucket.NoIcon })
        {
            var vs = plan.In(bucket).ToList();
            var title = bucket switch { Bucket.Unavailable => "Can't be done on this character", Bucket.Repeatable => "Repeatable (never clears)", _ => "No map icon" };
            if (!ImGui.CollapsingHeader($"{title} ({vs.Count})")) continue;
            foreach (var g in vs.GroupBy(v => bucket == Bucket.Repeatable ? v.Quest.Category : v.Rule).OrderByDescending(g => g.Count()))
            {
                if (!ImGui.TreeNode($"{(g.Key == "" ? "(no category)" : g.Key)} ({g.Count()})###{bucket}{g.Key}")) continue;
                foreach (var v in g.OrderBy(v => v.Quest.Level))
                {
                    ImGui.TextColored(Amber, $"Lv {v.Quest.Level,3}");
                    ImGui.SameLine();
                    ImGui.TextUnformatted(v.Quest.Name);
                    ImGui.SameLine();
                    ImGui.TextColored(Grey, $"{v.Quest.Zone?.Name} · {v.Reason}");
                }
                ImGui.TreePop();
            }
        }
    }

    private void DrawChecks(Planner plan)
    {
        if (status != "")
        {
            ImGui.TextColored(Amber, status);
            ImGui.Separator();
        }

        // 1. The game's map, here and now.
        ImGui.TextUnformatted("Live check (this map)");
        var c = plugin.LastCheck;
        if (!plugin.Config.LiveCheck) ImGui.TextColored(Grey, "Off. Turn it on in the Settings tab.");
        else if (c == null) ImGui.TextColored(Grey, "Waiting for the map to settle (a few seconds after a zone change).");
        else
        {
            ImGui.TextColored(c.Agrees ? Green : Red,
                $"{c.Zone}: game draws {c.Drawn} offer(s), Quest Mammet expects {c.Expected} – {(c.Agrees ? "agree" : $"{c.ExpectedNotDrawn.Count + c.DrawnNotExpected.Count} disagreement(s)")} ({c.At.ToLocalTime():HH:mm:ss})");
            foreach (var v in c.ExpectedNotDrawn)
                ImGui.TextColored(Amber, $"  Expected, not drawn: {v.Quest.Name} ({v.Quest.RowId}) at ({v.Quest.MapX:0.0}, {v.Quest.MapY:0.0})");
            foreach (var (d, v) in c.DrawnNotExpected)
                ImGui.TextColored(Amber, $"  Drawn, not expected: {v?.Quest.Name ?? d.Label} ({d.QuestRow}) – engine: {v?.Bucket.ToString() ?? "?"}, {v?.Reason}");
        }
        if (ImGui.TreeNode($"Raw offer markers ({plugin.LastDrawn.Count})"))
        {
            foreach (var d in plugin.LastDrawn)
                ImGui.TextColored(Grey, $"{d.QuestRow} {plugin.Data.QuestName(d.QuestRow)} | label '{d.Label}' terr {d.TerritoryId} map {d.MapId} level {d.LevelId} icon {d.IconId}");
            ImGui.TreePop();
        }

        // 2. Accumulated disagreements: the input for rules.json.
        var log = plugin.Memory.Mismatches;
        ImGui.Separator();
        ImGui.TextUnformatted($"Disagreement log ({log.Count}, seen twice or more: {log.Values.Count(m => m.Times >= 2)})");
        if (ImGui.Button("Export mismatches.json"))
            FileAction("Export", () =>
            {
                var dir = Plugin.PluginInterface.GetPluginConfigDirectory();
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "mismatches.json"), JsonSerializer.Serialize(log.Values.OrderBy(m => m.Zone).ThenBy(m => m.Quest), Rules.Json));
                // Not the full path: it has the Windows user name in it.
                status = @"Wrote mismatches.json to %AppData%\XIVLauncher\pluginConfigs\QuestMammet";
            });
        ImGui.SameLine();
        if (ImGui.Button("Clear log") && ImGui.GetIO().KeyCtrl) { log.Clear(); plugin.Config.Save(); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Hold Ctrl and click to clear.");
        foreach (var m in log.Values.OrderBy(m => m.Zone).ThenBy(m => m.Name))
            ImGui.TextColored(m.Times >= 2 ? Amber : Grey, $"{m.Zone}: {m.Name} ({m.Quest}) {m.Kind} x{m.Times} – engine {m.EngineBucket}/{m.EngineRule}");

        // 3. Totals to compare with the game's journal.
        ImGui.Separator();
        ImGui.TextUnformatted($"Completed: {plan.In(Bucket.Done).Count()} of {plan.Verdicts.Count} quests (compare with the game's own count)");
        if (ImGui.TreeNode("By journal section"))
        {
            foreach (var g in plan.Verdicts.Values.GroupBy(v => v.Quest.Section).OrderBy(g => g.Key))
                ImGui.TextColored(Grey, $"{g.Key}: {g.Count(v => v.Bucket == Bucket.Done)} done of {g.Count()}");
            ImGui.TreePop();
        }

        // 4. Snapshots for diffing after patches and rule changes.
        ImGui.Separator();
        ImGui.TextUnformatted("Snapshots");
        var who = plugin.Memory.Name;
        if (ImGui.Button("Save snapshot"))
            FileAction("Save snapshot", () =>
                status = "Saved " + Snapshot.From(plan.Verdicts, plugin.GameVersion, who, DateTime.UtcNow).Save(plugin.SnapshotDir, plugin.ContentId));
        ImGui.SameLine();
        if (ImGui.Button("Compare with last snapshot"))
            FileAction("Compare", () =>
            {
                var last = Snapshot.Latest(plugin.SnapshotDir, plugin.ContentId);
                if (last == null)
                {
                    status = "No snapshot saved for this character yet.";
                    return;
                }
                diff = Snapshot.Diff(last, Snapshot.From(plan.Verdicts, plugin.GameVersion, who, DateTime.UtcNow));
                diffWhat = $"since {last.Taken.ToLocalTime():yyyy-MM-dd HH:mm} (game {last.GameVersion})";
            });
        if (diff != null)
        {
            ImGui.TextColored(Grey, $"{diff.Count} change(s) {diffWhat}");
            foreach (var (q, before, after) in diff.Take(300))
                ImGui.TextUnformatted($"{plugin.Data.QuestName(q)} ({q}): {(before == "" ? "new" : before)} → {(after == "" ? "gone" : after)}");
        }

        // 5. Engine facts.
        ImGui.Separator();
        ImGui.TextColored(Grey, $"{plugin.Data.Quests.Count} quests, {plugin.Data.Zones.Count} maps, game {plugin.GameVersion}, " +
                                $"evaluated {plugin.LastEvaluated.ToLocalTime():HH:mm:ss}; first class {plugin.Data.ClassJobAbbr.GetValueOrDefault(plugin.Facts?.FirstClass ?? 0, "?")}, " +
                                $"Grand Company {plugin.Data.GrandCompanies.GetValueOrDefault(plugin.Facts?.GrandCompany ?? 0, "none")}");
        foreach (var p in plugin.Data.Problems.Concat(plugin.Rules.Problems))
            ImGui.TextColored(Amber, p);
    }
}
