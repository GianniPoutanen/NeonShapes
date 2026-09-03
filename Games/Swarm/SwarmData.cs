using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Xna.Framework;

namespace NeonShapes;

public class EnemyTypeDef
{
    public float Health { get; set; } = 5;
    public float Speed { get; set; } = 80;
    public float SpeedVariance { get; set; } = 30;
    public float Size { get; set; } = 14;
    public float SizeVariance { get; set; } = 3;
    public float DamageToBase { get; set; } = 1;
    /// <summary>Seconds between base attacks while latched on.</summary>
    public float AttackInterval { get; set; } = 1;
    /// <summary>Knockback multiplier: 1 = normal, 0 = immune (bullets, shoves, repulsors).</summary>
    public float Knockback { get; set; } = 1;
    /// <summary>Body shape: dart (default), square, circle, triangle, hexagon, pentagon.</summary>
    public string Shape { get; set; } = "dart";
    /// <summary>Lateral weave while approaching (0 = none); fades out near the base.</summary>
    public float Swerve { get; set; } = 0;
    /// <summary>Bosses trigger hit-stop on death.</summary>
    public bool Boss { get; set; }
    public float ContactDamage { get; set; } = 4;
    public long Bounty { get; set; } = 1;
    /// <summary>Frontal shield arc in degrees (0 = none): bullets arriving from
    /// within this arc of the enemy's facing (toward the base) are blocked.</summary>
    public float ShieldArc { get; set; }
    /// <summary>Shield hit points: each blocked bullet chips it by its damage;
    /// at 0 the shield shatters. 0 = unbreakable.</summary>
    public float ShieldDurability { get; set; }
    /// <summary>Shield hp regenerated per second while the shield is up.</summary>
    public float ShieldRegen { get; set; }
    /// <summary>Seconds after a shield break until it reboots to full
    /// (0 = a broken shield stays broken).</summary>
    public float ShieldReboot { get; set; }
    /// <summary>Heal pulse radius (0 = none); heals HealAmount hp to nearby
    /// enemies every HealInterval seconds.</summary>
    public float HealRadius { get; set; }
    public float HealAmount { get; set; } = 3;
    public float HealInterval { get; set; } = 1.5f;
    /// <summary>Death explosion radius (0 = none); deals ExplodeDamage to the
    /// player AND other enemies caught in the blast.</summary>
    public float ExplodeRadius { get; set; }
    public float ExplodeDamage { get; set; } = 5;
    /// <summary>Jam pulse radius (0 = none); every JamInterval seconds, turrets
    /// in range go offline for JamDuration seconds.</summary>
    public float JamRadius { get; set; }
    public float JamInterval { get; set; } = 1f;
    public float JamDuration { get; set; } = 0.5f;

    // --- Boss behaviors (all optional; 0/null = off) ---
    /// <summary>Shield arc rotation in degrees/second (Monolith): the guarded
    /// side sweeps instead of facing the base.</summary>
    public float ShieldSpin { get; set; }
    /// <summary>Summoner (Broodmother): spawns SummonCount of SummonType every
    /// SummonInterval seconds while alive.</summary>
    public string SummonType { get; set; }
    public float SummonInterval { get; set; }
    public float SummonCount { get; set; } = 1;
    /// <summary>Orbiter (Conductor): circles the base at this radius instead
    /// of attacking it.</summary>
    public float OrbitRadius { get; set; }
    /// <summary>Pack guard (Choir): damage taken is multiplied by this while
    /// another enemy of the same type is alive (e.g. 0.35 = 65% reduction).</summary>
    public float PackGuard { get; set; }
    /// <summary>Ranged attacker (Anthem): fires bolts at the player or base.</summary>
    public float ShotDamage { get; set; }
    public float ShotInterval { get; set; }
    public float ShotSpeed { get; set; } = 300;
    public float ShotRange { get; set; } = 500;
    /// <summary>Splitter (Colossus): every SplitHpStep damage taken spawns a
    /// SplitType enemy and the body shrinks with its remaining hp.</summary>
    public string SplitType { get; set; }
    public float SplitHpStep { get; set; }
    public string ColorFull { get; set; } = "FF9600";
    public string ColorLow { get; set; } = "FF1919";
}

