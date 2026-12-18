using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace QuestMammet;

/// <summary>
/// Gates the Quest sheet doesn't hold (they live in quest scripts), each with the evidence for it.
/// Loaded from Data/rules.json. Every entry must say why it exists, and a quest it names must exist.
/// </summary>
public sealed class Rules
{
    public sealed class ExclusiveGroup
    {
        public string Id { get; set; } = "";
        public string Reason { get; set; } = "";
        public string Evidence { get; set; } = "";
        public uint[] Quests { get; set; } = [];
    }

    public sealed class HiddenGate
    {
        public string Id { get; set; } = "";
        /// <summary>Unavailable, Locked, NoIcon or Repeatable.</summary>
        public string Bucket { get; set; } = "";
        public string Reason { get; set; } = "";
        public string Evidence { get; set; } = "";
        public uint[] Quests { get; set; } = [];
    }

    public sealed class File
    {
        public List<ExclusiveGroup> ExclusiveGroups { get; set; } = [];
        public List<HiddenGate> HiddenGates { get; set; } = [];
    }

    public IReadOnlyList<ExclusiveGroup> ExclusiveGroups { get; }
    public IReadOnlyDictionary<uint, ExclusiveGroup> GroupOf { get; }
    public IReadOnlyDictionary<uint, (HiddenGate Gate, Bucket Bucket)> GateOf { get; }
    public IReadOnlyList<string> Problems { get; }

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public Rules(Stream json, QuestData data)
    {
        var file = JsonSerializer.Deserialize<File>(json, Json) ?? new File();
        var problems = new List<string>();
        var groupOf = new Dictionary<uint, ExclusiveGroup>();
        foreach (var g in file.ExclusiveGroups)
        {
            if (g.Reason == "" || g.Evidence == "") problems.Add($"group {g.Id}: reason and evidence are required");
            foreach (var q in g.Quests)
            {
                if (!data.ById.ContainsKey(q)) problems.Add($"group {g.Id}: no quest {q}");
                else if (!groupOf.TryAdd(q, g)) problems.Add($"group {g.Id}: quest {q} is already in group {groupOf[q].Id}");
            }
        }
        var gateOf = new Dictionary<uint, (HiddenGate, Bucket)>();
        foreach (var h in file.HiddenGates)
        {
            if (h.Reason == "" || h.Evidence == "") problems.Add($"gate {h.Id}: reason and evidence are required");
            if (!Enum.TryParse<Bucket>(h.Bucket, out var bucket) || bucket is Bucket.Done or Bucket.InProgress or Bucket.Available)
            {
                problems.Add($"gate {h.Id}: bucket '{h.Bucket}' must be Unavailable, Locked, NoIcon or Repeatable");
                continue;
            }
            foreach (var q in h.Quests)
            {
                if (!data.ById.ContainsKey(q)) problems.Add($"gate {h.Id}: no quest {q}");
                else if (!gateOf.TryAdd(q, (h, bucket))) problems.Add($"gate {h.Id}: quest {q} already has gate {gateOf[q].Item1.Id}");
            }
        }
        ExclusiveGroups = file.ExclusiveGroups;
        GroupOf = groupOf;
        GateOf = gateOf;
        Problems = problems;
    }
}
