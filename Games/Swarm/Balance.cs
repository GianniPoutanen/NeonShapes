using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace NeonShapes;

/// <summary>
/// Base parameters of the simulation — the numbers that used to be hardcoded
/// constants. Loaded from Data/balance.json (created on first save), edited
/// live via the `balance` terminal menu, re-read by `reload`.
/// </summary>
public static class Balance
{
    public record Param(string Key, float Default, float Step);

    /// <summary>Every tunable, its shipping default, and its editor step.</summary>
    public static readonly Param[] Schema =
    {
        new("player.damage", 1f, 0.25f),
        new("player.fireRate", 2f, 0.25f),
        new("player.bulletSpeed", 520f, 20f),
        new("player.bulletSize", 5f, 0.5f),
        new("player.bulletLife", 0.6f, 0.05f),
        new("player.spread", 0.16f, 0.01f),
        new("player.moveSpeed", 172f, 5f),
        new("player.maxHp", 20f, 5f),
        new("player.dashSpeed", 950f, 50f),
        new("player.dashCooldown", 0.45f, 0.05f),

        new("base.maxHp", 10f, 5f),
        new("basegun.damage", 2f, 0.5f),
        new("basegun.rate", 1f, 0.1f),
        new("basegun.range", 300f, 20f),

        new("machinegun.damage", 1f, 0.25f),
        new("machinegun.cooldown", 0.25f, 0.05f),
        new("machinegun.range", 260f, 20f),
        new("machinegun.cone", 55f, 5f),

        new("cannon.damage", 6f, 0.5f),
        new("cannon.cooldown", 2.4f, 0.1f),
        new("cannon.speed", 480f, 20f),
        new("cannon.range", 420f, 20f),
        new("cannon.cone", 40f, 5f),

        new("tesla.damage", 1f, 0.25f),
        new("tesla.cooldown", 1.2f, 0.1f),
        new("tesla.chain", 4f, 1f),
        new("tesla.jump", 90f, 5f),
        new("tesla.range", 200f, 20f),

        new("stasis.slow", 0.5f, 0.05f),
        new("stasis.range", 180f, 20f),

        new("pylon.slow", 0.6f, 0.05f),
        new("pylon.range", 200f, 20f),

        new("repulsor.force", 520f, 20f),
        new("repulsor.cooldown", 4f, 0.25f),
        new("repulsor.range", 160f, 20f),

        new("siphon.range", 220f, 20f),

        new("flamer.burn", 3f, 0.5f),
        new("flamer.tick", 1f, 0.25f),
        new("flamer.pan", 2.2f, 0.1f),
        new("flamer.range", 180f, 10f),
        new("flamer.cone", 70f, 5f),

        new("mortar.damage", 4f, 0.5f),
        new("mortar.blast", 70f, 5f),
        new("mortar.cooldown", 3f, 0.25f),
        new("mortar.range", 500f, 20f),

        new("reflector.dps", 1.5f, 0.25f),
        new("reflector.bounces", 2f, 1f),
        new("reflector.range", 400f, 20f),
        new("reflector.cone", 10f, 2f),

        new("wall.half", 40f, 5f),
        new("depot.boost", 0.25f, 0.05f),
        new("depot.range", 240f, 20f),
    };

    private static Dictionary<string, float> _values = new();

    public static float Get(string key) => _values.GetValueOrDefault(key);

    public static float Get(string key, float fallback) =>
        _values.TryGetValue(key, out float v) ? v : fallback;

    public static void Set(string key, float value) => _values[key] = value;

    private static string FilePath => Path.Combine(SwarmData.DataDir, "balance.json");

    public static void Load()
    {
        _values = new Dictionary<string, float>();
        try
        {
            if (File.Exists(FilePath))
                _values = JsonSerializer.Deserialize<Dictionary<string, float>>(
                    File.ReadAllText(FilePath), SwarmData.JsonOptions) ?? new();
        }
        catch
        {
            // Broken file: fall back to schema defaults.
        }
        foreach (var p in Schema)
            _values.TryAdd(p.Key, p.Default);
    }

    public static void Save()
    {
        File.WriteAllText(FilePath,
            JsonSerializer.Serialize(_values.OrderBy(kv => kv.Key)
                    .ToDictionary(kv => kv.Key, kv => kv.Value),
                new JsonSerializerOptions { WriteIndented = true }));
    }
}