public class WaveSpawn
{
    public string Type { get; set; } = "grunt";
    public int Count { get; set; } = 1;
}

/// <summary>One spawn group inside a wave: its own enemies, timing, and
/// direction — so a wave can be e.g. brutes from the north plus grunts from
/// the south.</summary>
public class WaveGroupDef
{
    /// <summary>Seconds after the wave starts before this group begins spawning.</summary>
    public float SpawnDelay { get; set; } = 3;
    /// <summary>Seconds between individual spawns.</summary>
    public float SpawnRate { get; set; } = 1;
    /// <summary>Compass degrees (0/360 = top, 90 = right); one entry is picked
    /// at random for the whole group. Null/empty = attack from anywhere.</summary>
    public List<float> Directions { get; set; }
    /// <summary>Angular width (degrees) of the spawn arc around the chosen direction.</summary>
    public float Spread { get; set; } = 60;
    /// <summary>Elite group: 3x health/damage/bounty, 4x shields, gold frame.</summary>
    public bool Elite { get; set; }
    public List<WaveSpawn> Enemies { get; set; } = new();
}

public class WaveDef
{
    public List<WaveGroupDef> Groups { get; set; } = new();

    // Legacy single-group wave fields from older level files; folded into
    // Groups by Migrate() at load time and nulled so saves stay clean.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float? SpawnDelay { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float? SpawnRate { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<float> Directions { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float? Spread { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<WaveSpawn> Enemies { get; set; }

    public void Migrate()
    {
        Groups ??= new List<WaveGroupDef>();
        if (Groups.Count == 0 && Enemies is { Count: > 0 })
        {
            Groups.Add(new WaveGroupDef
            {
                SpawnDelay = SpawnDelay ?? 3,
                SpawnRate = SpawnRate ?? 1,
                Directions = Directions,
                Spread = Spread ?? 60,
                Enemies = Enemies,
            });
        }
        SpawnDelay = null;
        SpawnRate = null;
        Directions = null;
        Spread = null;
        Enemies = null;
    }
}

/// <summary>Wall shape the enemies must path around. X/Y are offsets from the
/// base; Size is the half-extent in pixels. Shape: square (default), circle,
/// triangle, or hexagon. Overlapping/adjacent walls render merged.</summary>
public class ObstacleDef
{
    public float X { get; set; }
    public float Y { get; set; }
    public float Size { get; set; } = 40;
    public string Shape { get; set; } = "square";
}

public class PointDef
{
    public float X { get; set; }
    public float Y { get; set; }
}

/// <summary>Free-form wall polygon (vertex tool); points are base-relative.</summary>
public class PolygonDef
{
    public List<PointDef> Points { get; set; } = new();
}

public class LevelDef
{
    public string Name { get; set; } = "Unnamed";
    /// <summary>Sort position in the level select (ties fall back to filename).</summary>
    public int Order { get; set; }
    /// <summary>First-completion bonus rewards, on top of the standard core.</summary>
    public long BonusShards { get; set; }
    public int BonusCores { get; set; }
    /// <summary>Suppress boss health bars on this level, so boss types can be
    /// used as ordinary heavies.</summary>
    public bool HideBossBars { get; set; }
    /// <summary>Playable field radius around the base (player leash + spawn ring).</summary>
    public float ArenaRadius { get; set; } = 1040;
    public List<ObstacleDef> Obstacles { get; set; } = new();
    public List<PolygonDef> Polygons { get; set; } = new();
    /// <summary>Player spawn, base-relative; null = the default (below the base).</summary>
    public PointDef Spawn { get; set; }
    /// <summary>The level's waves; edited via the wave panel in the level editor.
    /// Null/empty gets a single starter wave at runtime.</summary>
    public List<WaveDef> Waves { get; set; }
}

public record LevelEntry(string Path, LevelDef Level);

