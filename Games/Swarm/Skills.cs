using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Xna.Framework;

namespace NeonShapes;

/// <summary>One node of the skill tree, deserialized from Data/skills.json.</summary>
public class SkillNode
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Optional per-level names: index = owned level (0 = unbought).
    /// A node named beep can become boop, then bop.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string> Names { get; set; }
    public string Desc { get; set; } = "";
    public string Icon { get; set; }              // null/empty -> "O"
    public float X { get; set; }
    public float Y { get; set; }
    /// <summary>1 = single unlock, N = staged, 0 = infinitely upgradable.</summary>
    public int MaxLevel { get; set; } = 1;
    /// <summary>Cost currency override: "shards", "cores", or "essence";
    /// null = the tree's default (shards / essence).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string Currency { get; set; }
    public float BaseCost { get; set; }
    public float CostGrowth { get; set; } = 1.5f;
    public string Requires { get; set; }          // parent id; null = root
    public int RequiresLevel { get; set; } = 1;
    /// <summary>When true, children of this node only unlock once it is
    /// FULLY leveled (ignored for infinite nodes).</summary>
    public bool GateFull { get; set; }
    /// <summary>Node box size in pixels; 0 = default (36, roots 46).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Size { get; set; }
    /// <summary>Explicit per-stage costs; when set it overrides baseCost/growth.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<float> Costs { get; set; }
    /// <summary>statKey -> amount added per level; keys documented in skills.json.</summary>
    public Dictionary<string, float> Effects { get; set; } = new();

    [JsonIgnore]
    public Vector2 Position => new(X, Y);
}

/// <summary>One editable node tree backed by a json file (the skill tree and
/// the ascension tree are both instances of this).</summary>
public class SkillTreeData
{
    private readonly string _file;
    private readonly Func<List<SkillNode>> _fallback;
    private List<SkillNode> _nodes;

    public SkillTreeData(string file, Func<List<SkillNode>> fallback)
    {
        _file = file;
        _fallback = fallback;
        _nodes = fallback();
    }

    public IReadOnlyList<SkillNode> All => _nodes;

    /// <summary>Non-null if the last Load fell back.</summary>
    public string LoadError { get; private set; }

    public void Load()
    {
        LoadError = null;
        try
        {
            var nodes = JsonSerializer.Deserialize<List<SkillNode>>(
                File.ReadAllText(Path.Combine(SwarmData.DataDir, _file)), SwarmData.JsonOptions);
            if (nodes is { Count: > 0 } && nodes.All(n => !string.IsNullOrEmpty(n.Id)))
            {
                _nodes = nodes;
                return;
            }
            LoadError = $"{_file} is empty or has nodes without ids";
        }
        catch (Exception ex)
        {
            LoadError = ex.Message;
        }
        _nodes = _fallback();
    }

    public SkillNode ById(string id) => _nodes.FirstOrDefault(n => n.Id == id);

    /// <summary>Tree editor: add a node instance.</summary>
    public void AddNode(SkillNode node) => _nodes.Add(node);

    /// <summary>Tree editor: remove a node, splicing its children onto its parent.</summary>
    public void RemoveNode(SkillNode node)
    {
        foreach (var child in _nodes.Where(n => n.Requires == node.Id))
            child.Requires = node.Requires;
        _nodes.Remove(node);
    }

    /// <summary>Writes the tree back to its json file (upgrade editor).</summary>
    public void Save()
    {
        File.WriteAllText(Path.Combine(SwarmData.DataDir, _file),
            JsonSerializer.Serialize(_nodes, new JsonSerializerOptions { WriteIndented = true }));
    }
}

/// <summary>
/// The skill tree (Data/skills.json), the ascension tree (Data/ascension.json),
/// and the player stats derived from them. Node effects are generic
/// "statKey: amount per level" entries; Stat() sums BOTH trees so ascension
/// upgrades feed the same simulation keys.
/// </summary>
public static class Skills
{
    public static readonly SkillTreeData Main = new("skills.json", () => new List<SkillNode>
    {
        new() { Id = "root", Name = "Neon Core", Desc = "the heart of your circle" },
    });

    public static readonly SkillTreeData Asc = new("ascension.json", () => new List<SkillNode>
    {
        new()
        {
            Id = "ascadapt", Name = "Adaptation", Desc = "unlock the choose-3 draft",
            Icon = "3", MaxLevel = 1, BaseCost = 1, Effects = new() { ["choose3"] = 1f },
        },
    });

    public static IReadOnlyList<SkillNode> All => Main.All;

    public static string LoadError => Main.LoadError ?? Asc.LoadError;

    public static void Load()
    {
        Main.Load();
        Asc.Load();
    }

