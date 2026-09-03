using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace NeonShapes;

/// <summary>One card in the pre-wave choose-3 draft, from Data/perks.json.</summary>
public class PerkDef
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Desc { get; set; } = "";
    public string Rarity { get; set; } = "common";   // common | rare | epic | legendary
    /// <summary>Disabled cards never appear in the draft (balancing toggle).</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>One-time cards leave the pool for the rest of the run once taken.</summary>
    public bool OneTime { get; set; }
    /// <summary>Run-scoped stat bonuses (same keys as skill effects).</summary>
    public Dictionary<string, float> Effects { get; set; } = new();
    /// <summary>If set, picking this perk places a tower of this id.</summary>
    public string Tower { get; set; }
    /// <summary>Skill effect key that must be owned for this perk to appear.</summary>
    public string UnlockKey { get; set; }
    /// <summary>Draft pool: null/"wave" = pre-wave draft, "start" = the
    /// start-of-level weapon loadout draft.</summary>
    public string Pool { get; set; }
    /// <summary>Run perk key that must be active this run for the card to
    /// appear (weapon synergy cards, e.g. "weaponCannon").</summary>
    public string RequiresPerk { get; set; }
}

/// <summary>The draft pool, loaded from Data/perks.json.</summary>
public static class Perks
{
    private static List<PerkDef> _all = Fallback();

    public static IReadOnlyList<PerkDef> All => _all;

    public static string LoadError { get; private set; }

    public static void Load()
    {
        LoadError = null;
        try
        {
            var perks = JsonSerializer.Deserialize<List<PerkDef>>(
                File.ReadAllText(Path.Combine(SwarmData.DataDir, "perks.json")), SwarmData.JsonOptions);
            if (perks is { Count: > 0 })
            {
                _all = perks;
                return;
            }
            LoadError = "perks.json is empty";
        }
        catch (Exception ex)
        {
            LoadError = ex.Message;
        }
        _all = Fallback();
    }

    /// <summary>Card editor: add, remove, and persist to Data/perks.json.</summary>
    public static void Add(PerkDef perk) => _all.Add(perk);

    public static void Remove(PerkDef perk) => _all.Remove(perk);

    public static void Save()
    {
        File.WriteAllText(Path.Combine(SwarmData.DataDir, "perks.json"),
            JsonSerializer.Serialize(_all, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static List<PerkDef> Fallback() => new()
    {
        new PerkDef { Id = "dmg", Name = "Sharper Bolts", Desc = "+0.5 damage", Effects = { ["damage"] = 0.5f } },
        new PerkDef { Id = "rate", Name = "Rapid Fire", Desc = "+15% fire rate", Effects = { ["fireRateMult"] = 0.15f } },
        new PerkDef { Id = "hp", Name = "Vitality", Desc = "+10 max hp", Effects = { ["maxHp"] = 10f } },
    };
}
