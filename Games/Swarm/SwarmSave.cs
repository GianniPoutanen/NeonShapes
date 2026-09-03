using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace NeonShapes;

/// <summary>One tower in a saved layout (Blueprints), base-relative.</summary>
public class BlueprintTower
{
    public string Id { get; set; } = "";
    public float X { get; set; }
    public float Y { get; set; }
    public float Facing { get; set; }
    public float WallHalf { get; set; }
}

/// <summary>
/// Persistent progress for the swarm game: shards and upgrade levels survive
/// runs and game restarts. Stored as JSON in %APPDATA%/NeonShapes/swarm.json.
/// </summary>
public class SwarmSave
{
    public long Shards { get; set; }
    /// <summary>Special resource earned by completing levels; spent on special
    /// tech-tree unlocks (none defined yet).</summary>
    public long Cores { get; set; }
    public Dictionary<string, int> Upgrades { get; set; } = new();
    public List<string> CompletedLevels { get; set; } = new();
    public long TotalKills { get; set; }
    public long TotalRuns { get; set; }
    public double BestTime { get; set; }

    // --- Ascension: lives, lifetime-shard essence, and the second tree ---
    /// <summary>Deaths this ascension cycle; at max lives the tree resets.</summary>
    public int LivesLost { get; set; }
    /// <summary>Times the tree has burned; the ascension tree opens after the first.</summary>
    public long Ascensions { get; set; }
    /// <summary>Every shard ever collected; converts to essence on ascension.</summary>
    public long TotalShardsEarned { get; set; }
    /// <summary>How much of TotalShardsEarned past ascensions already converted.</summary>
    public long ShardsConverted { get; set; }
    /// <summary>Essence minted by ascensions (shards convert only at the burn).</summary>
    public long EssenceBanked { get; set; }
    public long EssenceSpent { get; set; }
    /// <summary>Extra essence granted outside the shard formula (Controlled
    /// Burn pays 1 per unspent life).</summary>
    public long BonusEssence { get; set; }
    /// <summary>Lifetime waves cleared; Kindling reads this for its damage bonus.</summary>
    public long TotalWavesCleared { get; set; }
    /// <summary>Stipend pays once per ascension cycle; reset at the burn.</summary>
    public bool StipendClaimed { get; set; }
    /// <summary>Card ids removed from the draft pool forever (Curated Pool).</summary>
    public List<string> BannedCards { get; set; } = new();
    /// <summary>Highest wave cleared per level THIS ascension cycle; Fast
    /// Forward lets the player skip waves at or below the record. Reset on burn.</summary>
    public Dictionary<string, int> WaveRecords { get; set; } = new();
    /// <summary>Blueprints: last tower layout per level, auto-built at run start.</summary>
    public Dictionary<string, List<BlueprintTower>> Blueprints { get; set; } = new();
    /// <summary>Lifetime kills per enemy type id (Threat Analysis scaling).</summary>
    public Dictionary<string, long> KillsByType { get; set; } = new();
    public Dictionary<string, int> AscUpgrades { get; set; } = new();

    /// <summary>Essence the NEXT ascension will mint from shards gathered since
    /// the last one. The divisor is 100 base, lowered by Refined Essence, and
    /// rounds to the nearest (so half the divisor makes a point).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public long PendingEssence
    {
        get
        {
            long d = Skills.EssenceDivisor(this);
            return (TotalShardsEarned - ShardsConverted + d / 2) / d;
        }
    }

    /// <summary>Spendable essence — only what ascensions have already minted.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public long Essence => EssenceBanked + BonusEssence - EssenceSpent;

    /// <summary>The ascension moment: pending shards become banked essence.</summary>
    public void ConvertEssence()
    {
        EssenceBanked += PendingEssence;
        ShardsConverted = TotalShardsEarned;
    }

    public int AscLevel(string skillId) => AscUpgrades.GetValueOrDefault(skillId);

    public void SetAscLevel(string skillId, int level) => AscUpgrades[skillId] = level;

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "NeonShapes", "swarm.json");

    public int Level(string skillId) => Upgrades.GetValueOrDefault(skillId);

    public void SetLevel(string skillId, int level) => Upgrades[skillId] = level;

    public static SwarmSave Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<SwarmSave>(File.ReadAllText(FilePath)) ?? new SwarmSave();
        }
        catch
        {
            // Corrupt save: start fresh rather than crash.
        }
        return new SwarmSave();
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }

    public void Wipe()
    {
        Shards = 0;
        Cores = 0;
        Upgrades.Clear();
        CompletedLevels.Clear();
        TotalKills = 0;
        TotalRuns = 0;
        BestTime = 0;
        LivesLost = 0;
        Ascensions = 0;
        TotalShardsEarned = 0;
        ShardsConverted = 0;
        EssenceBanked = 0;
        EssenceSpent = 0;
        BonusEssence = 0;
        TotalWavesCleared = 0;
        StipendClaimed = false;
        BannedCards.Clear();
        WaveRecords.Clear();
        Blueprints.Clear();
        KillsByType.Clear();
        AscUpgrades.Clear();
        Save();
    }
}
