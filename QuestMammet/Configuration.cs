using System;
using System.Collections.Generic;
using Dalamud.Configuration;

namespace QuestMammet;

/// <summary>What Quest Mammet keeps for one character.</summary>
[Serializable]
public class CharacterMemory
{
    public string Name { get; set; } = "";

    /// <summary>Live-check disagreements, keyed "quest:kind". Export them to turn into rules.json entries.</summary>
    public Dictionary<string, Mismatch> Mismatches { get; set; } = new();
}

[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    public bool ShowServerInfoBar { get; set; } = true;

    /// <summary>Compare the engine with the game's offer markers on the current map.</summary>
    public bool LiveCheck { get; set; } = true;

    // Zones tab filters.
    public uint ExpansionFilter { get; set; } = uint.MaxValue;
    public int LevelMin { get; set; } = 1;
    public int LevelMax { get; set; } = 100;
    public bool ShowClearMaps { get; set; } = false;
    public bool ShowLocked { get; set; } = true;

    // Levelling tab.
    /// <summary>ClassJob row to plan for; 0 follows the job you're on.</summary>
    public uint LevelJob { get; set; } = 0;
    public bool HideZeroExp { get; set; } = false;

    public Dictionary<ulong, CharacterMemory> Characters { get; set; } = new();

    public void Save() => Plugin.PluginInterface.SavePluginConfig(this);
}