    /// <summary>Parentless free nodes (the root) are always owned.</summary>
    public static void EnsureFreeUnlocks(SwarmSave save)
    {
        foreach (var node in Main.All)
            if (string.IsNullOrEmpty(node.Requires) && node.BaseCost <= 0f && save.Level(node.Id) < 1)
                save.SetLevel(node.Id, 1);
        foreach (var node in Asc.All)
            if (string.IsNullOrEmpty(node.Requires) && node.BaseCost <= 0f && save.AscLevel(node.Id) < 1)
                save.SetAscLevel(node.Id, 1);
    }

    public static SkillNode ById(string id) => Main.ById(id);

    public static long Cost(SkillNode node, int level)
    {
        if (node.Costs is { Count: > 0 })
            return (long)MathF.Ceiling(node.Costs[Math.Clamp(level, 0, node.Costs.Count - 1)]);
        return (long)MathF.Ceiling(node.BaseCost * MathF.Pow(node.CostGrowth, level));
    }

    public static bool Unlocked(SwarmSave save, SkillNode node)
    {
        if (string.IsNullOrEmpty(node.Requires))
            return true;
        var parent = ById(node.Requires);
        if (parent == null)
            return false;
        int need = parent.GateFull && parent.MaxLevel > 0
            ? parent.MaxLevel
            : node.RequiresLevel;
        return save.Level(parent.Id) >= need;
    }

    /// <summary>Sum of an effect key across the skill tree only.</summary>
    public static float MainStat(SwarmSave s, string key)
    {
        float total = 0f;
        foreach (var node in Main.All)
        {
            int level = s.Level(node.Id);
            if (level > 0 && node.Effects != null && node.Effects.TryGetValue(key, out float amount))
                total += amount * level;
        }
        return total;
    }

    /// <summary>Sum of an effect key across the ascension tree only. Shard
    /// grants from this side must NOT feed lifetime essence.</summary>
    public static float AscStat(SwarmSave s, string key)
    {
        float total = 0f;
        foreach (var node in Asc.All)
        {
            int level = s.AscLevel(node.Id);
            if (level > 0 && node.Effects != null && node.Effects.TryGetValue(key, out float amount))
                total += amount * level;
        }
        return total;
    }

    /// <summary>Sum of an effect key across all owned levels in BOTH trees.</summary>
    public static float Stat(SwarmSave s, string key) => MainStat(s, key) + AscStat(s, key);

    // --- Derived stats: the single source of truth for the simulation ---

    public static float Damage(SwarmSave s) => Balance.Get("player.damage") + Stat(s, "damage");
    public static float ShotsPerSecond(SwarmSave s) => Balance.Get("player.fireRate") * (1f + Stat(s, "fireRateMult"));
    public static int Pierce(SwarmSave s) => (int)Stat(s, "pierce");
    public static int BulletCount(SwarmSave s) => 1 + (int)Stat(s, "bulletCount");
    public static float BulletSpeed(SwarmSave s) => Balance.Get("player.bulletSpeed") * (1f + Stat(s, "bulletSpeedMult"));
    public static float BulletSize(SwarmSave s) => Balance.Get("player.bulletSize") * (1f + Stat(s, "bulletSizeMult"));

    public static float MoveSpeed(SwarmSave s) => Balance.Get("player.moveSpeed") * (1f + Stat(s, "moveSpeedMult"));
    public static int MaxHp(SwarmSave s) => (int)Balance.Get("player.maxHp") + (int)Stat(s, "maxHp");
    public static float RegenPerSec(SwarmSave s) => Stat(s, "regen");
    public static float ContactReduction(SwarmSave s) => Stat(s, "contactReduction");
    public static bool HasShockwave(SwarmSave s) => Stat(s, "shockwave") > 0f;

    public static float BaseMaxHp(SwarmSave s) => Balance.Get("base.maxHp") + Stat(s, "baseHp");
    public static float BaseRepairOnClear(SwarmSave s) => Stat(s, "baseRepair");
    public static bool HasThorns(SwarmSave s) => Stat(s, "thorns") > 0f;

    public static float ShardMultiplier(SwarmSave s) => 1f + Stat(s, "shardValueMult");
    public static long WaveClearBonus(SwarmSave s) => (long)Stat(s, "waveShards");

    public static bool TowerUnlocked(SwarmSave s, string effectKey) => Stat(s, effectKey) > 0f;

    /// <summary>Global damage multiplier: Overclock plus Kindling's forever
    /// bonus per lifetime wave cleared.</summary>
    public static float GlobalDamageMult(SwarmSave s) =>
        1f + Stat(s, "globalDamageMult") + Stat(s, "kindling") * s.TotalWavesCleared;

    /// <summary>Shards per essence point: 100 base, lowered by Refined Essence
    /// (floors at 20).</summary>
    public static long EssenceDivisor(SwarmSave s) =>
        (long)MathF.Max(20f, 100f - Stat(s, "essenceRate"));
}
