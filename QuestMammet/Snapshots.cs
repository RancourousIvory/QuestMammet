using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace QuestMammet;

/// <summary>Every quest's bucket and rule at one moment, saved as JSON so patches and rule changes can be diffed.</summary>
public sealed class Snapshot
{
    public DateTime Taken { get; set; }
    public string GameVersion { get; set; } = "";
    public string Character { get; set; } = "";
    /// <summary>Quest row → "Bucket|rule".</summary>
    public SortedDictionary<uint, string> Quests { get; set; } = new();

    public static Snapshot From(IReadOnlyDictionary<uint, Verdict> verdicts, string gameVersion, string character, DateTime now) => new()
    {
        Taken = now,
        GameVersion = gameVersion,
        Character = character,
        Quests = new SortedDictionary<uint, string>(verdicts.ToDictionary(kv => kv.Key, kv => $"{kv.Value.Bucket}|{kv.Value.Rule}")),
    };

    /// <summary>Files are named by content id, so characters who share a name don't share snapshots. Returns the file name.</summary>
    public string Save(string dir, ulong contentId)
    {
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"{contentId:X16}-{Taken:yyyyMMdd-HHmmss}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(this, Rules.Json));
        return Path.GetFileName(path);
    }

    public static Snapshot? Latest(string dir, ulong contentId)
    {
        if (!Directory.Exists(dir)) return null;
        foreach (var f in Directory.GetFiles(dir, $"{contentId:X16}-*.json").OrderByDescending(f => f, StringComparer.Ordinal))
        {
            try
            {
                var s = JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(f), Rules.Json);
                if (s != null) return s;
            }
            catch (JsonException) { }
        }
        return null;
    }

    /// <summary>Quests whose bucket or rule differs: (quest, before, after); missing on one side shows as "".</summary>
    public static List<(uint Quest, string Before, string After)> Diff(Snapshot before, Snapshot after) =>
        before.Quests.Keys.Union(after.Quests.Keys)
            .Select(id => (id, before.Quests.GetValueOrDefault(id, ""), after.Quests.GetValueOrDefault(id, "")))
            .Where(t => t.Item2 != t.Item3).OrderBy(t => t.id).ToList();
}
