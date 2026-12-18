using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Command;
using Dalamud.Game.Gui.Dtr;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace QuestMammet;

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IPlayerState PlayerState { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static ICondition Condition { get; private set; } = null!;
    [PluginService] internal static IDtrBar DtrBar { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;
    [PluginService] internal static IUnlockState UnlockState { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;

    private const string Command = "/questmammet";
    private const string ShortCommand = "/qm";

    /// <summary>How often quest state is re-read. The quests are only judged again when something in it changed.</summary>
    private static readonly TimeSpan EvaluateInterval = TimeSpan.FromSeconds(3);
    /// <summary>How often the offer markers are compared, and how long after a zone change to wait first.</summary>
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ZoneSettle = TimeSpan.FromSeconds(8);

    public Configuration Config { get; }
    public QuestData Data { get; }
    public Rules Rules { get; }
    public Eligibility Engine { get; }
    public string GameVersion { get; }

    /// <summary>The latest evaluation; null until the character's quest state has loaded.</summary>
    public Planner? Plan { get; private set; }
    public GameFacts? Facts { get; private set; }
    public ZoneCheck? LastCheck { get; private set; }
    public IReadOnlyList<DrawnOffer> LastDrawn { get; private set; } = [];
    public ulong ContentId { get; private set; }
    public DateTime LastEvaluated { get; private set; }
    public string SnapshotDir => Path.Combine(PluginInterface.GetPluginConfigDirectory(), "snapshots");

    private readonly HashSet<uint> seenOffered = new();
    private readonly WindowSystem windows = new("QuestMammet");
    private readonly MainWindow mainWindow;
    private readonly IDtrBarEntry dtrEntry;
    private DateTime nextEvaluate = DateTime.MinValue;
    private DateTime nextCheck = DateTime.MinValue;
    private bool readFailed;
    private readonly List<string> commands = [];
    private (Planner? Plan, uint Territory, ZoneCheck? Check) dtrShows;

    public Plugin()
    {
        Config = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        Data = new QuestData(new DalamudSheets(DataManager));
        using (var json = typeof(Plugin).Assembly.GetManifestResourceStream("QuestMammet.rules.json")
                          ?? throw new InvalidOperationException("rules.json is missing from the plugin"))
            Rules = new Rules(json, Data);
        foreach (var p in Data.Problems.Concat(Rules.Problems))
            Log.Warning(p);
        Engine = new Eligibility(Data, Rules);
        GameVersion = DataManager.GameData.Repositories.TryGetValue("ffxiv", out var repo) ? repo.Version : "";
        Log.Information($"Quest Mammet: {Data.Quests.Count} quests on {Data.Zones.Count} maps, game {GameVersion}");

        mainWindow = new MainWindow(this);
        windows.AddWindow(mainWindow);
        try
        {
            dtrEntry = DtrBar.Get("Quest Mammet");
            dtrEntry.OnClick = _ => mainWindow.Toggle();
            foreach (var c in new[] { Command, ShortCommand })
            {
                if (CommandManager.AddHandler(c, new CommandInfo(OnCommand) { HelpMessage = "Open Quest Mammet.", ShowInHelp = c == Command }))
                    commands.Add(c);
                else
                    Log.Warning($"{c} is already taken by another plugin");
            }

            PluginInterface.UiBuilder.Draw += windows.Draw;
            PluginInterface.UiBuilder.OpenMainUi += mainWindow.Toggle;
            PluginInterface.UiBuilder.OpenConfigUi += mainWindow.OpenSettings;
            Framework.Update += OnUpdate;
            ClientState.TerritoryChanged += OnTerritoryChanged;
            ClientState.Logout += OnLogout;
        }
        catch
        {
            // Dalamud doesn't dispose a plugin whose constructor threw.
            Unregister();
            throw;
        }
    }

    public void Dispose()
    {
        Unregister();
        Config.Save();
    }

    private void Unregister()
    {
        ClientState.Logout -= OnLogout;
        ClientState.TerritoryChanged -= OnTerritoryChanged;
        Framework.Update -= OnUpdate;
        PluginInterface.UiBuilder.Draw -= windows.Draw;
        PluginInterface.UiBuilder.OpenMainUi -= mainWindow.Toggle;
        PluginInterface.UiBuilder.OpenConfigUi -= mainWindow.OpenSettings;
        foreach (var c in commands) CommandManager.RemoveHandler(c);
        dtrEntry?.Remove();
        windows.RemoveAllWindows();
    }

    public CharacterMemory Memory
    {
        get
        {
            if (!Config.Characters.TryGetValue(ContentId, out var m))
                Config.Characters[ContentId] = m = new CharacterMemory { Name = PlayerState.IsLoaded ? PlayerState.CharacterName : "" };
            return m;
        }
    }

    /// <summary>Re-read and re-evaluate on the next frame.</summary>
    public void Refresh() => nextEvaluate = DateTime.MinValue;

    private void OnTerritoryChanged(uint territory)
    {
        nextEvaluate = DateTime.MinValue;
        nextCheck = DateTime.UtcNow + ZoneSettle;
        LastCheck = null;
    }

    private void OnLogout(int type, int code)
    {
        Forget();
        Config.Save();
    }

    /// <summary>Drops everything read from the current character.</summary>
    private void Forget()
    {
        Plan = null;
        Facts = null;
        LastCheck = null;
        LastDrawn = [];
        ContentId = 0;
        seenOffered.Clear();
        nextEvaluate = DateTime.MinValue;
    }

    /// <summary>Re-reads the character, and judges the quests again if anything that matters changed.</summary>
    private void Evaluate(DateTime now)
    {
        if (PlayerState.ContentId != ContentId)
        {
            Forget();
            ContentId = PlayerState.ContentId;
            Memory.Name = PlayerState.CharacterName;
        }
        nextEvaluate = now + EvaluateInterval;
        var facts = GameFacts.Read(Data, seenOffered);
        if (Plan == null || Facts == null || !facts.SameVerdicts(Facts))
            Plan = new Planner(Data, Engine.Evaluate(facts));
        Facts = facts;
        LastEvaluated = now;
    }

    private void OnUpdate(IFramework framework)
    {
        if (!ClientState.IsLoggedIn || !PlayerState.IsLoaded)
        {
            if (Plan != null) Forget();
            dtrEntry.Shown = false;
            return;
        }
        if (!Config.LiveCheck) LastCheck = null;
        // Nothing to do it for: window closed, info bar and live check both off.
        if (!mainWindow.IsOpen && !Config.ShowServerInfoBar && !Config.LiveCheck)
        {
            dtrEntry.Shown = false;
            return;
        }
        var now = DateTime.UtcNow;
        if (now >= nextEvaluate)
        {
            nextEvaluate = now + EvaluateInterval;
            try
            {
                Evaluate(now);
                readFailed = false;
            }
            catch (Exception e)
            {
                if (!readFailed) Log.Error(e, "Failed to read quest state");
                readFailed = true;
            }
        }

        if (Plan != null && now >= nextCheck && Quiet())
        {
            nextCheck = now + CheckInterval;
            try
            {
                LastDrawn = GameMarkers.ReadOffers();
                foreach (var d in LastDrawn) seenOffered.Add(d.QuestRow);
                // Judge from the same moment as the markers, or a quest accepted since the last read looks like a disagreement.
                Evaluate(now);
                if (Config.LiveCheck)
                {
                    LastCheck = LiveCheck.Compare(ClientState.TerritoryType, Plan.Verdicts, LastDrawn, now, Data.JudgedByEngine);
                    // Only zones with quest givers say anything; an empty list in a quest-less zone isn't evidence.
                    if (LastCheck.Expected + LastCheck.Drawn > 0)
                    {
                        LiveCheck.Resolve(LastCheck, Memory.Mismatches);
                        LiveCheck.Record(LastCheck, Memory.Mismatches);
                    }
                }
            }
            catch (Exception e)
            {
                Log.Error(e, "Failed to read map markers");
                nextCheck = now + TimeSpan.FromMinutes(1);
            }
        }

        UpdateDtr();
    }

    /// <summary>Marker lists are only trustworthy outside duties, cutscenes and zone transitions.</summary>
    private static bool Quiet() =>
        !Condition[ConditionFlag.BetweenAreas] && !Condition[ConditionFlag.BetweenAreas51] && !Condition[ConditionFlag.BoundByDuty]
        && !Condition[ConditionFlag.OccupiedInCutSceneEvent] && !Condition[ConditionFlag.WatchingCutscene] && !Condition[ConditionFlag.WatchingCutscene78];

    private void UpdateDtr()
    {
        dtrEntry.Shown = Config.ShowServerInfoBar && Plan != null;
        if (!dtrEntry.Shown || Plan == null) return;
        var shows = (Plan, (uint)ClientState.TerritoryType, LastCheck);
        if (shows == dtrShows) return;
        dtrShows = shows;
        var here = Plan.Zones.Where(z => z.Zone.Territories.Contains(ClientState.TerritoryType)).ToList();
        var avail = here.Sum(z => z.Available);
        var locked = here.Sum(z => z.Locked);
        dtrEntry.Text = here.Count == 0 ? "Quests –" : $"Quests {avail}";
        dtrEntry.Tooltip = (here.Count == 0 ? "No quest givers on this map." : $"Here: {avail} offered, {locked} locked, {here.Sum(z => z.InProgress)} in progress")
            + (LastCheck is { Agrees: false } c ? $"\nLive check: {c.ExpectedNotDrawn.Count + c.DrawnNotExpected.Count} disagreement(s)" : "")
            + "\nClick: open Quest Mammet";
    }

    /// <summary>Puts the map flag on a quest giver and opens that map.</summary>
    public unsafe void FlagOnMap(QuestInfo q)
    {
        if (q.Zone == null) return;
        var agent = AgentMap.Instance();
        if (agent == null) return;
        agent->SetFlagMapMarker(q.Zone.TerritoryId, q.Zone.MapId, new Vector3(q.X, 0, q.Z), 60561);
        agent->OpenMapByMapId(q.Zone.MapId, q.Zone.TerritoryId, false);
    }

    private void OnCommand(string command, string args) => mainWindow.Toggle();
}