/// <summary>Levels live one-per-file in Data/Levels/*.json; the editor writes here.</summary>
public static class LevelStore
{
    public static string LevelsDir => Path.Combine(SwarmData.DataDir, "Levels");

    public static List<LevelEntry> LoadAll()
    {
        var list = new List<LevelEntry>();
        try
        {
            if (Directory.Exists(LevelsDir))
            {
                foreach (var file in Directory.GetFiles(LevelsDir, "*.json").OrderBy(f => f))
                {
                    try
                    {
                        var def = JsonSerializer.Deserialize<LevelDef>(File.ReadAllText(file), SwarmData.JsonOptions);
                        if (def != null)
                        {
                            def.Waves?.ForEach(w => w.Migrate());
                            list.Add(new LevelEntry(file, def));
                        }
                    }
                    catch
                    {
                        // Broken level file: skip it rather than break the menu.
                    }
                }
            }
        }
        catch
        {
        }

        if (list.Count == 0)
            list.Add(new LevelEntry(Path.Combine(LevelsDir, "01-open-field.json"), new LevelDef { Name = "Open Field" }));
        return list.OrderBy(e => e.Level.Order).ThenBy(e => e.Path).ToList();
    }

    public static LevelEntry CreateNew()
    {
        int n = 1;
        string path;
        do
        {
            path = Path.Combine(LevelsDir, $"custom{n}.json");
            n++;
        } while (File.Exists(path));
        return new LevelEntry(path, new LevelDef
        {
            Name = $"Custom {n - 1}",
            Waves = new List<WaveDef>
            {
                new()
                {
                    Groups =
                    {
                        new WaveGroupDef { Enemies = { new WaveSpawn { Type = "grunt", Count = 3 } } },
                    },
                },
            },
        });
    }

    public static void Save(LevelEntry entry)
    {
        Directory.CreateDirectory(LevelsDir);
        File.WriteAllText(entry.Path,
            JsonSerializer.Serialize(entry.Level, new JsonSerializerOptions { WriteIndented = true }));
    }
}

/// <summary>
/// Data-driven swarm config, loaded from Data/enemies.json so balance can be
/// edited without recompiling (`reload` in the terminal re-reads it live).
/// Waves live inside each level (Data/Levels/*.json).
/// </summary>
public class SwarmData
{
    public Dictionary<string, EnemyTypeDef> Enemies { get; private set; } = new();

    /// <summary>Non-null if the last Load fell back to defaults.</summary>
    public string LoadError { get; private set; }

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static string DataDir =>
        Directory.Exists("Data") ? "Data" : Path.Combine(AppContext.BaseDirectory, "Data");

    public static SwarmData Load()
    {
        var data = new SwarmData();
        try
        {
            data.Enemies = JsonSerializer.Deserialize<Dictionary<string, EnemyTypeDef>>(
                File.ReadAllText(Path.Combine(DataDir, "enemies.json")), JsonOptions) ?? new();
        }
        catch (Exception ex)
        {
            data.LoadError = ex.Message;
        }

        // Fall back to something playable if the file is missing or broken.
        if (data.Enemies.Count == 0)
            data.Enemies["grunt"] = new EnemyTypeDef();

        return data;
    }

    public EnemyTypeDef Type(string id) =>
        Enemies.TryGetValue(id, out var def) ? def : Enemies["grunt"];

    /// <summary>Balance editor: write the (possibly tweaked) enemy defs back.</summary>
    public void SaveEnemies()
    {
        File.WriteAllText(Path.Combine(DataDir, "enemies.json"),
            JsonSerializer.Serialize(Enemies, new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>Parses "RRGGBB" (with optional leading #).</summary>
    public static Color ParseColor(string hex)
    {
        hex = hex?.TrimStart('#');
        if (string.IsNullOrEmpty(hex) || hex.Length < 6 ||
            !int.TryParse(hex[..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v))
            return Color.White;
        return new Color((v >> 16) & 0xFF, (v >> 8) & 0xFF, v & 0xFF);
    }
}
