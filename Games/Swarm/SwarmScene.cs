using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace NeonShapes;

/// <summary>
/// Swarm survival incremental, base-defense flavor. Flow: title menu ->
/// level select -> waves of data-driven enemies (Data/*.json) besiege the
/// rainbow base while the player intercepts with mouse-aimed fire. Levels add
/// obstacle squares the enemy boids must path around; the built-in editor
/// (also reached from the title) writes them back to Data/Levels/*.json.
/// </summary>
public class SwarmScene : Scene
{
    private enum SwarmMode { Title, LevelSelect, Playing, Editor }

    private enum WavePhase { Incoming, Running, Cleared }

    /// <summary>Runtime state of one spawn group in the current wave.</summary>
    private class GroupState
    {
        public WaveGroupDef Def;
        public float Delay;          // remaining seconds before this group spawns
        public float? Direction;     // compass degrees chosen for the whole group
        public float SpawnTimer;
        public float Phase;          // random start for the golden-ratio spread
        public int Spawned;          // spawns so far (drives arc coverage)
        public readonly List<string> Queue = new();
    }

    private const int MaxEnemies = 350;
    private const float PlayerSize = 11f;
    private const float BaseSize = 44f;
    private const float SeparationRadius = 26f;
    private const float CameraLead = 0.55f;
    private const float CameraLeadMax = 240f;
    private const float EditorSnap = 20f;

    private static readonly Color PlayerColor = new(60, 255, 80);
    private static readonly Color BulletColor = new(0, 240, 255);
    private static readonly Color ShardColor = new(57, 255, 20);
    private static readonly Color HealColor = new(60, 255, 150);
    private static readonly Color JamColor = new(170, 90, 255);
    private static readonly Color FlameColor = new(255, 140, 30);
    private static readonly Color ShieldColor = new(140, 220, 255);
    private static readonly Color BoundsColor = new(110, 130, 255);
    private static readonly Color DangerColor = new(255, 25, 25);
    private static readonly Color ObstacleColor = new(150, 130, 255);
    private static readonly Color Cyan = new(0, 240, 255);
    private static readonly Color Magenta = new(255, 40, 200);
    private static readonly Color Lime = new(57, 255, 20);
    private static readonly Color Dim = new(170, 180, 220);
    private static readonly Color Faint = new(120, 130, 170);

    private class Enemy
    {
        public Vector2 Pos, Vel;
        public float Hp, MaxHp, Speed, Size;
        public float Hurt;
        public float DamageToBase, ContactDamage;
        public float AttackInterval, AttackCooldown;
        public float SlowFactor = 1f;   // stasis towers write < 1 each frame
        public float KnockbackMult = 1f;
        public float Swerve;
        public float WobblePhase;
        public bool Boss;
        public ShapeKind Kind = ShapeKind.Dart;
        public long Bounty;
        public Color ColorFull, ColorLow;
        public EnemyTypeDef Def;   // ability fields (shield/heal/explode/jam) read from here
        public string TypeId = "?";   // enemies.json key (Threat Analysis tallies)
        public bool Elite;         // 3x stats, gold spinning frame
        public bool Shiny;         // Gilded Ones: sparkles, drops multiplied loot
        public float PulseTimer;   // heal/jam pulse countdown
        public float ShieldHp;     // remaining shield durability (see ShieldActive)
        public float ShieldMax;    // per-enemy shield capacity (elites get 4x)
        public float ShieldDown;   // seconds since the shield broke (reboot timer)
        public float BurnTime;     // flamethrower ignition: seconds of burn left
        public float BurnTick;     // accumulator toward the next 1s burn tick
        public bool WasSlowed;     // slowed last frame (Brittle Cold vulnerability)
        public float ChillTime;    // Cryo Rounds: brief slow after turret hits
        public float FrozenTime;   // Flash Freeze: dead stop while > 0
        public float UtilityDisabled;   // Overload Protocol: heal/jam offline
        public float SummonTimer;  // Broodmother-style summon countdown
        public float ShotTimer;    // ranged-attack countdown
        public float NextSplitHp;  // Colossus: hp threshold for the next split
        public float SplitStep;    // damage per split (elite-scaled)
        public float OrigSize;     // pre-shrink size for splitters
    }

    /// <summary>Where a shield faces: spinning bosses sweep it around; everyone
    /// else guards toward the base.</summary>
    private float ShieldFacing(Enemy e)
    {
        if (e.Def is { ShieldSpin: not 0f })
            return e.WobblePhase + _runTime * MathHelper.ToRadians(e.Def.ShieldSpin);
        Vector2 toBase = _basePos - e.Pos;
        return MathF.Atan2(toBase.Y, toBase.X);
    }

    /// <summary>Chill slow factor: matches the pylon's, Deep Chill included.</summary>
    private float ChillSlow => MathF.Max(0.15f, Balance.Get("pylon.slow") - TowerStat("pylonSlow"));

    /// <summary>Soul Splinters: loose seekers that wander before locking on.</summary>
    private void SpawnSplinters(Vector2 pos)
    {
        int count = 1 + (int)Skills.Stat(_save, "splinterCount");
        float dmg = (1f + Skills.Stat(_save, "splinterDamage")) * Skills.GlobalDamageMult(_save);
        for (int i = 0; i < count; i++)
        {
            float a = (float)_rng.NextDouble() * MathHelper.TwoPi;
            _bullets.Add(new Bullet
            {
                Pos = pos,
                Vel = new Vector2(MathF.Cos(a), MathF.Sin(a)) * 260f,
                Life = 1.4f,
                Damage = dmg,
                Size = 3f,
                HitsLeft = 1,
                PlayerOwned = true,
                Splinter = true,
                WanderTime = 0.3f + (float)_rng.NextDouble() * 0.25f,
            });
        }
    }

    /// <summary>Detonating Crits: an AoE blast at the crit's impact point,
    /// dealing a fraction of the crit hit to everything nearby.</summary>
    private void CritExplosion(Vector2 pos, float critDamage)
    {
        float radius = 70f + Skills.Stat(_save, "critBoomRadius");
        float boom = critDamage * (0.5f + Skills.Stat(_save, "critBoomDmg"));
        foreach (var o in _enemies)
        {
            Vector2 away = o.Pos - pos;
            float d = away.Length();
            if (d >= radius + o.Size)
                continue;
            o.Hp -= boom * VulnBonus(o) * GuardMult(o);
            o.Hurt = 0.15f;
            if (d > 0.01f)
                o.Vel += away / d * 180f * o.KnockbackMult;
        }
        _rings.Add(new Ring
        {
            Pos = pos, Duration = 0.25f, FromSize = 10f, ToSize = radius,
            Color = new Color(255, 230, 80),
        });
    }

    /// <summary>Crit side-effects: Adrenal Crits haste stack + Detonating Crits.</summary>
    private void OnPlayerCrit(Vector2 pos, float critDamage)
    {
        if (Skills.Stat(_save, "critHaste") > 0f)
            _critHaste.Add(_runTime + 4f);
        if (Skills.Stat(_save, "critBoom") > 0f)
            CritExplosion(pos, critDamage);
    }

    /// <summary>Roll the on-hit splinter proc (never from splinters themselves).</summary>
    private void TrySplinterProc(Vector2 pos)
    {
        float chance = Skills.Stat(_save, "splinterChance");
        if (PrdRoll("splinter", chance))
            SpawnSplinters(pos);
    }

    /// <summary>Pack guard: damage multiplier while a same-type ally lives.</summary>
    private float GuardMult(Enemy e)
    {
        float g = e.Def?.PackGuard ?? 0f;
        if (g <= 0f)
            return 1f;
        foreach (var o in _enemies)
            if (o != e && o.TypeId == e.TypeId && o.Hp > 0f)
                return g;
        return 1f;
    }

    /// <summary>Cannon loadout: critical shells shatter into a ring of
    /// shrapnel at the point of impact. The struck enemy is exempt — the
    /// fragments spray outward past it.</summary>
    private void CritShrapnel(Bullet b, Enemy victim)
    {
        for (int i = 0; i < 6; i++)
        {
            float a = MathHelper.TwoPi * i / 6f + (float)_rng.NextDouble() * 0.6f;
            Vector2 dir = new(MathF.Cos(a), MathF.Sin(a));
            var frag = new Bullet
            {
                Pos = b.Pos,
                Vel = dir * 380f,
                Life = 0.3f,
                Damage = b.Damage * 0.25f,
                Size = 4f,
                HitsLeft = 1,
                PlayerOwned = true,
            };
            frag.HitEnemies.Add(victim);
            _bullets.Add(frag);
        }
    }

    /// <summary>Shredder loadout: a critical bolt splits into two that carry
    /// on along diverging paths, skipping the enemy just struck.</summary>
    private void ForkBolt(Bullet b, Enemy victim)
    {
        float baseA = MathF.Atan2(b.Vel.Y, b.Vel.X);
        float speed = b.Vel.Length();
        for (int s = -1; s <= 1; s += 2)
        {
            Vector2 dir = new(MathF.Cos(baseA + s * 0.32f), MathF.Sin(baseA + s * 0.32f));
            var bolt = new Bullet
            {
                Pos = b.Pos,
                Vel = dir * speed,
                Life = 0.35f,
                Damage = b.Damage * 0.6f,
                Size = b.Size,
                HitsLeft = 1,
                PlayerOwned = true,
            };
            bolt.HitEnemies.Add(victim);
            _bullets.Add(bolt);
        }
    }

    /// <summary>Arc Blade loadout: a critical swing hurls a crescent of energy
    /// that flies onward, cutting through a few enemies.</summary>
    private void LaunchSlashWave(float angle, float damage)
    {
        Vector2 dir = new(MathF.Cos(angle), MathF.Sin(angle));
        _bullets.Add(new Bullet
        {
            Pos = _playerPos + dir * 30f,
            Vel = dir * 540f,
            Life = 0.4f,
            Damage = damage,
            Size = 15f,
            HitsLeft = 4,
            PlayerOwned = true,
        });
        SpawnSparks(_playerPos + dir * 30f, dir, new Color(255, 230, 80));
    }

    // Beam Laser surge state: overcharge seconds left, and the roll window.
    private float _laserSurge;
    private float _laserCritTimer;

    /// <summary>Dota-style pseudo-random distribution: the chance starts low
    /// and climbs with every miss, resetting on a hit. Same long-run average
    /// as a flat roll, but droughts and floods mostly vanish.</summary>
    private static class Prd
    {
        private static readonly Dictionary<int, float> Cache = new();

        public static float C(float p)
        {
            int key = (int)MathF.Round(p * 10000f);
            if (Cache.TryGetValue(key, out float cached))
                return cached;
            float lo = 0f, hi = p, c = p;
            for (int i = 0; i < 30; i++)
            {
                c = (lo + hi) / 2f;
                if (EffectiveP(c) > p) hi = c;
                else lo = c;
            }
            Cache[key] = c;
            return c;
        }

        private static float EffectiveP(float c)
        {
            float probSoFar = 0f, expected = 0f;
            int maxN = (int)MathF.Ceiling(1f / c);
            for (int n = 1; n <= maxN && probSoFar < 0.99999f; n++)
            {
                float pk = MathF.Min(1f, n * c) * (1f - probSoFar);
                probSoFar += pk;
                expected += n * pk;
            }
            return 1f / MathF.Max(expected, 0.0001f);
        }
    }

    // One miss-counter per proc family; all users of a channel share the pity.
    private readonly Dictionary<string, int> _prd = new();

    private bool PrdRoll(string channel, float p)
    {
        if (p <= 0.001f)
            return p > 0f && _rng.NextDouble() < p;   // too rare for PRD math
        if (p >= 1f)
            return true;
        int n = _prd.GetValueOrDefault(channel) + 1;
        if (_rng.NextDouble() < Prd.C(p) * n)
        {
            _prd[channel] = 0;
            return true;
        }
        _prd[channel] = n;
        return false;
    }

    /// <summary>The frontal shield still stands: it has an arc and either
    /// unbreakable durability (0) or hit points left.</summary>
    private static bool ShieldActive(Enemy e) =>
        e.Def is { ShieldArc: > 0f } && (e.ShieldMax <= 0f || e.ShieldHp > 0f);

    private static ShapeKind EnemyKindOf(string shape) => shape?.ToLowerInvariant() switch
    {
        "square" => ShapeKind.Square,
        "circle" => ShapeKind.Circle,
        "triangle" => ShapeKind.Triangle,
        "hexagon" => ShapeKind.Hexagon,
        "pentagon" => ShapeKind.Pentagon,
        _ => ShapeKind.Dart,
    };

    private record TowerDef(string Id, string Name, string Desc, string UnlockKey,
        Color Color, float Range, float ConeDegrees);

    // The unlock key's skill stat is the BUILD CAP for that tower type;
    // placing is free. Every tower has palette templates (unlock + upgrades)
    // in the skill tree editor.
    private static readonly TowerDef[] TowerDefs =
    {
        new("machinegun", "Machine Gun", "rapid fire turret", "towerMachinegun",
            new Color(200, 220, 255), 260f, 55f),
        new("cannon", "Cannon", "slow piercing shells", "towerCannon",
            new Color(255, 180, 90), 420f, 40f),
        new("flamer", "Flamethrower", "panning jet ignites enemies", "towerFlamer",
            new Color(255, 140, 30), 180f, 70f),
        new("mortar", "Mortar", "lobs shells over walls", "towerMortar",
            new Color(160, 210, 90), 500f, 0f),
        new("reflector", "Reflector", "wall-bouncing beam", "towerReflector",
            new Color(255, 70, 120), 400f, 10f),
        new("tesla", "Tesla Coil", "chain lightning", "towerTesla",
            new Color(170, 90, 255), 200f, 0f),
        new("stasis", "Stasis Field", "slows enemies", "towerStasis",
            new Color(80, 160, 255), 180f, 0f),
        new("repulsor", "Repulsor", "knockback pulses", "towerRepulsor",
            new Color(255, 170, 60), 160f, 0f),
        new("siphon", "Shard Siphon", "collects shards", "towerSiphon",
            new Color(57, 255, 20), 220f, 0f),
        new("wall", "Barricade", "blocks enemy paths", "towerWall",
            new Color(150, 130, 255), 0f, 0f),
        new("pylon", "Cryo Pylon", "field slow aura", "towerPylon",
            new Color(120, 200, 255), 200f, 0f),
        new("depot", "Ammo Depot", "turrets nearby fire faster", "towerDepot",
            new Color(255, 210, 110), 240f, 0f),
    };

    /// <summary>Ammo Depot aura: 1.25x fire rate for turrets inside a depot's
    /// radius (jammed depots grant nothing).</summary>
    private float DepotBoost(Tower t)
    {
        foreach (var d in _towers)
        {
            if (d.Def.Id != "depot" || d == t || d.JamTime > 0f)
                continue;
            float r = EffectiveRange(d.Def);
            if (Vector2.DistanceSquared(d.Pos, t.Pos) < r * r)
                return 1f + Balance.Get("depot.boost");
        }
        return 1f;
    }

    private int TowerCap(TowerDef def) =>
        (int)TowerStat(def.UnlockKey) +
        (_debugTowers && def.Id == "machinegun" ? 2 : 0);

    private int TowerPlaced(TowerDef def) => _towers.Count(t => t.Def == def);

    /// <summary>Aim-cone width in degrees: balance.json base plus arc upgrades.</summary>
    private float EffectiveCone(TowerDef def) =>
        Balance.Get(def.Id + ".cone", def.ConeDegrees) + def.Id switch
        {
            "machinegun" => TowerStat("mgArc"),
            "cannon" => TowerStat("cannonArc"),
            "flamer" => TowerStat("flameArc"),
            _ => 0f,
        };

    private float EffectiveRange(TowerDef def) =>
        Balance.Get(def.Id + ".range", def.Range) * (1f + def.Id switch
        {
            "machinegun" => TowerStat("mgRangeMult"),
            "cannon" => TowerStat("cannonRangeMult"),
            "tesla" => TowerStat("teslaRangeMult"),
            "stasis" => TowerStat("stasisRangeMult"),
            "repulsor" => TowerStat("repulsorRangeMult"),
            "siphon" => TowerStat("siphonRangeMult"),
            "pylon" => TowerStat("pylonRangeMult"),
            "flamer" => TowerStat("flameRangeMult"),
            "mortar" => TowerStat("mortarRangeMult"),
            "reflector" => TowerStat("beamRangeMult"),
            _ => 0f,
        });

    private class Tower
    {
        public TowerDef Def;
        public Vector2 Pos;
        public float Facing;      // radians; sentry only
        public float Cooldown;
        public float Anim;
        public float JamTime;     // jammer pulses: offline while > 0
        public float WallHalf;    // barricades: half-extent frozen at placement
    }

    private class Bolt
    {
        public Vector2 A, B;
        public float Age;
        public Color Color = new(170, 90, 255);
    }

    /// <summary>A mortar shell in flight: flies OVER walls and enemies, then
    /// detonates at its target point.</summary>
    private class MortarShell
    {
        public Vector2 From, To;
        public float T;          // 0..1 flight progress
        public float Duration;
        public float Power = 1f; // cascade generations halve this
    }

    private class Bullet
    {
        public Vector2 Pos, Vel;
        public float Life, Damage, Size;
        public int HitsLeft;
        public int Bounces;          // ricochet charges left
        public bool PlayerOwned;     // shooting-modifier perks apply only to these
        public bool ShieldPierce;    // punches through warden shields at half damage
        public bool Grenade;         // detonates on impact or at end of flight
        public bool ExplodeFinal;    // Bursting Shells: cannon blast on final impact
        public bool Splinter;        // Soul Splinters: wanders, then seeks
        public float WanderTime;     // splinter aimless phase before locking on
        public bool WallImmune = true;   // until it first exits walls (turret muzzles)
        public List<Enemy> HitEnemies = new();
    }

    private class Swing
    {
        public Vector2 Pos;
        public float Facing, Age, Range, Half;
    }

    private class Shard
    {
        public Vector2 Pos, Vel;
        public float Life;
        public long Value;
        public bool Homing;   // once true, it flies to the player until collected
    }

    private class Ring
    {
        public Vector2 Pos;
        public float Age, Duration, FromSize, ToSize;
        public Color Color;
    }

    /// <summary>Line-segment particle: hit sparks and shatter fragments.</summary>
    private class Fx
    {
        public Vector2 Pos, Vel;
        public float Angle, Spin, HalfLen, Age, Life;
        public Color Color;
    }

    private readonly SwarmSave _save;
    private readonly SkillTreeMenu _menu;
    private readonly SkillTreeMenu _ascMenu;   // ascension tree, essence currency
    private readonly CardEditor _cardEditor = new();
    private readonly BalanceEditor _balanceEditor = new();
    private readonly Random _rng = new();
    private SwarmData _data;

    private readonly List<Enemy> _enemies = new();
    private readonly List<Bullet> _bullets = new();
    private readonly List<Shard> _shards = new();
    private readonly List<Ring> _rings = new();
    private readonly List<Fx> _fx = new();
    private readonly List<Vector4> _ripples = new();   // xy pos, z age, w strength
    private readonly List<(Vector2 Pos, float Age)> _ghosts = new();
    private readonly List<Vector2> _posHistory = new();
    private float _wallSurge;
    private float _hitStop;
    private float _dashCooldown, _dashTime, _ghostTimer;
    private Vector2 _dashDir;

    private SwarmMode _mode = SwarmMode.Title;
    private int _menuIndex;
    private int _levelIndex;
    private bool _selectForEditor;
    private List<LevelEntry> _levels = new();
    private Vector2 _menuMouse;

    private LevelDef _level;
    private List<ObstacleDef> _obstacles = new();
    private readonly List<Vector2[]> _wallPolys = new();   // collision geometry
    private List<WaveDef> _activeWaves;

    private enum EditorTool { Square, Circle, Triangle, Hexagon, Vertex, Spawn }

    private LevelEntry _editEntry;
    private Vector2 _editorCamera;
    private float _editHalf = 40f;
    private EditorTool _tool = EditorTool.Square;
    private bool _mirrorX;   // duplicate edits across the vertical axis (flip x)
    private bool _mirrorY;   // duplicate edits across the horizontal axis (flip y)
    private readonly List<Vector2> _pendingVerts = new();
    private bool _waveEditOpen;
    private int _waveSel;
    private int _groupSel;
    private int _waveRow;
    private int _dialDrag = -1;          // direction index being dragged on the dial
    private bool _dialClickedExisting;
    private bool _dialDragMoved;
    private float _waveRepeatTimer;      // arrow-key hold time for auto-repeat
    private float _waveRepeatAccum;
    private bool _editorDragging;
    private Vector2 _editorDragMouse, _editorDragCam;
    private string _editorFlash = "";
    private float _editorFlashTime;

    private Vector2 _basePos;
    private float _baseHp;
    private Vector2 _playerPos;
    private Vector2 _cameraPos;
    private float _hp;
    private float _runTime;
    private int _kills;
    private long _runShards;
    private bool _dead;
    private string _deathReason = "";
    private float _fireCooldown;
    private float _iFrames;
    private bool _aimTest;
    private bool _autoFire;
    private bool _debugTowers;   // harness: fake machine gun cap, no save writes
    private float _lastDrawTime;

    private int _waveIndex;
    private WaveDef _wave;
    private WavePhase _phase;
    private bool _levelComplete;      // final authored wave cleared this run
    private bool _coreAwarded;        // whether this completion earned a core
    private readonly List<GroupState> _groups = new();

    // The next wave, pre-rolled during the intermission so the preview
    // (directions + counts) matches exactly what will spawn.
    private int _nextIndex = -1;
    private WaveDef _nextWave;
    private List<GroupState> _nextPlan;

    private readonly List<Tower> _towers = new();
    private readonly List<Bolt> _bolts = new();
    private bool _buildMode;          // paused planning mode: pan + place towers
    private Vector2 _buildCamera;
    private bool _buildDragging;
    private Vector2 _buildDragMouse, _buildDragCam;
    private TowerDef _placing;        // tower selected in the build bar
    private bool _aimingFacing;       // cone towers: second click places the aim marker
    private Tower _aimingTower;       // placed tower whose aim marker is being adjusted
    private Vector2 _pendingPos;
    private Vector2 _placeGhostPos;
    private string _towerFlash = "";
    private float _towerFlashTime;

    // Pre-wave choose-3 draft (unlocked by the Adaptation skill).
    private readonly Dictionary<string, float> _runPerks = new();
    private readonly Dictionary<string, int> _runPerkCounts = new();   // times each card was taken this run
    private readonly List<PerkDef> _draftOptions = new();
    private bool _draftOpen;
    private bool _draftIsLoadout;   // start-of-level weapon pick, not a wave draft
    private int _draftSel;
    private int _draftRerolls;

    // Weapon loadouts: laser beams rebuilt every frame, melee swing fx.
    private readonly List<(Vector2 A, Vector2 B)> _laserBeams = new();
    private readonly List<Swing> _swings = new();

    // Tower projectiles/beams: mortar shells in flight, reflector beam paths.
    private readonly List<MortarShell> _mortars = new();
    private readonly List<(Vector2 A, Vector2 B)> _beamSegs = new();

    // Hostile fire from ranged bosses (Anthem).
    private readonly List<Bullet> _enemyShots = new();

    // Escape mid-run: pause menu (resume / trees / quit to menu).
    private bool _paused;

    private Vector2 _playerVel;   // smoothed movement velocity
    private bool _suppressFire;   // swallow the click that started the run
    private float _dashCooldownMax = 0.45f;   // for the recharge glow readout

    // Ascension mechanics with run state.
    private float _baseGunCooldown;                  // Awakened Core
    private readonly List<float> _momentum = new();  // stack expiry times
    private readonly List<float> _critHaste = new(); // Adrenal Crits stacks
    private float _lastFireTime = -10f;              // Quick Feet sprint check
    private bool _echoUsed;                          // Echo Draft: first pick doubled
    private int _pendingFreePicks;                   // Opening Gambit picks queued
    private bool _burnArmed;                         // Controlled Burn confirm step
    private string _selectFlash = "";
    private float _selectFlashTime;

    // Level select manager mode (F2): rename, reorder, and bonus rewards.
    private bool _levelManage;
    private bool _lvRenaming;
    private string _lvRenameBuffer = "";

    // Terminal `cards`: add/remove card effects on the current run for testing.
    private bool _cardTestOpen;
    private int _cardTestSel;
    private int _cardTestScroll;

    /// <summary>Field radius of whatever level is relevant to the current mode.</summary>
    private float ArenaRadius => _mode switch
    {
        SwarmMode.Editor when _editEntry != null => _editEntry.Level.ArenaRadius,
        SwarmMode.LevelSelect when _levelIndex < _levels.Count => _levels[_levelIndex].Level.ArenaRadius,
        _ => _level?.ArenaRadius ?? 1040f,
    };

    public override Vector2 CameraCenter => _mode switch
    {
        SwarmMode.Playing => _buildMode ? _buildCamera : _cameraPos,
        SwarmMode.Editor => _editorCamera,
        _ => _basePos,
    };

    public SwarmScene(SceneContext ctx) : base(ctx)
    {
        _save = SwarmSave.Load();
        _data = SwarmData.Load();
        Balance.Load();
        Skills.Load();
        Perks.Load();
        Skills.EnsureFreeUnlocks(_save);
        // One-time migration: seed lifetime shards from existing progress so
        // saves from before ascension don't start at zero essence.
        if (_save.TotalShardsEarned == 0 && (_save.Shards > 0 || _save.Upgrades.Count > 0))
        {
            long spent = 0;
            foreach (var node in Skills.Main.All)
                for (int lv = 0; lv < _save.Level(node.Id); lv++)
                    spent += Skills.Cost(node, lv);
            _save.TotalShardsEarned = _save.Shards + spent;
        }
        // Migration to burn-time essence: grandfather what the old live formula
        // had already granted so existing balances don't change.
        if (_save.EssenceBanked == 0 && _save.ShardsConverted == 0 &&
            (_save.TotalShardsEarned > 0 || _save.EssenceSpent > 0 || _save.BonusEssence > 0))
        {
            _save.EssenceBanked = (_save.TotalShardsEarned + 50) / 100;
            _save.ShardsConverted = _save.TotalShardsEarned;
        }

        _menu = new SkillTreeMenu(_save);
        _ascMenu = new SkillTreeMenu(_save, ascension: true);
        _basePos = new Vector2(Ctx.Width / 2f, Ctx.Height / 2f);
        _editorCamera = _basePos;
        if (_data.LoadError != null)
            ctx.Console.Print($"swarm data fell back to defaults: {_data.LoadError}", new Color(255, 90, 130));
        if (Skills.LoadError != null)
            ctx.Console.Print($"skills fell back to defaults: {Skills.LoadError}", new Color(255, 90, 130));
    }

    public override void Exit() => _save.Save();

    public void GiveShards(long amount)
    {
        // Cheat shards count toward lifetime totals so essence is testable too.
        _save.Shards += amount;
        _save.TotalShardsEarned += amount;
        _save.Save();
    }

    /// <summary>Terminal `wipe confirm`: reset ALL progress — shards, cores,
    /// both trees, essence, lives, stats — and return to the title screen.</summary>
    public void WipeSave()
    {
        _save.Wipe();
        Skills.EnsureFreeUnlocks(_save);
        _save.Save();
        _menu.IsOpen = false;
        _ascMenu.IsOpen = false;
        _cardTestOpen = false;
        _mode = SwarmMode.Title;
    }

    /// <summary>Debug: reset the skill tree and refund every shard spent on it.</summary>
    public long RespecTree()
    {
        long refund = 0;
        foreach (var node in Skills.All)
        {
            int level = _save.Level(node.Id);
            for (int lv = 0; lv < level; lv++)
                refund += Skills.Cost(node, lv);
        }
        _save.Upgrades.Clear();
        _save.Shards += refund;
        Skills.EnsureFreeUnlocks(_save);
        _save.Save();
        return refund;
    }

    public void OpenUpgrades() => _menu.IsOpen = true;

    /// <summary>Terminal `asc`: open the ascension tree (post-first-ascension).</summary>
    public bool OpenAscension()
    {
        if (_save.Ascensions == 0)
            return false;
        if (_mode != SwarmMode.Playing)
            StartLevel(0);
        _ascMenu.IsOpen = true;
        return true;
    }

    /// <summary>Terminal `treeedit`: open the skill tree in upgrade-editor mode.</summary>
    public void OpenTreeEditor()
    {
        if (_mode != SwarmMode.Playing)
            StartLevel(0);
        _menu.DebugEnterEdit();
    }

    /// <summary>Terminal `ascedit`: open the ascension tree editor.</summary>
    public void OpenAscEditor()
    {
        if (_mode != SwarmMode.Playing)
            StartLevel(0);
        _ascMenu.DebugEnterEdit();
    }

    /// <summary>Terminal `cardedit`: open the choose-3 card editor.</summary>
    public void OpenCardEditor()
    {
        if (_mode != SwarmMode.Playing)
            StartLevel(0);
        _cardEditor.IsOpen = true;
    }

    /// <summary>Terminal `balance`: open the live base-parameter editor.</summary>
    public void OpenBalanceEditor()
    {
        if (_mode != SwarmMode.Playing)
            StartLevel(0);
        _balanceEditor.Open(_data);
    }

    /// <summary>Terminal `cards`: open the card tester (add/remove run effects).</summary>
    public void OpenCardTester()
    {
        if (_mode != SwarmMode.Playing)
            StartLevel(0);
        _cardTestOpen = true;
        _cardTestSel = 0;
        _cardTestScroll = 0;
    }

    public void EnableAutoFire() => _autoFire = true;

    public void ReloadData()
    {
        _data = SwarmData.Load();
        Balance.Load();
        Skills.Load();
        Perks.Load();
        Skills.EnsureFreeUnlocks(_save);
        if (_data.LoadError != null)
            Ctx.Console.Print($"swarm data fell back to defaults: {_data.LoadError}", new Color(255, 90, 130));
        if (Skills.LoadError != null)
            Ctx.Console.Print($"skills fell back to defaults: {Skills.LoadError}", new Color(255, 90, 130));
        if (_mode == SwarmMode.Playing && _waveIndex >= 0)
            _wave = GetWave(_waveIndex);
    }

    /// <summary>Harness/cheats: start playing the given level index (0-based).</summary>
    public void StartLevel(int index)
    {
        RefreshLevels();
        var entry = _levels[Math.Clamp(index, 0, _levels.Count - 1)];
        StartRun(entry.Level);
    }

    /// <summary>Harness: open the editor on the given level index (0-based).</summary>
    public void OpenEditorOnLevel(int index)
    {
        RefreshLevels();
        OpenEditor(_levels[Math.Clamp(index, 0, _levels.Count - 1)]);
    }

    /// <summary>Harness: open the editor's wave panel.</summary>
    public void OpenWaveEditor()
    {
        if (_mode == SwarmMode.Editor)
            _waveEditOpen = true;
    }

    /// <summary>Harness: place one of each tower.</summary>
    public void DebugTowers()
    {
        if (_mode != SwarmMode.Playing)
            StartLevel(0);
        _draftOpen = false;
        _towers.Add(new Tower { Def = TowerById("machinegun"), Pos = _basePos + new Vector2(-170, -70) });
        _towers.Add(new Tower { Def = TowerById("flamer"), Pos = _basePos + new Vector2(0, 190), Facing = MathHelper.PiOver2 });
        _towers.Add(new Tower { Def = TowerById("mortar"), Pos = _basePos + new Vector2(-260, 40) });
        _towers.Add(new Tower { Def = TowerById("reflector"), Pos = _basePos + new Vector2(260, 40), Facing = 0.6f });
        _towers.Add(new Tower { Def = TowerById("tesla"), Pos = _basePos + new Vector2(170, -70) });
        _towers.Add(new Tower { Def = TowerById("stasis"), Pos = _basePos + new Vector2(0, -190) });
        _towers.Add(new Tower { Def = TowerById("repulsor"), Pos = _basePos + new Vector2(-170, 130) });
        _towers.Add(new Tower { Def = TowerById("siphon"), Pos = _basePos + new Vector2(170, 130) });
    }

    /// <summary>Harness: force the choose-3 draft open.</summary>
    /// <summary>Harness: open a draft. An optional rarity fills the hand with
    /// cards of that tier, for eyeballing the rarity border designs.</summary>
    public void DebugDraft(string rarity = null)
    {
        if (_mode != SwarmMode.Playing)
            StartLevel(0);
        OpenDraft();
        if (string.IsNullOrEmpty(rarity))
            return;
        var pool = Perks.All.Where(p => p.Enabled && p.Rarity == rarity).Take(3).ToList();
        if (pool.Count == 0)
            return;
        _draftOptions.Clear();
        _draftOptions.AddRange(pool);
    }

    /// <summary>Harness: enter build mode with a fake machine gun cap; nothing
    /// touches the save.</summary>
    public void DebugBuild()
    {
        if (_mode != SwarmMode.Playing)
            StartLevel(0);
        _debugTowers = true;
        _buildMode = true;
        _buildCamera = _cameraPos;
    }

    /// <summary>Harness `--weapon cannon|laser|grenade|melee`: apply a weapon
    /// loadout card directly, skipping the Arsenal unlock.</summary>
    public void DebugWeapon(string name)
    {
        if (_mode != SwarmMode.Playing)
            StartLevel(0);
        var perk = Perks.All.FirstOrDefault(p => p.Id == "weapon_" + name);
        if (perk != null)
        {
            ApplyPerk(perk);
            _draftOpen = false;
            _draftIsLoadout = false;
        }
    }

    /// <summary>Terminal `spawn`: drop test enemies of a type around the base;
    /// pass "elite" as the last argument for the 3x variant.</summary>
    public string DebugSpawn(string type, int count, bool elite = false)
    {
        if (_mode != SwarmMode.Playing)
            StartLevel(0);
        if (!_data.Enemies.ContainsKey(type))
            return $"unknown enemy '{type}' - have: {string.Join(", ", _data.Enemies.Keys)}";
        var def = _data.Type(type);
        for (int i = 0; i < count; i++)
        {
            float a = (float)_rng.NextDouble() * MathHelper.TwoPi;
            float dist = 260f + (float)_rng.NextDouble() * 120f;
            _enemies.Add(MakeEnemy(def, _basePos + new Vector2(MathF.Cos(a), MathF.Sin(a)) * dist,
                typeId: type, elite: elite));
        }
        return $"spawned {count} {(elite ? "ELITE " : "")}{type}";
    }

    public void JumpToWave(int index)
    {
        if (_mode != SwarmMode.Playing)
            StartLevel(0);
        _enemies.Clear();
        _bullets.Clear();
        BeginWave(Math.Max(0, index));
    }

    public void StartAimTest()
    {
        if (_mode != SwarmMode.Playing)
            StartLevel(0);
        _aimTest = true;
        _draftOpen = false;
        _enemies.Clear();
        _bullets.Clear();
        var def = _data.Type("grunt");
        for (int i = 0; i < 12; i++)
        {
            float a = i / 12f * MathHelper.TwoPi;
            _enemies.Add(MakeEnemy(def, _basePos + new Vector2(MathF.Cos(a), MathF.Sin(a)) * 260f,
                speedOverride: 0f, typeId: "grunt"));
        }
    }

    public override bool OnEscape()
    {
        switch (_mode)
        {
            case SwarmMode.Playing:
                if (_balanceEditor.IsOpen)
                {
                    _balanceEditor.IsOpen = false;
                    return true;
                }
                if (_cardTestOpen)
                {
                    _cardTestOpen = false;
                    return true;
                }
                if (_cardEditor.IsOpen)
                {
                    if (!_cardEditor.ConsumeEscape())   // cancel a rename first
                        _cardEditor.IsOpen = false;
                    return true;
                }
                if (_draftOpen)
                {
                    _draftOpen = false;   // skip this draft (loadout skip = default gun)
                    _draftIsLoadout = false;
                    return true;
                }
                if (_buildMode)
                {
                    if (_aimingTower != null)
                        _aimingTower = null;        // cancel the re-aim
                    else if (_aimingFacing)
                        _aimingFacing = false;      // back out of the marker stage
                    else if (_placing != null)
                        _placing = null;            // deselect the tower
                    else
                    {
                        _buildMode = false;         // leave build mode
                        _cameraPos = _buildCamera;  // glide back, don't snap
                    }
                    return true;
                }
                if (_ascMenu.IsOpen)
                {
                    if (!_ascMenu.ConsumeEscape() && _ascMenu.TryClose())
                        _ascMenu.IsOpen = false;
                    return true;
                }
                if (_menu.IsOpen)
                {
                    if (!_menu.ConsumeEscape())
                        _menu.IsOpen = false;
                    return true;
                }
                if (_dead)
                {
                    if (_ascensionPending)
                        return true;   // no escaping the burn: ASCEND is the only door
                    _save.Save();
                    _mode = SwarmMode.Title;
                    return true;
                }
                // Mid-run escape toggles the pause menu instead of bailing out.
                _paused = !_paused;
                if (_paused)
                    _save.Save();
                return true;
            case SwarmMode.LevelSelect:
                if (_ascMenu.IsOpen)
                {
                    if (!_ascMenu.ConsumeEscape() && _ascMenu.TryClose())
                        _ascMenu.IsOpen = false;
                    return true;
                }
                if (_menu.IsOpen)
                {
                    if (!_menu.ConsumeEscape())
                        _menu.IsOpen = false;
                    return true;
                }
                if (_lvRenaming)
                {
                    _lvRenaming = false;   // cancel the rename first
                    return true;
                }
                if (_levelManage)
                {
                    _levelManage = false;  // then leave manager mode
                    return true;
                }
                _mode = SwarmMode.Title;
                return true;
            case SwarmMode.Editor:
                if (_waveEditOpen)
                {
                    _waveEditOpen = false;   // close the wave panel first
                    return true;
                }
                if (_pendingVerts.Count > 0)
                {
                    _pendingVerts.Clear();   // then cancel the in-progress polygon
                    return true;
                }
                _mode = SwarmMode.Title;
                return true;
            default:
                return true;   // title: stay put (quit via the window or `quit`)
        }
    }

    private void RefreshLevels() => _levels = LevelStore.LoadAll();

    private void OpenEditor(LevelEntry entry)
    {
        _editEntry = entry;
        _editorCamera = _basePos;
        _editorFlash = "";
        _pendingVerts.Clear();
        _waveEditOpen = false;
        _waveSel = 0;
        _waveRow = 0;
        _mode = SwarmMode.Editor;
    }

    private void StartRun(LevelDef level = null)
    {
        _level = level ?? _level ?? new LevelDef { Name = "Open Field" };
        _obstacles = _level.Obstacles ?? new List<ObstacleDef>();
        _activeWaves = _level.Waves is { Count: > 0 }
            ? _level.Waves
            : new List<WaveDef> { DefaultWave() };

        _enemies.Clear();
        _bullets.Clear();
        _shards.Clear();
        _rings.Clear();
        _towers.Clear();
        BuildWallPolys();   // after the tower wipe so old barricades don't linger

        // Blueprints: rebuild the saved layout, walls first so turrets can
        // mount on them; anything over the current caps or invalid is skipped.
        if (Skills.Stat(_save, "blueprints") > 0f &&
            _save.Blueprints.TryGetValue(_level.Name, out var layout))
        {
            int built = 0;
            foreach (var bp in layout.OrderByDescending(b => b.Id == "wall"))
            {
                var def = TowerDefs.FirstOrDefault(d => d.Id == bp.Id);
                if (def == null || TowerPlaced(def) >= TowerCap(def))
                    continue;
                Vector2 pos = _basePos + new Vector2(bp.X, bp.Y);
                if (!TowerPlacementValid(def, pos))
                    continue;
                _towers.Add(new Tower
                {
                    Def = def, Pos = pos, Facing = bp.Facing,
                    WallHalf = def.Id == "wall" ? MathF.Max(20f, bp.WallHalf) : 0f,
                });
                if (def.Id == "wall")
                    BuildWallPolys();
                built++;
            }
            if (built > 0)
                TowerFlash($"blueprints deployed: {built} structures rebuilt");
        }
        _bolts.Clear();
        _fx.Clear();
        _laserBeams.Clear();
        _swings.Clear();
        _mortars.Clear();
        _beamSegs.Clear();
        _enemyShots.Clear();
        _ripples.Clear();
        _ghosts.Clear();
        _posHistory.Clear();
        _wallSurge = 0f;
        _hitStop = 0f;
        _dashCooldown = 0f;
        _dashTime = 0f;
        _runPerks.Clear();
        _runPerkCounts.Clear();
        _momentum.Clear();
        _critHaste.Clear();
        _prd.Clear();
        _laserSurge = 0f;
        _laserCritTimer = 0f;
        _lastFireTime = -10f;
        _baseGunCooldown = 0f;
        _echoUsed = false;
        _draftOpen = false;
        _draftIsLoadout = false;
        _paused = false;
        _buildMode = false;
        _placing = null;
        _aimingFacing = false;
        _baseHp = Skills.BaseMaxHp(_save);

        // Level-defined spawn point, clamped inside the arena; default below the base.
        Vector2 spawn = _level.Spawn != null
            ? new Vector2(_level.Spawn.X, _level.Spawn.Y)
            : new Vector2(0, 150);
        if (spawn.Length() > ArenaRadius - PlayerSize)
            spawn = Vector2.Normalize(spawn) * (ArenaRadius - PlayerSize);
        _playerPos = _basePos + spawn;
        _playerVel = Vector2.Zero;
        _suppressFire = true;   // the level-select click mustn't fire a shot
        _cameraPos = _playerPos;
        _hp = PlayerMaxHp;
        _runTime = 0f;
        _kills = 0;
        _runShards = 0;
        _levelComplete = false;
        _coreAwarded = false;
        _dead = false;
        _ascensionPending = false;
        _deathReason = "";
        _fireCooldown = 0f;
        _iFrames = 1f;
        _mode = SwarmMode.Playing;

        // The first round is armed but not started: the intermission state with
        // wave 1 pre-rolled, waiting for the start button / enter.
        _waveIndex = -1;
        _phase = WavePhase.Cleared;
        _groups.Clear();
        _nextIndex = 0;
        _nextWave = GetWave(0);
        _nextPlan = BuildWavePlan(_nextWave);

        // Stipend (ascension econ): one shard grant per ascension cycle — a
        // rebuild boost for the first run after each burn, not free money.
        long stipend = (long)Skills.Stat(_save, "runStipend");
        if (stipend > 0 && !_save.StipendClaimed)
        {
            _save.StipendClaimed = true;
            GainShards(stipend, counted: false);   // ascension money, no essence
            _save.Save();
            TowerFlash($"stipend +{stipend} shards");
        }

        // Opening Gambit: free draft pick(s) queued behind the weapon choice.
        _pendingFreePicks = Skills.Stat(_save, "choose3") > 0f
            ? (int)Skills.Stat(_save, "openingGambit")
            : 0;

        // Arsenal: the run opens with the weapon pick (esc = keep the default gun).
        if (Skills.Stat(_save, "loadout") > 0f)
            OpenLoadoutDraft();
    }

    private static WaveGroupDef DefaultGroup() => new()
    {
        Enemies = { new WaveSpawn { Type = "grunt", Count = 3 } },
    };

    private static WaveDef DefaultWave() => new() { Groups = { DefaultGroup() } };

    private WaveDef GetWave(int index)
    {
        var waves = _activeWaves;
        if (index < waves.Count)
            return waves[index];

        var last = waves[^1];
        int extra = index - (waves.Count - 1);
        float mult = MathF.Pow(1.3f, extra);
        return new WaveDef
        {
            Groups = last.Groups.Select(g => new WaveGroupDef
            {
                SpawnDelay = g.SpawnDelay,
                SpawnRate = MathF.Max(0.15f, g.SpawnRate * MathF.Pow(0.95f, extra)),
                Directions = g.Directions?.ToList(),
                Spread = g.Spread,
                Enemies = (g.Enemies ?? new List<WaveSpawn>())
                    .Select(e => new WaveSpawn { Type = e.Type, Count = (int)MathF.Ceiling(e.Count * mult) })
                    .ToList(),
            }).ToList(),
        };
    }

    private List<GroupState> BuildWavePlan(WaveDef wave)
    {
        var plan = new List<GroupState>();
        foreach (var def in wave.Groups ?? Enumerable.Empty<WaveGroupDef>())
        {
            var state = new GroupState
            {
                Def = def,
                Delay = def.SpawnDelay,
                Direction = def.Directions is { Count: > 0 }
                    ? def.Directions[_rng.Next(def.Directions.Count)]
                    : null,
                Phase = (float)_rng.NextDouble(),
            };
            foreach (var spawn in def.Enemies ?? Enumerable.Empty<WaveSpawn>())
                for (int i = 0; i < spawn.Count; i++)
                    state.Queue.Add(spawn.Type);
            for (int i = state.Queue.Count - 1; i > 0; i--)
            {
                int j = _rng.Next(i + 1);
                (state.Queue[i], state.Queue[j]) = (state.Queue[j], state.Queue[i]);
            }
            plan.Add(state);
        }
        return plan;
    }

    private void BeginWave(int index)
    {
        _waveIndex = index;
        if (_buildMode)
            _cameraPos = _buildCamera;   // glide home from wherever build was
        _buildMode = false;   // building is intermission-only
        _aimingTower = null;
        _placing = null;
        _aimingFacing = false;

        // Use the pre-rolled intermission plan when there is one, so the
        // preview the player saw is exactly what happens.
        if (_nextPlan != null && index == _nextIndex)
        {
            _wave = _nextWave;
            _groups.Clear();
            _groups.AddRange(_nextPlan);
        }
        else
        {
            _wave = GetWave(index);
            _groups.Clear();
            _groups.AddRange(BuildWavePlan(_wave));
        }
        _nextPlan = null;
        _nextIndex = -1;

        _phase = _groups.Any(g => g.Delay <= 0f && g.Queue.Count > 0)
            ? WavePhase.Running
            : WavePhase.Incoming;

        // With Adaptation unlocked, every wave starts with a choose-3 draft.
        if (!_aimTest && Skills.Stat(_save, "choose3") > 0f)
            OpenDraft();
    }

    public override void Update(float dt, InputHelper input, bool inputEnabled)
    {
        if (!inputEnabled)
            return;   // paused while terminal / shader menu is open

        _menuMouse = input.MousePosition;
        switch (_mode)
        {
            case SwarmMode.Title:
                UpdateTitle(input);
                break;
            case SwarmMode.LevelSelect:
                // The tree menus can open here too (Controlled Burn payoff).
                if (_menu.SwitchRequested)
                {
                    _menu.SwitchRequested = false;
                    _menu.IsOpen = false;
                    _ascMenu.IsOpen = true;
                }
                if (_ascMenu.SwitchRequested)
                {
                    _ascMenu.SwitchRequested = false;
                    _ascMenu.IsOpen = false;
                    _menu.IsOpen = true;
                }
                if (_ascMenu.IsOpen)
                    _ascMenu.Update(dt, input, Ctx.Width, Ctx.Height);
                else if (_menu.IsOpen)
                    _menu.Update(dt, input, Ctx.Width, Ctx.Height);
                else
                    UpdateLevelSelect(input);
                break;
            case SwarmMode.Editor:
                UpdateEditor(dt, input);
                break;
            case SwarmMode.Playing:
                UpdatePlaying(dt, input);
                break;
        }
    }

    // ------------------------------------------------------------------ menus

    private static readonly string[] TitleItems = { "PLAY", "LEVEL EDITOR", "QUIT" };
    private const int TitleItemsY = 380;
    private const int TitleItemStep = 62;

    /// <summary>Title menu buttons: fixed-width neon signs down the centre.</summary>
    private Rectangle TitleItemRect(int i) =>
        new(Ctx.Width / 2 - 150, TitleItemsY + i * TitleItemStep - 8, 300, 46);
    private const int LevelListY = 300;
    private const int LevelRowH = 42;

    private Rectangle CenteredRect(string text, int y, float scale)
    {
        var size = Ctx.Font.MeasureString(text) * scale;
        return new Rectangle((int)((Ctx.Width - size.X) / 2f) - 14, y - 5, (int)size.X + 28, (int)size.Y + 10);
    }

    private void UpdateTitle(InputHelper input)
    {
        if (input.Pressed(Keys.Up)) _menuIndex = (_menuIndex + TitleItems.Length - 1) % TitleItems.Length;
        if (input.Pressed(Keys.Down)) _menuIndex = (_menuIndex + 1) % TitleItems.Length;

        for (int i = 0; i < TitleItems.Length; i++)
        {
            if (TitleItemRect(i).Contains(_menuMouse))
            {
                _menuIndex = i;
                if (input.MouseLeftPressed)
                    ActivateTitleItem(i);
            }
        }
        if (input.Pressed(Keys.Enter) || input.Pressed(Keys.Space))
            ActivateTitleItem(_menuIndex);
    }

    private void ActivateTitleItem(int index)
    {
        switch (index)
        {
            case 0:
            case 1:
                RefreshLevels();
                _selectForEditor = index == 1;
                _levelIndex = 0;
                _mode = SwarmMode.LevelSelect;
                break;
            case 2:
                _save.Save();
                Ctx.Game.Exit();
                break;
        }
    }

    private int LevelEntryCount => _levels.Count + (_selectForEditor ? 1 : 0);

    /// <summary>Controlled Burn: voluntary ascension from level select.
    /// Two clicks to confirm.</summary>
    private Rectangle BurnButtonRect => new(Ctx.Width - 250, 96, 230, 54);

    private bool BurnButtonVisible =>
        !_selectForEditor && Skills.Stat(_save, "controlledburn") > 0f;

    /// <summary>Manager mode: persist the whole list — Order fields follow the
    /// current list positions, then every level file is rewritten.</summary>
    private void SaveAllLevels()
    {
        for (int i = 0; i < _levels.Count; i++)
        {
            _levels[i].Level.Order = i;
            LevelStore.Save(_levels[i]);
        }
    }

    private void SelectFlash(string message)
    {
        _selectFlash = message;
        _selectFlashTime = 2.5f;
    }

    /// <summary>Typing a level name: letters/digits/space/dash; enter saves.</summary>
    private void HandleLevelRename(InputHelper input)
    {
        if (input.Pressed(Keys.Enter))
        {
            _lvRenaming = false;
            string text = _lvRenameBuffer.Trim();
            if (text.Length > 0 && _levelIndex < _levels.Count)
            {
                _levels[_levelIndex].Level.Name = text;
                SaveAllLevels();
                SelectFlash($"renamed to {text}");
            }
            return;
        }
        if (input.Pressed(Keys.Back) && _lvRenameBuffer.Length > 0)
            _lvRenameBuffer = _lvRenameBuffer[..^1];
        bool shift = input.Down(Keys.LeftShift) || input.Down(Keys.RightShift);
        for (Keys k = Keys.A; k <= Keys.Z; k++)
            if (input.Pressed(k))
            {
                char c = (char)('a' + (k - Keys.A));
                _lvRenameBuffer += shift ? char.ToUpperInvariant(c) : c;
            }
        for (Keys k = Keys.D0; k <= Keys.D9; k++)
            if (input.Pressed(k))
                _lvRenameBuffer += (char)('0' + (k - Keys.D0));
        if (input.Pressed(Keys.Space)) _lvRenameBuffer += ' ';
        if (input.Pressed(Keys.OemMinus)) _lvRenameBuffer += '-';
    }

    private void UpdateLevelSelect(InputHelper input)
    {
        _selectFlashTime -= 1f / 60f;

        if (_lvRenaming)
        {
            HandleLevelRename(input);
            return;
        }

        // F2 toggles manager mode (play select only, not the editor picker).
        if (!_selectForEditor && input.Pressed(Keys.F2))
        {
            _levelManage = !_levelManage;
            SelectFlash(_levelManage ? "level manager ON" : "level manager OFF");
        }

        if (_levelManage && _levelIndex < _levels.Count)
        {
            var entry = _levels[_levelIndex];
            bool ctrl = input.Down(Keys.LeftControl) || input.Down(Keys.RightControl);
            bool shift = input.Down(Keys.LeftShift) || input.Down(Keys.RightShift);

            if (input.Pressed(Keys.N))
            {
                _lvRenaming = true;
                _lvRenameBuffer = entry.Level.Name;
                return;
            }
            // Ctrl+up/down shuffles the level through the order.
            if (ctrl && input.Pressed(Keys.Up) && _levelIndex > 0)
            {
                (_levels[_levelIndex], _levels[_levelIndex - 1]) =
                    (_levels[_levelIndex - 1], _levels[_levelIndex]);
                _levelIndex--;
                SaveAllLevels();
                SelectFlash($"{entry.Level.Name} moved up");
                return;
            }
            if (ctrl && input.Pressed(Keys.Down) && _levelIndex < _levels.Count - 1)
            {
                (_levels[_levelIndex], _levels[_levelIndex + 1]) =
                    (_levels[_levelIndex + 1], _levels[_levelIndex]);
                _levelIndex++;
                SaveAllLevels();
                SelectFlash($"{entry.Level.Name} moved down");
                return;
            }
            // Left/right tunes bonus shards; , and . tune bonus cores.
            int dir = (input.Pressed(Keys.Right) ? 1 : 0) - (input.Pressed(Keys.Left) ? 1 : 0);
            if (dir != 0)
            {
                entry.Level.BonusShards = Math.Max(0,
                    entry.Level.BonusShards + dir * (shift ? 100 : 25));
                SaveAllLevels();
            }
            int cdir = (input.Pressed(Keys.OemPeriod) ? 1 : 0) - (input.Pressed(Keys.OemComma) ? 1 : 0);
            if (cdir != 0)
            {
                entry.Level.BonusCores = Math.Max(0, entry.Level.BonusCores + cdir);
                SaveAllLevels();
            }
        }

        if (BurnButtonVisible && input.MouseLeftPressed && BurnButtonRect.Contains(_menuMouse))
        {
            if (!_burnArmed)
            {
                _burnArmed = true;
                _selectFlash = "this resets your shard bank - click again to ascend";
                _selectFlashTime = 3f;
            }
            else
            {
                PerformAscension();   // opens the ascension tree right here
                _burnArmed = false;
                _selectFlash = $"ascended ({_save.Essence} essence banked)";
                _selectFlashTime = 4f;
            }
            return;
        }
        if (_burnArmed && input.MouseLeftPressed)
            _burnArmed = false;   // clicking anywhere else disarms

        int count = LevelEntryCount;
        if (input.Pressed(Keys.Up)) _levelIndex = (_levelIndex + count - 1) % count;
        if (input.Pressed(Keys.Down)) _levelIndex = (_levelIndex + 1) % count;
        if (input.Pressed(Keys.Back))
        {
            _mode = SwarmMode.Title;
            return;
        }

        var listRect = new Rectangle(Ctx.Width / 2 - 320, 0, 640, 0);
        for (int i = 0; i < count; i++)
        {
            var rect = new Rectangle(listRect.X, LevelListY + i * LevelRowH - 4, listRect.Width, LevelRowH - 6);
            if (rect.Contains(_menuMouse))
            {
                _levelIndex = i;
                // In manager mode clicks only select, so tuning can't misfire a run.
                if (input.MouseLeftPressed && !_levelManage)
                    ActivateLevel(i);
            }
        }
        if (input.Pressed(Keys.Enter) || input.Pressed(Keys.Space))
            ActivateLevel(_levelIndex);
    }

    private void ActivateLevel(int index)
    {
        if (_selectForEditor && index == _levels.Count)
        {
            OpenEditor(LevelStore.CreateNew());
            return;
        }
        if (_selectForEditor)
            OpenEditor(_levels[index]);
        else
            StartRun(_levels[index].Level);
    }

    // ----------------------------------------------------------------- editor

    private Rectangle WavesButtonRect => new(Ctx.Width - 170, 10, 152, 30);

    private void UpdateEditor(float dt, InputHelper input)
    {
        _editorFlashTime -= dt;

        // The WAVES button (or tab) toggles the wave panel.
        if (input.Pressed(Keys.Tab) ||
            (input.MouseLeftPressed && WavesButtonRect.Contains(_menuMouse)))
        {
            _waveEditOpen = !_waveEditOpen;
            return;
        }
        if (input.Pressed(Keys.S) && input.Down(Keys.LeftControl) || input.Pressed(Keys.F5))
        {
            SaveEditorLevel();
            return;
        }
        // B toggles boss health bars for this level (bosses as regular heavies).
        if (input.Pressed(Keys.B))
        {
            _editEntry.Level.HideBossBars = !_editEntry.Level.HideBossBars;
            _editorFlash = _editEntry.Level.HideBossBars
                ? "boss health bars HIDDEN on this level"
                : "boss health bars shown";
            _editorFlashTime = 1.8f;
        }
        if (_waveEditOpen)
        {
            UpdateWaveEditor(dt, input);
            return;
        }

        // Pan: WASD/arrows or middle-mouse drag.
        Vector2 move = Vector2.Zero;
        if (input.Down(Keys.W) || input.Down(Keys.Up)) move.Y -= 1;
        if (input.Down(Keys.S) && !input.Down(Keys.LeftControl)) move.Y += 1;
        if (input.Down(Keys.Down)) move.Y += 1;
        if (input.Down(Keys.A) || input.Down(Keys.Left)) move.X -= 1;
        if (input.Down(Keys.D) || input.Down(Keys.Right)) move.X += 1;
        _editorCamera += move * 620f * dt;

        if (input.MouseMiddleDown)
        {
            if (!_editorDragging)
            {
                _editorDragging = true;
                _editorDragMouse = _menuMouse;
                _editorDragCam = _editorCamera;
            }
            _editorCamera = _editorDragCam - (_menuMouse - _editorDragMouse);
        }
        else
        {
            _editorDragging = false;
        }
        _editorCamera.X = MathHelper.Clamp(_editorCamera.X, _basePos.X - ArenaRadius - 300, _basePos.X + ArenaRadius + 300);
        _editorCamera.Y = MathHelper.Clamp(_editorCamera.Y, _basePos.Y - ArenaRadius - 300, _basePos.Y + ArenaRadius + 300);

        // Wheel: new-shape size.
        if (input.ScrollDelta != 0)
            _editHalf = MathHelper.Clamp(_editHalf + input.ScrollDelta / 120f * 10f, 15f, 150f);

        // +/-: field (arena) size for this level.
        int arenaDir = (input.Pressed(Keys.OemPlus) || input.Pressed(Keys.Add) ? 1 : 0) -
                       (input.Pressed(Keys.OemMinus) || input.Pressed(Keys.Subtract) ? 1 : 0);
        if (arenaDir != 0)
        {
            bool big = input.Down(Keys.LeftShift) || input.Down(Keys.RightShift);
            _editEntry.Level.ArenaRadius = MathHelper.Clamp(
                _editEntry.Level.ArenaRadius + arenaDir * (big ? 200f : 40f), 400f, 4000f);
        }

        // Tool selection.
        if (input.Pressed(Keys.D1)) SwitchTool(EditorTool.Square);
        if (input.Pressed(Keys.D2)) SwitchTool(EditorTool.Circle);
        if (input.Pressed(Keys.D3)) SwitchTool(EditorTool.Triangle);
        if (input.Pressed(Keys.D4)) SwitchTool(EditorTool.Hexagon);
        if (input.Pressed(Keys.D5)) SwitchTool(EditorTool.Vertex);
        if (input.Pressed(Keys.D6)) SwitchTool(EditorTool.Spawn);

        // Mirroring: placements/removals repeat across the base's axes.
        if (input.Pressed(Keys.X)) _mirrorX = !_mirrorX;
        if (input.Pressed(Keys.Y)) _mirrorY = !_mirrorY;

        Vector2 rel = EditorMouseRel();
        var level = _editEntry.Level;

        if (_tool == EditorTool.Spawn)
        {
            if (input.MouseLeftPressed)
                level.Spawn = new PointDef { X = rel.X, Y = rel.Y };
            if (input.MouseRightPressed)
                level.Spawn = null;   // back to the default spawn
        }
        else if (_tool == EditorTool.Vertex)
        {
            if (input.MouseLeftPressed)
            {
                // Clicking the first vertex (or pressing enter) closes the polygon.
                if (_pendingVerts.Count >= 3 && Vector2.Distance(rel, _pendingVerts[0]) < 30f)
                    ClosePendingPolygon();
                else
                    _pendingVerts.Add(rel);
            }
            if (input.Pressed(Keys.Enter) && _pendingVerts.Count >= 3)
                ClosePendingPolygon();
            if (input.MouseRightPressed)
            {
                if (_pendingVerts.Count > 0)
                    _pendingVerts.RemoveAt(_pendingVerts.Count - 1);
                else
                    DeleteWallAt(rel);
            }
        }
        else
        {
            if (input.MouseLeftPressed)
            {
                level.Obstacles ??= new List<ObstacleDef>();
                foreach (var p in MirrorPoints(rel))
                    level.Obstacles.Add(new ObstacleDef
                    {
                        X = p.X, Y = p.Y, Size = _editHalf,
                        Shape = _tool.ToString().ToLowerInvariant(),
                    });
            }
            if (input.MouseRightPressed)
                foreach (var p in MirrorPoints(rel))
                    DeleteWallAt(p);
        }
    }

    private void SwitchTool(EditorTool tool)
    {
        _tool = tool;
        _pendingVerts.Clear();
    }

    private List<Func<Vector2, Vector2>> MirrorTransforms()
    {
        var list = new List<Func<Vector2, Vector2>> { v => v };
        if (_mirrorX) list.Add(v => new Vector2(-v.X, v.Y));
        if (_mirrorY) list.Add(v => new Vector2(v.X, -v.Y));
        if (_mirrorX && _mirrorY) list.Add(v => new Vector2(-v.X, -v.Y));
        return list;
    }

    /// <summary>The point plus its mirror copies, deduped for on-axis points.</summary>
    private IEnumerable<Vector2> MirrorPoints(Vector2 rel)
    {
        var seen = new List<Vector2>();
        foreach (var t in MirrorTransforms())
        {
            Vector2 p = t(rel);
            if (seen.Any(s => Vector2.DistanceSquared(s, p) < 1f))
                continue;
            seen.Add(p);
            yield return p;
        }
    }

    private void ClosePendingPolygon()
    {
        _editEntry.Level.Polygons ??= new List<PolygonDef>();
        foreach (var t in MirrorTransforms())
            _editEntry.Level.Polygons.Add(new PolygonDef
            {
                Points = _pendingVerts.Select(v =>
                {
                    Vector2 p = t(v);
                    return new PointDef { X = p.X, Y = p.Y };
                }).ToList(),
            });
        _pendingVerts.Clear();
    }

    private void DeleteWallAt(Vector2 rel)
    {
        var level = _editEntry.Level;
        var obstacles = level.Obstacles;
        if (obstacles != null)
            for (int i = obstacles.Count - 1; i >= 0; i--)
            {
                var ob = obstacles[i];
                if (MathF.Abs(rel.X - ob.X) <= ob.Size && MathF.Abs(rel.Y - ob.Y) <= ob.Size)
                {
                    obstacles.RemoveAt(i);
                    return;
                }
            }
        var polygons = level.Polygons;
        if (polygons != null)
            for (int i = polygons.Count - 1; i >= 0; i--)
            {
                if (polygons[i].Points is { Count: >= 3 } &&
                    PointInPoly(rel, polygons[i].Points.Select(p => new Vector2(p.X, p.Y)).ToArray()))
                {
                    polygons.RemoveAt(i);
                    return;
                }
            }
    }

    private void SaveEditorLevel()
    {
        LevelStore.Save(_editEntry);
        _editorFlash = $"saved {System.IO.Path.GetFileName(_editEntry.Path)}";
        _editorFlashTime = 2f;
    }

    // ------------------------------------------------------------ wave editor

    private static readonly string[] CompassNames =
    {
        "N", "NNE", "NE", "ENE", "E", "ESE", "SE", "SSE",
        "S", "SSW", "SW", "WSW", "W", "WNW", "NW", "NNW",
    };

    private static string CompassName(float deg)
    {
        int idx = (int)MathF.Round((deg % 360f + 360f) % 360f / 22.5f) % 16;
        return CompassNames[idx];
    }

    // --- Direction dial: a compass rose next to the wave panel ---

    private Vector2 DialCenter => new(WavePanelX + WavePanelW + 215, WavePanelY + 210);
    private const float DialRadius = 115f;

    /// <summary>Compass degrees (0 = up, 90 = right) from a dial-relative vector.</summary>
    private static float CompassFromVector(Vector2 rel) =>
        (MathHelper.ToDegrees(MathF.Atan2(rel.X, -rel.Y)) % 360f + 360f) % 360f;

    private static Vector2 CompassVector(float deg)
    {
        float rad = MathHelper.ToRadians(deg);
        return new Vector2(MathF.Sin(rad), -MathF.Cos(rad));
    }

    private static float SnapCompass(float deg, bool free) =>
        free ? MathF.Round(deg) : MathF.Round(deg / 22.5f) * 22.5f % 360f;

    private void UpdateDial(InputHelper input, List<float> dirs)
    {
        Vector2 rel = _menuMouse - DialCenter;
        bool free = input.Down(Keys.LeftControl) || input.Down(Keys.RightControl);

        if (input.MouseLeftPressed && rel.Length() < DialRadius + 26f)
        {
            int hit = -1;
            for (int i = 0; i < dirs.Count; i++)
                if (Vector2.Distance(_menuMouse, DialCenter + CompassVector(dirs[i]) * DialRadius) < 15f)
                    hit = i;
            if (hit >= 0)
            {
                _dialDrag = hit;
                _dialClickedExisting = true;
            }
            else
            {
                dirs.Add(SnapCompass(CompassFromVector(rel), free));
                _dialDrag = dirs.Count - 1;
                _dialClickedExisting = false;
            }
            _dialDragMoved = false;
        }

        if (_dialDrag < 0)
            return;
        if (_dialDrag >= dirs.Count)
        {
            _dialDrag = -1;
            return;
        }

        if (input.MouseLeftDown)
        {
            float target = SnapCompass(CompassFromVector(rel), free);
            if (MathF.Abs(MathHelper.WrapAngle(MathHelper.ToRadians(target - dirs[_dialDrag]))) > 0.001f)
            {
                dirs[_dialDrag] = target;
                _dialDragMoved = true;
            }
        }
        else
        {
            // A click (no drag) on an existing marker removes it.
            if (_dialClickedExisting && !_dialDragMoved)
                dirs.RemoveAt(_dialDrag);
            _dialDrag = -1;
        }
    }

    // Card strips: waves across the top, the selected wave's groups below,
    // both scrolled horizontally with the wheel and clicked to select.
    private const int StripX = 510, StripW = 756;
    private const int WaveCardW = 132, WaveCardH = 46, WaveStripY = 416;
    private const int GroupCardW = 158, GroupCardH = 78, GroupStripY = 496;
    private const int CardGap = 8;
    private int _waveStripScroll, _groupStripScroll;

    /// <summary>Shard bounty a group is worth, elites included.</summary>
    private long GroupShards(WaveGroupDef g) =>
        (g.Enemies ?? new List<WaveSpawn>())
            .Sum(e => (long)e.Count * _data.Type(e.Type).Bounty) * (g.Elite ? 3 : 1);

    private long WaveShards(WaveDef w) =>
        (w.Groups ?? new List<WaveGroupDef>()).Sum(GroupShards);

    private Rectangle WaveCardRect(int i) =>
        new(StripX + i * (WaveCardW + CardGap) - _waveStripScroll, WaveStripY, WaveCardW, WaveCardH);

    private Rectangle GroupCardRect(int i) =>
        new(StripX + i * (GroupCardW + CardGap) - _groupStripScroll, GroupStripY, GroupCardW, GroupCardH);

    private static int ClampScroll(int scroll, int count, int cardW) =>
        Math.Clamp(scroll, 0, Math.Max(0, count * (cardW + CardGap) - CardGap - StripW));

    /// <summary>Keep the selected card inside the visible strip window.</summary>
    private static int ScrollToCard(int scroll, int index, int cardW)
    {
        int left = index * (cardW + CardGap);
        if (left - scroll < 0)
            return left;
        if (left + cardW - scroll > StripW)
            return left + cardW - StripW;
        return scroll;
    }

    private const int WavePanelX = 20;
    private const int WavePanelY = 64;
    private const int WavePanelW = 470;

    private int WaveRowH => Ctx.SmallFont.LineSpacing + 6;

    private List<WaveDef> EditWaves()
    {
        var level = _editEntry.Level;
        if (level.Waves is not { Count: > 0 })
            level.Waves = new List<WaveDef> { DefaultWave() };
        return level.Waves;
    }

    private List<string> EnemyTypeIds() => _data.Enemies.Keys.ToList();

    private static int GetTypeCount(WaveGroupDef g, string type) =>
        g.Enemies?.FirstOrDefault(e => e.Type == type)?.Count ?? 0;

    private static void SetTypeCount(WaveGroupDef g, string type, int count)
    {
        g.Enemies ??= new List<WaveSpawn>();
        var entry = g.Enemies.FirstOrDefault(e => e.Type == type);
        if (count <= 0)
        {
            if (entry != null)
                g.Enemies.Remove(entry);
        }
        else if (entry == null)
            g.Enemies.Add(new WaveSpawn { Type = type, Count = count });
        else
            entry.Count = count;
    }

    private static WaveGroupDef CloneGroup(WaveGroupDef g) => new()
    {
        SpawnDelay = g.SpawnDelay,
        SpawnRate = g.SpawnRate,
        Spread = g.Spread,
        Elite = g.Elite,
        Directions = g.Directions?.ToList(),
        Enemies = g.Enemies?.Select(e => new WaveSpawn { Type = e.Type, Count = e.Count }).ToList()
            ?? new List<WaveSpawn>(),
    };

    private static WaveDef CloneWave(WaveDef w) => new()
    {
        Groups = (w.Groups ?? new List<WaveGroupDef>()).Select(CloneGroup).ToList(),
    };

    private List<WaveGroupDef> EditGroups(WaveDef wave)
    {
        wave.Groups ??= new List<WaveGroupDef>();
        if (wave.Groups.Count == 0)
            wave.Groups.Add(DefaultGroup());
        return wave.Groups;
    }

    private void UpdateWaveEditor(float dt, InputHelper input)
    {
        var waves = EditWaves();
        var types = EnemyTypeIds();
        _waveSel = Math.Clamp(_waveSel, 0, waves.Count - 1);
        var wave = waves[_waveSel];
        var groups = EditGroups(wave);
        _groupSel = Math.Clamp(_groupSel, 0, groups.Count - 1);
        var group = groups[_groupSel];
        var dirs = group.Directions ??= new List<float>();
        int rowCount = 6 + types.Count;
        _waveRow = Math.Clamp(_waveRow, 0, rowCount - 1);

        UpdateDial(input, dirs);

        if (input.Pressed(Keys.Up)) _waveRow = (_waveRow + rowCount - 1) % rowCount;
        if (input.Pressed(Keys.Down)) _waveRow = (_waveRow + 1) % rowCount;

        // Hovering a row selects it.
        for (int i = 0; i < rowCount; i++)
        {
            var rect = new Rectangle(WavePanelX + 8, WavePanelY + 36 + i * WaveRowH - 2, WavePanelW - 16, WaveRowH);
            if (rect.Contains(_menuMouse))
                _waveRow = i;
        }

        // --- card strips: wheel scrolls, click selects ---
        var waveStrip = new Rectangle(StripX, WaveStripY, StripW, WaveCardH);
        var groupStrip = new Rectangle(StripX, GroupStripY, StripW, GroupCardH);
        if (input.ScrollDelta != 0)
        {
            if (waveStrip.Contains(_menuMouse))
                _waveStripScroll -= input.ScrollDelta / 120 * (WaveCardW + CardGap);
            else if (groupStrip.Contains(_menuMouse))
                _groupStripScroll -= input.ScrollDelta / 120 * (GroupCardW + CardGap);
        }
        if (input.MouseLeftPressed && waveStrip.Contains(_menuMouse))
        {
            for (int i = 0; i < waves.Count; i++)
                if (WaveCardRect(i).Contains(_menuMouse))
                {
                    _waveSel = i;
                    _groupSel = 0;
                    _groupStripScroll = 0;
                    return;
                }
        }
        if (input.MouseLeftPressed && groupStrip.Contains(_menuMouse))
        {
            for (int i = 0; i < groups.Count; i++)
                if (GroupCardRect(i).Contains(_menuMouse))
                {
                    _groupSel = i;
                    return;
                }
        }
        // Keyboard selection drags the strips along with it.
        _waveStripScroll = ClampScroll(
            ScrollToCard(_waveStripScroll, _waveSel, WaveCardW), waves.Count, WaveCardW);
        _groupStripScroll = ClampScroll(
            ScrollToCard(_groupStripScroll, _groupSel, GroupCardW), groups.Count, GroupCardW);

        if (input.Pressed(Keys.N))
        {
            waves.Insert(_waveSel + 1, CloneWave(wave));
            _waveSel++;
            _groupSel = 0;
            return;
        }
        if (input.Pressed(Keys.X) && waves.Count > 1)
        {
            waves.RemoveAt(_waveSel);
            _waveSel = Math.Clamp(_waveSel, 0, waves.Count - 1);
            _groupSel = 0;
            return;
        }
        if (input.Pressed(Keys.G))
        {
            groups.Insert(_groupSel + 1, CloneGroup(group));
            _groupSel++;
            return;
        }
        if (input.Pressed(Keys.H) && groups.Count > 1)
        {
            groups.RemoveAt(_groupSel);
            _groupSel = Math.Clamp(_groupSel, 0, groups.Count - 1);
            return;
        }

        // Arrow adjust with hold-to-repeat: first step on press, then after
        // 0.5s the value runs, accelerating the longer the key is held.
        int held = (input.Down(Keys.Right) ? 1 : 0) - (input.Down(Keys.Left) ? 1 : 0);
        int dir = 0;
        if (held != 0)
        {
            if (input.Pressed(Keys.Right) || input.Pressed(Keys.Left))
            {
                dir = held;
                _waveRepeatTimer = 0f;
                _waveRepeatAccum = 0f;
            }
            else
            {
                _waveRepeatTimer += dt;
                if (_waveRepeatTimer >= 0.5f)
                {
                    float rate = MathF.Min(40f, 10f + (_waveRepeatTimer - 0.5f) * 18f);
                    _waveRepeatAccum += rate * dt;
                    while (_waveRepeatAccum >= 1f)
                    {
                        _waveRepeatAccum -= 1f;
                        dir += held;
                    }
                }
            }
        }
        else
        {
            _waveRepeatTimer = 0f;
            _waveRepeatAccum = 0f;
        }

        var selRect = new Rectangle(WavePanelX + 8, WavePanelY + 36 + _waveRow * WaveRowH - 2,
            WavePanelW - 16, WaveRowH);
        bool toggle = input.Pressed(Keys.Enter) || input.Pressed(Keys.Space) ||
            (input.MouseLeftPressed && selRect.Contains(_menuMouse));
        bool big = input.Down(Keys.LeftShift) || input.Down(Keys.RightShift) ||
            input.Down(Keys.LeftControl) || input.Down(Keys.RightControl);
        if (dir == 0 && !toggle)
            return;

        if (_waveRow == 0)
        {
            _waveSel = Math.Clamp(_waveSel + dir, 0, waves.Count - 1);
            _groupSel = 0;
        }
        else if (_waveRow == 1)
        {
            _groupSel = Math.Clamp(_groupSel + dir, 0, groups.Count - 1);
        }
        else if (_waveRow == 2)
        {
            group.SpawnDelay = MathHelper.Clamp(group.SpawnDelay + dir * 0.5f, 0f, 60f);
        }
        else if (_waveRow == 3)
        {
            group.SpawnRate = MathHelper.Clamp(group.SpawnRate + dir * (big ? 0.25f : 0.05f), 0.05f, 10f);
        }
        else if (_waveRow == 4)
        {
            group.Spread = MathHelper.Clamp(group.Spread + dir * 5f, 0f, 360f);
        }
        else if (_waveRow == 5)
        {
            group.Elite = !group.Elite;   // any nudge/click flips the flag
        }
        else
        {
            string type = types[_waveRow - 6];
            int count = GetTypeCount(group, type);
            SetTypeCount(group, type, Math.Clamp(count + dir * (big ? 10 : 1), 0, 500));
        }
    }

    /// <summary>Wave and group cards: scrollable rows of clickable tiles, each
    /// showing what it holds and what it is worth in shards.</summary>
    private void DrawWaveStrips(SpriteBatch sb, SpriteFont font, Texture2D pixel,
        List<WaveDef> waves, List<WaveGroupDef> groups)
    {
        int lh = font.LineSpacing;
        var clip = new Rectangle(StripX, WaveStripY, StripW, WaveCardH);

        sb.DrawString(font, "WAVES  (wheel: scroll, click: select)",
            new Vector2(StripX, WaveStripY - lh - 4), Magenta);
        for (int i = 0; i < waves.Count; i++)
        {
            var r = WaveCardRect(i);
            if (r.Left < clip.Left || r.Right > clip.Right)
                continue;   // only whole cards, never a sliced edge
            bool sel = i == _waveSel;
            NeonUI.Frame(sb, pixel, r, sel ? Cyan : new Color(80, 90, 130),
                sel ? 1.5f : 0.5f, 5, true, sel ? 3 : 2);
            sb.DrawString(font, $"WAVE {i + 1}", new Vector2(r.X + 10, r.Y + 4), sel ? Cyan : Dim);
            int gcount = waves[i].Groups?.Count ?? 0;
            sb.DrawString(font, $"{gcount}g", new Vector2(r.X + 10, r.Y + 4 + lh), Faint);
            string vs = $"{WaveShards(waves[i])}s";
            sb.DrawString(font, vs, new Vector2(r.Right - font.MeasureString(vs).X - 10, r.Y + 4 + lh),
                new Color(255, 200, 40));
        }

        var gclip = new Rectangle(StripX, GroupStripY, StripW, GroupCardH);
        sb.DrawString(font, $"GROUPS IN WAVE {_waveSel + 1}",
            new Vector2(StripX, GroupStripY - lh - 4), Magenta);
        for (int i = 0; i < groups.Count; i++)
        {
            var r = GroupCardRect(i);
            if (r.Left < gclip.Left || r.Right > gclip.Right)
                continue;
            var g = groups[i];
            bool sel = i == _groupSel;
            var tint = g.Elite ? new Color(255, 200, 40) : sel ? Magenta : new Color(80, 90, 130);
            NeonUI.Frame(sb, pixel, r, sel ? Color.Lerp(tint, Color.White, 0.4f) : tint,
                sel ? 1.5f : 0.5f, 5, true, sel ? 3 : 2);

            sb.DrawString(font, g.Elite ? $"G{i + 1}  ELITE" : $"G{i + 1}",
                new Vector2(r.X + 10, r.Y + 5), sel ? Cyan : Dim);
            long gv = GroupShards(g);
            string gvs = $"{gv}s";
            sb.DrawString(font, gvs, new Vector2(r.Right - font.MeasureString(gvs).X - 10, r.Y + 5),
                new Color(255, 200, 40));

            // Two lines of contents, biggest stacks first.
            var stacks = (g.Enemies ?? new List<WaveSpawn>())
                .Where(e => e.Count > 0).OrderByDescending(e => e.Count).ToList();
            if (stacks.Count == 0)
            {
                sb.DrawString(font, "empty", new Vector2(r.X + 10, r.Y + 6 + lh), Faint);
                continue;
            }
            string body = string.Join(", ", stacks.Select(e => $"{e.Count} {e.Type}"));
            int ty = r.Y + 6 + lh;
            foreach (var lineText in WrapText(body, font, r.Width - 20, 2))
            {
                sb.DrawString(font, lineText, new Vector2(r.X + 10, ty), Faint);
                ty += lh;
            }
        }

        DrawGroupStats(sb, font, pixel, groups);
    }

    /// <summary>Spawn timing for the selected group, pinned under its card:
    /// the group waits its delay, then releases one enemy every spawn rate,
    /// so the last one lands at delay + (count - 1) * rate.</summary>
    private void DrawGroupStats(SpriteBatch sb, SpriteFont font, Texture2D pixel,
        List<WaveGroupDef> groups)
    {
        int lh = font.LineSpacing;
        var g = groups[_groupSel];
        int total = (g.Enemies ?? new List<WaveSpawn>()).Sum(e => e.Count);
        float first = g.SpawnDelay;
        float last = total > 0 ? first + (total - 1) * g.SpawnRate : first;

        static float GroupEnd(WaveGroupDef x)
        {
            int c = (x.Enemies ?? new List<WaveSpawn>()).Sum(e => e.Count);
            return c > 0 ? x.SpawnDelay + (c - 1) * x.SpawnRate : x.SpawnDelay;
        }
        float waveEnd = groups.Count > 0 ? groups.Max(GroupEnd) : 0f;

        const int BlockW = 320;
        int rows = 4;
        int bx = Math.Clamp(GroupCardRect(_groupSel).X, StripX, StripX + StripW - BlockW);
        int by = GroupStripY + GroupCardH + 12;
        var rect = new Rectangle(bx, by, BlockW, lh * rows + 18);
        NeonUI.Frame(sb, pixel, rect, Magenta, 0.6f, 5);

        void Stat(int i, string label, string value, Color color)
        {
            int y = by + 8 + i * lh;
            sb.DrawString(font, label, new Vector2(bx + 12, y), Faint);
            sb.DrawString(font, value,
                new Vector2(rect.Right - font.MeasureString(value).X - 12, y), color);
        }

        Stat(0, "spawns", total > 0 ? $"{total} enemies" : "empty",
            total > 0 ? Lime : Faint);
        Stat(1, "first spawn at", $"{first:0.0}s", Dim);
        Stat(2, "last spawn at", total > 0 ? $"{last:0.0}s" : "-",
            total > 0 ? new Color(255, 200, 40) : Faint);
        Stat(3, "wave fully spawned", $"{waveEnd:0.0}s", Cyan);
    }

    private void DrawWaveEditorUI(SpriteBatch sb)
    {
        var font = Ctx.SmallFont;
        var pixel = Ctx.Pixel;
        int lh = font.LineSpacing;
        var waves = EditWaves();
        var types = EnemyTypeIds();
        _waveSel = Math.Clamp(_waveSel, 0, waves.Count - 1);
        var wave = waves[_waveSel];
        var groups = EditGroups(wave);
        _groupSel = Math.Clamp(_groupSel, 0, groups.Count - 1);
        var group = groups[_groupSel];
        var dirs = group.Directions ??= new List<float>();
        int rowCount = 6 + types.Count;

        int h = 44 + rowCount * WaveRowH + lh * 4 + 16;
        sb.Draw(pixel, new Rectangle(WavePanelX, WavePanelY, WavePanelW, h), Color.FromNonPremultiplied(8, 4, 20, 242));
        sb.Draw(pixel, new Rectangle(WavePanelX, WavePanelY, 2, h), Cyan);
        sb.DrawString(font, "WAVES", new Vector2(WavePanelX + 14, WavePanelY + 8), Magenta);

        void Row(int i, string label, string value, Color? valueColor = null)
        {
            bool sel = i == _waveRow;
            int y = WavePanelY + 36 + i * WaveRowH;
            if (sel)
                sb.Draw(pixel, new Rectangle(WavePanelX + 6, y - 2, WavePanelW - 12, WaveRowH),
                    Color.FromNonPremultiplied(0, 240, 255, 24));
            sb.DrawString(font, (sel ? "> " : "  ") + label, new Vector2(WavePanelX + 14, y), sel ? Cyan : Dim);
            sb.DrawString(font, value, new Vector2(WavePanelX + 250, y), valueColor ?? (sel ? Cyan : Dim));
        }

        Row(0, "wave", $"{_waveSel + 1} / {waves.Count}");
        Row(1, "group", $"{_groupSel + 1} / {groups.Count}", Magenta);
        Row(2, "spawn delay", $"{group.SpawnDelay:0.0}s");
        Row(3, "spawn rate", $"{group.SpawnRate:0.00}s");
        Row(4, "spread", $"{group.Spread:0} deg");
        Row(5, "elites", group.Elite ? "ON  x3 hp/dmg" : "off",
            group.Elite ? new Color(255, 200, 40) : Faint);
        for (int i = 0; i < types.Count; i++)
        {
            int count = GetTypeCount(group, types[i]);
            Row(6 + i, types[i], $"x{count}", count > 0 ? Lime : Faint);
        }

        int fy = WavePanelY + 36 + rowCount * WaveRowH + 6;

        // Difficulty gauge: bounty value of the group / wave, in essence terms.
        long groupVal = GroupShards(group);
        long waveVal = groups.Sum(GroupShards);
        float divisor = Skills.EssenceDivisor(_save);
        sb.DrawString(font,
            $"group value ~{groupVal / divisor:0.0} essence ({groupVal} shards)   " +
            $"wave ~{waveVal / divisor:0.0} ({waveVal})",
            new Vector2(WavePanelX + 14, fy), new Color(255, 200, 40));
        fy += lh;

        // Hints stay inside the panel width.
        sb.DrawString(font, "dial: click = add / remove   drag = move",
            new Vector2(WavePanelX + 14, fy), Faint);
        sb.DrawString(font, "arrows: adjust (shift x10, hold: turbo)",
            new Vector2(WavePanelX + 14, fy + lh), Faint);
        sb.DrawString(font, "N/X: wave +-   G/H: group +-   tab/esc: close",
            new Vector2(WavePanelX + 14, fy + lh * 2), Faint);

        DrawDial(sb, dirs, group.Spread);
        DrawWaveStrips(sb, font, pixel, waves, groups);
    }

    /// <summary>Mouse position in world space relative to the base, snapped to the grid.</summary>
    private Vector2 EditorMouseRel()
    {
        Vector2 world = _menuMouse + _editorCamera - new Vector2(Ctx.Width / 2f, Ctx.Height / 2f);
        Vector2 rel = world - _basePos;
        return new Vector2(
            MathF.Round(rel.X / EditorSnap) * EditorSnap,
            MathF.Round(rel.Y / EditorSnap) * EditorSnap);
    }

    // ----------------------------------------------------------------- play

    private void UpdatePlaying(float dt, InputHelper input)
    {
        if (_balanceEditor.IsOpen)
        {
            _balanceEditor.Update(dt, input, Ctx.Width, Ctx.Height);
            return;   // balance editor pauses the run
        }

        if (_cardTestOpen)
        {
            UpdateCardTest(input);
            return;   // card tester pauses the run
        }

        if (_cardEditor.IsOpen)
        {
            _cardEditor.Update(dt, input, Ctx.Width, Ctx.Height, Ctx.MonoFont);
            return;   // card editor pauses the run
        }
        _cardEditor.Update(dt, input, Ctx.Width, Ctx.Height, Ctx.MonoFont);

        // A inside either tree menu jumps to the other one.
        if (_menu.SwitchRequested)
        {
            _menu.SwitchRequested = false;
            _menu.IsOpen = false;
            _ascMenu.IsOpen = true;
        }
        if (_ascMenu.SwitchRequested)
        {
            _ascMenu.SwitchRequested = false;
            _ascMenu.IsOpen = false;
            _menu.IsOpen = true;
        }

        if (_ascMenu.IsOpen)
        {
            _ascMenu.Update(dt, input, Ctx.Width, Ctx.Height);
            return;   // ascension tree pauses the run
        }

        if (_menu.IsOpen)
        {
            _menu.Update(dt, input, Ctx.Width, Ctx.Height);
            return;   // skill tree pauses the run
        }
        _menu.Update(dt, input, Ctx.Width, Ctx.Height);

        if (_paused)
        {
            UpdatePauseMenu(input);
            return;   // everything freezes behind the pause menu
        }

        if (input.Pressed(Keys.U) || input.Pressed(Keys.Tab))
        {
            _menu.IsOpen = true;
            return;
        }

        UpdateRings(dt);
        UpdateFx(dt);

        if (_dead)
        {
            if (_ascensionPending)
            {
                // Out of lives: ascending is the only way forward.
                if (input.Pressed(Keys.Enter) ||
                    (input.MouseLeftPressed && AscendButtonRect.Contains(_menuMouse)))
                    PerformAscension();
                return;
            }
            if (input.Pressed(Keys.Enter) || input.Pressed(Keys.Space))
                StartRun();
            if (input.Pressed(Keys.A) && _save.Ascensions > 0)
                _ascMenu.IsOpen = true;
            if (input.MouseLeftPressed)
            {
                var rows = DeathRowsNow;
                for (int i = 0; i < rows.Length; i++)
                {
                    if (!DeathRowRect(i).Contains(_menuMouse))
                        continue;
                    switch (rows[i].Label)
                    {
                        case "NEW RUN":
                            StartRun();
                            break;
                        case "SKILL TREE":
                            _menu.IsOpen = true;
                            break;
                        case "ASCENSION":
                            _ascMenu.IsOpen = true;
                            break;
                        case "QUIT TO MENU":
                            _save.Save();
                            _mode = SwarmMode.Title;
                            break;
                    }
                    break;
                }
            }
            return;
        }

        _runTime += dt;
        _iFrames -= dt;
        _hp = MathF.Min(PlayerMaxHp, _hp + PlayerRegen * dt);
        _towerFlashTime -= dt;
        _momentum.RemoveAll(t => t < _runTime);   // stacks fade after 5s
        _critHaste.RemoveAll(t => t < _runTime);  // Adrenal Crits fade after 4s
        _laserBeams.Clear();   // repopulated by UpdateFiring while the beam is on

        if (_draftOpen)
        {
            if (_autoFire && _draftOptions.Count > 0)
                ApplyPerk(_draftOptions[0]);   // harness: auto-pick so runs proceed
            else
                UpdateDraft(input);
            return;   // the choose-3 pauses the run
        }

        // Opening Gambit: free picks fire once the weapon choice is settled.
        if (_pendingFreePicks > 0)
        {
            _pendingFreePicks--;
            OpenDraft();
            if (_draftOpen)
                return;
        }

        // Build mode: pause the run, pan freely, place towers from the bar.
        if (input.Pressed(Keys.B) && AnyTowerUnlocked)
        {
            if (!_buildMode && (_phase != WavePhase.Cleared || _dead))
            {
                TowerFlash("build between waves only");
            }
            else
            {
                _buildMode = !_buildMode;
                if (_buildMode)
                {
                    _buildCamera = _cameraPos;
                    _placing = null;
                    _aimingFacing = false;
                }
                else
                {
                    // Hand the view back where build left it; UpdateCamera
                    // glides home to the player instead of snapping.
                    _cameraPos = _buildCamera;
                }
                _aimingTower = null;
            }
        }
        if (_buildMode)
        {
            UpdateBuildMode(dt, input);
            return;
        }

        // Debug: the skip button fast-forwards past the current/next wave.
        if (!_dead && input.MouseLeftPressed && SkipButtonRect.Contains(_menuMouse))
        {
            SkipWave();
            return;
        }

        // Fast Forward: skip a wave already beaten this ascension cycle.
        if (WaveSkipAvailable && input.MouseLeftPressed && WaveSkipButtonRect.Contains(_menuMouse))
        {
            SkipBeatenWave();
            return;
        }

        // Hit-stop: a brief full freeze on boss kills / wave-ending kills.
        if (_hitStop > 0f)
        {
            _hitStop -= dt;
            return;
        }

        UpdatePlayer(dt, input);
        UpdateCamera(dt, input);
        if (!_aimTest)
        {
            UpdateWaves(dt, input);
            UpdateFiring(dt, input);
        }
        UpdateTowers(dt);
        UpdateBaseGun(dt);
        UpdateEnemies(dt);
        UpdateEnemyAbilities(dt);
        UpdateBaseAttacks(dt);
        UpdateBullets(dt);
        UpdateEnemyShots(dt);
        SweepDeadEnemies();
        UpdateShards(dt, input);
        UpdateContactDamage();
    }

    // ------------------------------------------------------------- pause menu

    // The ascension row only appears once the tree has burned at least once.
    private (string Label, string Hint)[] PauseRowsNow => _save.Ascensions > 0
        ? new[] { ("RESUME", "esc"), ("SKILL TREE", "U"), ("ASCENSION", "A"), ("GIVE UP", "-1 life") }
        : new[] { ("RESUME", "esc"), ("SKILL TREE", "U"), ("GIVE UP", "-1 life") };

    private Rectangle PauseRowRect(int i) =>
        new(Ctx.Width / 2 - 130, 300 + i * 44, 260, 36);

    private void UpdatePauseMenu(InputHelper input)
    {
        void Activate(string label)
        {
            switch (label)
            {
                case "RESUME":
                    _paused = false;
                    break;
                case "SKILL TREE":
                    _menu.IsOpen = true;
                    break;
                case "ASCENSION":
                    _ascMenu.IsOpen = true;
                    break;
                case "GIVE UP":
                    // Surrendering ends the run as a loss: it costs a life and
                    // lands on the death screen (or the ASCEND button at zero).
                    _paused = false;
                    EndRun("YOU GAVE UP");
                    break;
            }
        }

        if (input.Pressed(Keys.Enter)) Activate("RESUME");
        if (input.Pressed(Keys.U) || input.Pressed(Keys.Tab)) Activate("SKILL TREE");
        if (input.Pressed(Keys.A) && _save.Ascensions > 0) Activate("ASCENSION");
        if (input.Pressed(Keys.G)) Activate("GIVE UP");

        var rows = PauseRowsNow;
        if (input.MouseLeftPressed)
            for (int i = 0; i < rows.Length; i++)
                if (PauseRowRect(i).Contains(_menuMouse))
                    Activate(rows[i].Label);
    }

    private void DrawPauseMenu(SpriteBatch sb)
    {
        var font = Ctx.Font;
        var pixel = Ctx.Pixel;
        sb.Draw(pixel, new Rectangle(0, 0, Ctx.Width, Ctx.Height), Color.FromNonPremultiplied(0, 0, 0, 160));
        CenterTitle(sb, "PAUSED", 200, Magenta);

        var rows = PauseRowsNow;
        for (int i = 0; i < rows.Length; i++)
            DrawMenuRow(sb, PauseRowRect(i), rows[i].Label, rows[i].Hint);
    }

    /// <summary>One neon-sign clickable menu row (pause + death screens).</summary>
    private void DrawMenuRow(SpriteBatch sb, Rectangle rect, string label, string hint) =>
        NeonUI.Row(sb, Ctx.Font, Ctx.Pixel, rect, label, hint,
            NeonPalette.Cyan, rect.Contains(_menuMouse));

    // Death screen options (the final death shows only the ASCEND button).
    private (string Label, string Hint)[] DeathRowsNow => _save.Ascensions > 0
        ? new[] { ("NEW RUN", "enter"), ("SKILL TREE", "U"), ("ASCENSION", "A"), ("QUIT TO MENU", "esc") }
        : new[] { ("NEW RUN", "enter"), ("SKILL TREE", "U"), ("QUIT TO MENU", "esc") };

    private Rectangle DeathRowRect(int i) =>
        new(Ctx.Width / 2 - 130, 418 + i * 50, 260, 38);

    private Vector2 ScreenToWorld(Vector2 screen) =>
        screen + (_buildMode ? _buildCamera : _cameraPos) - new Vector2(Ctx.Width / 2f, Ctx.Height / 2f);

    // Player stats = permanent skills + run-scoped draft perks.
    private float RunStat(string key) => _runPerks.GetValueOrDefault(key);

    /// <summary>Tower stats also stack tree levels with run-scoped cards, so
    /// tower-affecting draft cards (Fire Control) work like player cards.</summary>
    private float TowerStat(string key) => Skills.Stat(_save, key) + RunStat(key);

    /// <summary>Resonance Grid: all towers hit harder per distinct tower type
    /// deployed (walls don't count).</summary>
    private float ResonanceMult()
    {
        float per = RunStat("resonance");
        if (per <= 0f)
            return 1f;
        int types = _towers.Select(t => t.Def.Id).Where(id => id != "wall").Distinct().Count();
        return 1f + per * types;
    }
    // Trade-off cards can push run stats negative, so the composite player
    // stats keep safety floors: slow, weak, and fragile is fine — zero is not.
    private float PlayerDamage =>
        (Skills.Damage(_save) + RunStat("damage")) * (1f + RunStat("damageMult")) *
        Skills.GlobalDamageMult(_save) *
        (1f + Skills.Stat(_save, "bloodtide") * (_kills / 25));   // Bloodtide: %/25 kills
    private float PlayerShotsPerSecond =>
        Skills.ShotsPerSecond(_save) * MathF.Max(0.1f, 1f + RunStat("fireRateMult")) * MomentumMult *
        (1f + Skills.Stat(_save, "critHaste") * Math.Min(8, _critHaste.Count)) *
        (Vector2.DistanceSquared(_playerPos, _basePos) < 320f * 320f
            ? 1f + Skills.Stat(_save, "guardPost") : 1f);   // Guardian's Post
    private int PlayerPierce => Skills.Pierce(_save) + (int)RunStat("pierce");
    private int PlayerBulletCount => Skills.BulletCount(_save) + (int)RunStat("bulletCount");
    private float PlayerBulletSpeed => Skills.BulletSpeed(_save) * (1f + RunStat("bulletSpeedMult"));
    private float PlayerBulletSize => Skills.BulletSize(_save) * MathF.Max(0.3f, 1f + RunStat("bulletSizeMult"));
    private float PlayerMoveSpeed =>
        Skills.MoveSpeed(_save) * MathF.Max(0.2f, 1f + RunStat("moveSpeedMult")) * MomentumMult *
        (_runTime - _lastFireTime > 0.8f
            ? 1f + Skills.Stat(_save, "sprintBonus") : 1f);   // Quick Feet
    private int PlayerMaxHp => Math.Max(10,
        (int)((Skills.MaxHp(_save) + RunStat("maxHp")) * (1f + RunStat("maxHpMult"))));
    private float PlayerRegen => MathF.Max(0f, Skills.RegenPerSec(_save) + RunStat("regen"));

    /// <summary>Conditional damage cards: multipliers that depend on the
    /// target's state or where the fight is happening. Player damage only.</summary>
    private float PlayerCondMult(Enemy e)
    {
        float m = 1f;
        if (RunStat("firstStrike") > 0f)   // First Strike: punish the pristine
            m *= e.Hp >= e.MaxHp - 0.01f ? 2.5f : 0.85f;
        if (RunStat("cullRound") > 0f)     // Executioner's Round: finish the weak
            m *= e.Hp <= e.MaxHp * 0.25f ? 3.5f : 0.9f;
        if (RunStat("homeTurf") > 0f || RunStat("frontier") > 0f)
        {
            bool nearBase = Vector2.DistanceSquared(_playerPos, _basePos) < 300f * 300f;
            if (RunStat("homeTurf") > 0f)
                m *= nearBase ? 1.4f : 0.8f;
            if (RunStat("frontier") > 0f)
                m *= nearBase ? 0.8f : 1.4f;
        }
        if (RunStat("nightShift") > 0f)    // Night Shift: thrives in boss fights
            m *= _enemies.Any(x => x.Boss) ? 1.5f : 0.9f;
        return m;
    }

    /// <summary>0 = full base spread, 1+ = perfectly accurate.</summary>
    private float PlayerAccuracy => Skills.Stat(_save, "accuracy") + RunStat("accuracy");

    /// <summary>Chance per hit for a critical strike.</summary>
    private float PlayerCritChance => Skills.Stat(_save, "critChance") + RunStat("critChance");
    /// <summary>Crit damage multiplier: 2x base, raised by critDamage upgrades.</summary>
    private float PlayerCritMult => 2f + Skills.Stat(_save, "critDamage") + RunStat("critDamage");
    private float PlayerBulletRange => 1f + Skills.Stat(_save, "bulletRangeMult") + RunStat("bulletRangeMult");

    private void UpdatePlayer(float dt, InputHelper input)
    {
        Vector2 move = Vector2.Zero;
        if (input.Down(Keys.W) || input.Down(Keys.Up)) move.Y -= 1;
        if (input.Down(Keys.S) || input.Down(Keys.Down)) move.Y += 1;
        if (input.Down(Keys.A) || input.Down(Keys.Left)) move.X -= 1;
        if (input.Down(Keys.D) || input.Down(Keys.Right)) move.X += 1;
        if (move != Vector2.Zero)
            move.Normalize();

        // Dash: a quick invulnerable burst with afterimages (space).
        bool wasCooling = _dashCooldown > 0f;
        _dashCooldown -= dt;
        // Recharge complete: a little burst of sparks announces it.
        if (wasCooling && _dashCooldown <= 0f && !_dead)
        {
            SpawnSparks(_playerPos, new Vector2(0f, -1f), PlayerColor);
            SpawnSparks(_playerPos, new Vector2(0.8f, 0.5f), PlayerColor);
            SpawnSparks(_playerPos, new Vector2(-0.8f, 0.5f), PlayerColor);
        }
        if (input.Pressed(Keys.Space) && _dashCooldown <= 0f && _dashTime <= 0f && !_dead)
        {
            Vector2 dir = move != Vector2.Zero
                ? move
                : ScreenToWorld(input.MousePosition) - _playerPos;
            if (dir.LengthSquared() > 1f)
            {
                _dashDir = Vector2.Normalize(dir);
                _dashTime = 0.16f;
                // Dash-cooldown upgrades shave up to 60% off.
                _dashCooldown = Balance.Get("player.dashCooldown") * MathF.Max(0.4f,
                    1f - Skills.Stat(_save, "dashCooldown") - RunStat("dashCooldown"));
                _dashCooldownMax = MathF.Max(0.05f, _dashCooldown);
                _iFrames = MathF.Max(_iFrames, 0.25f);
                _ghostTimer = 0f;
            }
        }

        if (_dashTime > 0f)
        {
            _dashTime -= dt;
            _playerPos += _dashDir * Balance.Get("player.dashSpeed") * dt;
            // Exit the dash already moving in its direction, no hard stop.
            _playerVel = _dashDir * PlayerMoveSpeed;
            _ghostTimer -= dt;
            if (_ghostTimer <= 0f)
            {
                _ghosts.Add((_playerPos, 0f));
                _ghostTimer = 0.03f;
            }
        }
        else
        {
            // Smoothed movement: velocity eases toward the input direction, so
            // starts, stops, and turns glide instead of snapping.
            Vector2 target = move * PlayerMoveSpeed;
            _playerVel = Vector2.Lerp(_playerVel, target, 1f - MathF.Exp(-12f * dt));
            _playerPos += _playerVel * dt;
        }

        Vector2 off = _playerPos - _basePos;
        float dist = off.Length();
        float maxDist = ArenaRadius - PlayerSize;
        if (dist > maxDist)
            _playerPos = _basePos + off / dist * maxDist;

        // The base is solid: the player slides around it, never over it.
        // Also catches dashes that would otherwise tunnel straight through.
        float baseR = BaseSize + PlayerSize;
        if (dist < baseR)
            _playerPos = dist > 0.001f
                ? _basePos + off / dist * baseR
                : _basePos + new Vector2(0f, baseR);

        // Walls are solid for the player too.
        foreach (var poly in _wallPolys)
        {
            Vector2 closest = ClosestOnPoly(_playerPos, poly, out bool inside);
            Vector2 diff = _playerPos - closest;
            float d = diff.Length();
            if (inside && d > 0.001f)
                _playerPos = closest + (closest - _playerPos) / d * PlayerSize;
            else if (!inside && d < PlayerSize && d > 0.001f)
                _playerPos = closest + diff / d * PlayerSize;
        }
    }

    private void UpdateCamera(float dt, InputHelper input)
    {
        Vector2 lead = ScreenToWorld(input.MousePosition) - _playerPos;
        if (lead.LengthSquared() > CameraLeadMax * CameraLeadMax)
            lead = Vector2.Normalize(lead) * CameraLeadMax;
        Vector2 target = _playerPos + lead * CameraLead;
        _cameraPos = Vector2.Lerp(_cameraPos, target, 1f - MathF.Exp(-4f * dt));
    }

    private void UpdateWaves(float dt, InputHelper input)
    {
        if (_phase == WavePhase.Cleared)
        {
            // Space belongs to the dash now — enter or the button starts waves.
            if (input.Pressed(Keys.Enter) || _autoFire ||
                (input.MouseLeftPressed && StartButtonRect.Contains(_menuMouse)))
                BeginWave(_waveIndex + 1);
            return;
        }

        // Each group counts down its own delay, then trickles spawns at its rate.
        bool anySpawning = false;
        foreach (var g in _groups)
        {
            if (g.Queue.Count == 0)
                continue;
            if (g.Delay > 0f)
            {
                g.Delay -= dt;
                if (g.Delay > 0f)
                    continue;
                g.SpawnTimer = 0f;
            }
            anySpawning = true;
            g.SpawnTimer -= dt;
            while (g.SpawnTimer <= 0f && g.Queue.Count > 0 && _enemies.Count < MaxEnemies)
            {
                SpawnEnemy(g.Queue[^1], g);
                g.Queue.RemoveAt(g.Queue.Count - 1);
                g.SpawnTimer += g.Def.SpawnRate;
            }
        }

        if (_phase == WavePhase.Incoming && (anySpawning || _enemies.Count > 0))
            _phase = WavePhase.Running;

        if (_phase == WavePhase.Running && _enemies.Count == 0 && _groups.All(g => g.Queue.Count == 0))
        {
            _phase = WavePhase.Cleared;

            _save.TotalWavesCleared++;   // Kindling's forever-counter

            // Fast Forward's per-cycle record: highest wave beaten on this level.
            int clearedWave = _waveIndex + 1;
            string levelKey = _level?.Name ?? "";
            if (clearedWave > _save.WaveRecords.GetValueOrDefault(levelKey))
                _save.WaveRecords[levelKey] = clearedWave;

            // Wave bonus: the skill tree's share counts toward essence, the
            // ascension tree's (Windfall) share doesn't.
            long bonusMain = (long)Skills.MainStat(_save, "waveShards");
            long bonusAsc = (long)Skills.AscStat(_save, "waveShards");
            if (bonusMain > 0)
                GainShards(bonusMain);
            if (bonusAsc > 0)
                GainShards(bonusAsc, counted: false);

            // Interest on the banked total: same split (Compound Interest vs
            // ascension's Deep Vaults), both computed on the pre-payout bank.
            float intMain = Skills.MainStat(_save, "waveInterest");
            float intAsc = Skills.AscStat(_save, "waveInterest");
            long bank = _save.Shards;
            long gainMain = (long)(bank * intMain);
            long gainAsc = (long)(bank * intAsc);
            if (gainMain > 0)
                GainShards(gainMain);
            if (gainAsc > 0)
                GainShards(gainAsc, counted: false);
            if (gainMain + gainAsc > 0)
                TowerFlash($"interest paid +{gainMain + gainAsc} shards");
            _baseHp = MathF.Min(Skills.BaseMaxHp(_save), _baseHp + Skills.BaseRepairOnClear(_save));

            // Clearing the level's final authored wave completes the level;
            // the first completion of each level earns a core.
            if (!_levelComplete && _waveIndex == (_activeWaves?.Count ?? 1) - 1)
            {
                _levelComplete = true;
                string levelId = _level?.Name ?? "Unknown";
                _coreAwarded = !_save.CompletedLevels.Contains(levelId);
                if (_coreAwarded)
                {
                    _save.CompletedLevels.Add(levelId);
                    // First clear: the standard core plus the level's authored bonus.
                    _save.Cores += 1 + (_level?.BonusCores ?? 0);
                    long bonusShards = _level?.BonusShards ?? 0;
                    if (bonusShards > 0)
                        GainShards(bonusShards);
                    TowerFlash($"first clear! +{1 + (_level?.BonusCores ?? 0)} cores" +
                        (bonusShards > 0 ? $"  +{bonusShards} shards" : ""));
                }
            }

            // Pre-roll the next wave so the intermission can preview it.
            _nextIndex = _waveIndex + 1;
            _nextWave = GetWave(_nextIndex);
            _nextPlan = BuildWavePlan(_nextWave);

            _save.Save();
        }
    }

    private Enemy MakeEnemy(EnemyTypeDef def, Vector2 pos, float? speedOverride = null,
        string typeId = "?", bool elite = false)
    {
        // Elites: 3x health/damage/bounty, 4x shields, a fifth bigger.
        float mult = elite ? 3f : 1f;
        var enemy = new Enemy
        {
            TypeId = typeId,
            Elite = elite,
            Pos = pos,
            Hp = def.Health * mult,
            MaxHp = def.Health * mult,
            Speed = speedOverride ?? def.Speed + (float)_rng.NextDouble() * def.SpeedVariance,
            Size = (def.Size + (float)_rng.NextDouble() * def.SizeVariance) * (elite ? 1.2f : 1f),
            DamageToBase = def.DamageToBase * mult,
            ContactDamage = def.ContactDamage * mult,
            AttackInterval = def.AttackInterval,
            AttackCooldown = def.AttackInterval * 0.4f,
            KnockbackMult = def.Knockback,
            Swerve = def.Swerve,
            WobblePhase = (float)_rng.NextDouble() * MathHelper.TwoPi,
            Boss = def.Boss,
            Kind = EnemyKindOf(def.Shape),
            Bounty = def.Bounty * (elite ? 3 : 1),
            ColorFull = SwarmData.ParseColor(def.ColorFull),
            ColorLow = SwarmData.ParseColor(def.ColorLow),
            Def = def,
            PulseTimer = (float)_rng.NextDouble(),   // desync pulses across the pack
            ShieldHp = def.ShieldDurability * (elite ? 4f : 1f),
            ShieldMax = def.ShieldDurability * (elite ? 4f : 1f),
            SummonTimer = def.SummonInterval * (0.5f + (float)_rng.NextDouble() * 0.5f),
            ShotTimer = def.ShotInterval * (0.5f + (float)_rng.NextDouble() * 0.5f),
        };
        enemy.OrigSize = enemy.Size;
        enemy.SplitStep = def.SplitHpStep * mult;
        enemy.NextSplitHp = def.SplitHpStep > 0f ? enemy.MaxHp - enemy.SplitStep : -1f;
        // Gilded Ones: a lucky few spawn shining and drop multiplied loot.
        enemy.Shiny = PrdRoll("shiny", Skills.Stat(_save, "shinyChance"));
        return enemy;
    }

    private void SpawnEnemy(string type, GroupState group)
    {
        // Positions across the arc use the golden-ratio sequence: each spawn
        // lands in the biggest gap left by the previous ones, so coverage is
        // even but irregular — plain Random clumps, which reads as broken.
        float t = (group.Phase + group.Spawned * 0.6180339887f) % 1f;
        t = MathHelper.Clamp(t + ((float)_rng.NextDouble() - 0.5f) * 0.06f, 0f, 1f);
        group.Spawned++;

        // Compass degrees: 0/360 = top, 90 = right -> world dir (sin, -cos).
        float degrees = group.Direction is float chosen
            ? chosen - group.Def.Spread / 2f + t * group.Def.Spread
            : t * 360f;
        float rad = MathHelper.ToRadians(degrees);
        Vector2 dir = new(MathF.Sin(rad), -MathF.Cos(rad));
        Vector2 pos = _basePos + dir * (ArenaRadius + 220f);
        _enemies.Add(MakeEnemy(_data.Type(type), pos, typeId: type, elite: group.Def.Elite));
    }

    private Vector2 ObstacleCenter(ObstacleDef ob) => _basePos + new Vector2(ob.X, ob.Y);

    private static ShapeKind KindOf(string shape) => shape?.ToLowerInvariant() switch
    {
        "circle" => ShapeKind.Circle,
        "triangle" => ShapeKind.Triangle,
        "hexagon" => ShapeKind.Hexagon,
        _ => ShapeKind.Square,
    };

    /// <summary>Collision polygon approximating a wall shape (world coords).</summary>
    private static Vector2[] ObstaclePoly(ObstacleDef ob, Vector2 c)
    {
        float s = ob.Size;
        switch (KindOf(ob.Shape))
        {
            case ShapeKind.Circle:
            {
                var pts = new Vector2[12];
                for (int i = 0; i < 12; i++)
                {
                    float a = i / 12f * MathHelper.TwoPi;
                    pts[i] = c + new Vector2(MathF.Cos(a), MathF.Sin(a)) * s;
                }
                return pts;
            }
            case ShapeKind.Triangle:
                // Matches the SDF: apex at +y (screen down).
                return new[]
                {
                    c + new Vector2(0f, 1.1547f * s),
                    c + new Vector2(-s, -0.5774f * s),
                    c + new Vector2(s, -0.5774f * s),
                };
            case ShapeKind.Hexagon:
            {
                var pts = new Vector2[6];
                float circum = s * 1.1547f;
                for (int i = 0; i < 6; i++)
                {
                    float a = MathHelper.ToRadians(60f * i + 30f);
                    pts[i] = c + new Vector2(MathF.Cos(a), MathF.Sin(a)) * circum;
                }
                return pts;
            }
            default:
                return new[]
                {
                    c + new Vector2(-s, -s), c + new Vector2(s, -s),
                    c + new Vector2(s, s), c + new Vector2(-s, s),
                };
        }
    }

    private void BuildWallPolys()
    {
        _wallPolys.Clear();
        foreach (var ob in _obstacles)
            _wallPolys.Add(ObstaclePoly(ob, ObstacleCenter(ob)));
        foreach (var poly in _level?.Polygons ?? new List<PolygonDef>())
            if (poly.Points is { Count: >= 3 })
                _wallPolys.Add(poly.Points.Select(p => _basePos + new Vector2(p.X, p.Y)).ToArray());
        // Player-built barricades join the wall union (collision + turret mounts).
        foreach (var t in _towers)
            if (t.Def.Id == "wall")
                _wallPolys.Add(new[]
                {
                    t.Pos + new Vector2(-t.WallHalf, -t.WallHalf), t.Pos + new Vector2(t.WallHalf, -t.WallHalf),
                    t.Pos + new Vector2(t.WallHalf, t.WallHalf), t.Pos + new Vector2(-t.WallHalf, t.WallHalf),
                });
    }

    /// <summary>Barricade half-extent for the next placement (size upgrades).</summary>
    private float WallBlockHalf => Balance.Get("wall.half") * (1f + TowerStat("wallSizeMult"));

    private static bool PointInPoly(Vector2 p, Vector2[] poly)
    {
        bool inside = false;
        for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
        {
            if ((poly[i].Y > p.Y) != (poly[j].Y > p.Y) &&
                p.X < (poly[j].X - poly[i].X) * (p.Y - poly[i].Y) / (poly[j].Y - poly[i].Y) + poly[i].X)
                inside = !inside;
        }
        return inside;
    }

    private static Vector2 ClosestOnPoly(Vector2 p, Vector2[] poly, out bool inside)
    {
        inside = PointInPoly(p, poly);
        float best = float.MaxValue;
        Vector2 bestPt = poly[0];
        for (int i = 0; i < poly.Length; i++)
        {
            Vector2 a = poly[i], b = poly[(i + 1) % poly.Length];
            Vector2 ab = b - a;
            float t = MathHelper.Clamp(Vector2.Dot(p - a, ab) / MathF.Max(ab.LengthSquared(), 0.0001f), 0f, 1f);
            Vector2 q = a + ab * t;
            float d2 = Vector2.DistanceSquared(p, q);
            if (d2 < best)
            {
                best = d2;
                bestPt = q;
            }
        }
        return bestPt;
    }

    private void UpdateEnemies(float dt)
    {
        // Boid steering: separation + alignment + cohesion, plus seeking the
        // base and steering around obstacle squares.
        const float NeighborRadius = 70f;
        const float AlignmentWeight = 0.8f;
        const float CohesionWeight = 0.55f;

        float blend = 1f - MathF.Exp(-3.5f * dt);
        for (int i = 0; i < _enemies.Count; i++)
        {
            var e = _enemies[i];

            // Chill (Cryo/Frosted Rounds): pylon-strength slow, briefly.
            if (e.ChillTime > 0f)
            {
                e.ChillTime -= dt;
                e.SlowFactor = MathF.Min(e.SlowFactor, ChillSlow);
            }
            // Flash Freeze: locked solid entirely.
            if (e.FrozenTime > 0f)
            {
                e.FrozenTime -= dt;
                e.SlowFactor = 0f;
            }

            // O(n^2) neighborhood scan — fine at the current cap; swap in a
            // spatial grid if MaxEnemies ever goes up significantly.
            Vector2 sep = Vector2.Zero;
            Vector2 velSum = Vector2.Zero;
            Vector2 posSum = Vector2.Zero;
            int neighbors = 0;
            for (int j = 0; j < _enemies.Count; j++)
            {
                if (i == j) continue;
                var o = _enemies[j];
                Vector2 diff = e.Pos - o.Pos;
                float d2 = diff.LengthSquared();
                if (d2 >= NeighborRadius * NeighborRadius)
                    continue;
                neighbors++;
                velSum += o.Vel;
                posSum += o.Pos;
                if (d2 > 0.001f && d2 < SeparationRadius * SeparationRadius)
                    sep += diff / d2;
            }

            Vector2 flock = sep * 900f;
            if (neighbors > 0)
            {
                flock += (velSum / neighbors - e.Vel) * AlignmentWeight;
                flock += (posSum / neighbors - e.Pos) * CohesionWeight;
            }

            // Wall avoidance: steer ALONG walls instead of shoving against them.
            // A pure radial push fights the seek force and strands enemies on
            // wall faces; sliding on the tangent walks them around corners.
            Vector2 goalDir = _basePos - e.Pos;
            if (goalDir.LengthSquared() > 1f)
                goalDir.Normalize();
            foreach (var poly in _wallPolys)
            {
                Vector2 closest = ClosestOnPoly(e.Pos, poly, out bool inside);
                Vector2 diff = e.Pos - closest;
                float d = diff.Length();
                float margin = e.Size + 55f;
                if (inside)
                {
                    if (d > 0.01f)
                        flock += (closest - e.Pos) / d * 500f;   // eject toward the surface
                    continue;
                }
                if (d < 0.01f || d >= margin)
                    continue;

                Vector2 normal = diff / d;
                float prox = 1f - d / margin;
                if (Vector2.Dot(goalDir, -normal) > 0f)
                {
                    // Heading into the wall: slide toward whichever side makes
                    // progress toward the base.
                    Vector2 tangent = new(-normal.Y, normal.X);
                    if (Vector2.Dot(tangent, goalDir) < 0f)
                        tangent = -tangent;
                    flock += tangent * e.Speed * 1.4f * prox;
                }
                flock += normal * prox * prox * 260f;   // gentle clearance keeping
            }

            Vector2 toBase = _basePos - e.Pos;
            float distBase = toBase.Length();
            float engageR = BaseSize + e.Size - 4f;

            Vector2 desired;
            if (e.Def is { OrbitRadius: > 0f })
            {
                // Conductor: circle the base at a fixed radius, never engaging.
                Vector2 radial = distBase > 0.01f ? toBase / distBase : Vector2.UnitX;
                Vector2 tangent = new(-radial.Y, radial.X);
                float inward = MathHelper.Clamp((distBase - e.Def.OrbitRadius) / 150f, -1f, 1f);
                desired = (tangent * 0.85f + radial * inward) * (e.Speed * e.SlowFactor) +
                    flock * e.SlowFactor;
            }
            else if (distBase > engageR + 6f)
            {
                // Swervy types weave laterally on approach; the weave fades out
                // near the base so the final attack run is a straight line.
                if (e.Swerve > 0f)
                {
                    float fade = MathHelper.Clamp((distBase - 260f) / 200f, 0f, 1f);
                    if (fade > 0f)
                    {
                        Vector2 perp = new(-goalDir.Y, goalDir.X);
                        float w = MathF.Sin(_runTime * 2.2f + e.WobblePhase) +
                                  0.5f * MathF.Sin(_runTime * 3.7f + e.WobblePhase * 2.1f);
                        flock += perp * w * e.Speed * 0.8f * e.Swerve * fade;
                    }
                }
                desired = toBase / distBase * (e.Speed * e.SlowFactor) + flock * e.SlowFactor;
            }
            else
            {
                desired = sep * 900f;
                if (distBase < engageR - 6f && distBase > 0.01f)
                    desired -= toBase / distBase * 60f;
            }
            e.Vel = Vector2.Lerp(e.Vel, desired, blend);
            e.Pos += e.Vel * dt;
            e.WasSlowed = e.SlowFactor < 0.999f;   // remembered for vulnerability
            e.SlowFactor = 1f;   // stasis/pylons re-apply next frame

            // Hard resolve so fast enemies can't tunnel into walls.
            foreach (var poly in _wallPolys)
            {
                Vector2 closest = ClosestOnPoly(e.Pos, poly, out bool inside);
                Vector2 diff = e.Pos - closest;
                float d = diff.Length();
                if (inside && d > 0.001f)
                    e.Pos = closest + (closest - e.Pos) / d * e.Size;
                else if (!inside && d < e.Size && d > 0.001f)
                    e.Pos = closest + diff / d * e.Size;
            }

            if (e.Hurt > 0f)
                e.Hurt -= dt;
        }
    }

    /// <summary>Awakened Core: the base itself fires at the nearest enemy.
    /// Also applies Chilling Presence, the base's slow aura.</summary>
    private void UpdateBaseGun(float dt)
    {
        // Chilling Presence: enemies near the base wade through syrup.
        float auraR = Skills.Stat(_save, "baseSlowRadius");
        if (auraR > 0f)
        {
            float r = BaseSize + auraR;
            foreach (var e in _enemies)
                if (Vector2.DistanceSquared(e.Pos, _basePos) < r * r)
                    e.SlowFactor = MathF.Min(e.SlowFactor, 0.65f);
        }

        if (Skills.Stat(_save, "awakenedCore") <= 0f)
            return;
        _baseGunCooldown -= dt;
        if (_baseGunCooldown > 0f)
            return;

        float range = Balance.Get("basegun.range") * (1f + Skills.Stat(_save, "coreRangeMult"));
        Enemy target = null;
        float best = range * range;
        foreach (var e in _enemies)
        {
            float d2 = Vector2.DistanceSquared(e.Pos, _basePos);
            if (d2 < best)
            {
                best = d2;
                target = e;
            }
        }
        if (target == null)
        {
            _baseGunCooldown = 0.1f;
            return;
        }
        Vector2 dir = Vector2.Normalize(target.Pos - _basePos);
        _bullets.Add(new Bullet
        {
            Pos = _basePos + dir * (BaseSize + 6f),
            Vel = dir * 480f,
            Life = range / 480f + 0.15f,
            Damage = (Balance.Get("basegun.damage") + Skills.Stat(_save, "coreDamage")) * Skills.GlobalDamageMult(_save),
            Size = 6f,
            HitsLeft = 1,
        });
        _baseGunCooldown = 1f / (Balance.Get("basegun.rate") * (1f + Skills.Stat(_save, "coreRateMult")));
    }

    /// <summary>Momentum stacks alive right now (kills add one for 5s).</summary>
    private int MomentumStacks => Math.Min(20, _momentum.Count);

    private float MomentumMult => 1f + Skills.Stat(_save, "momentum") * MomentumStacks;

    /// <summary>Threat Analysis: damage multiplier vs a type, growing with
    /// lifetime kills of it (value per 100 kills, capped at +100%).</summary>
    private float ThreatBonus(Enemy e)
    {
        float per = Skills.Stat(_save, "threatAnalysis");
        if (per <= 0f)
            return 1f;
        long kills = _save.KillsByType.GetValueOrDefault(e.TypeId);
        return 1f + MathF.Min(1f, per * (kills / 100f));
    }

    /// <summary>Vulnerability multiplier: Melting Point (burning) and Brittle
    /// Cold (slowed) make afflicted enemies take extra damage.</summary>
    private float VulnBonus(Enemy e)
    {
        float mult = 1f;
        if (e.BurnTime > 0f)
            mult += Skills.Stat(_save, "burnVuln");
        if (e.WasSlowed)
            mult += Skills.Stat(_save, "slowVuln");
        return mult;
    }

    /// <summary>Executioner: player hits finish off enemies below the threshold.</summary>
    private void TryExecute(Enemy e)
    {
        float threshold = Skills.Stat(_save, "executioner");
        if (threshold > 0f && e.Hp > 0f && e.Hp <= e.MaxHp * threshold)
        {
            e.Hp = 0f;
            SpawnSparks(e.Pos, new Vector2(0f, -1f), new Color(255, 230, 80));
        }
    }

    private readonly List<Enemy> _spawnBuffer = new();

    /// <summary>Mender heal pulses, jammer pulses, shield regen/reboot, and the
    /// boss behaviors: summoning, splitting, and ranged shots.</summary>
    private void UpdateEnemyAbilities(float dt)
    {
        _spawnBuffer.Clear();
        foreach (var e in _enemies)
        {
            // Shining enemies twinkle: occasional gold sparks.
            if (e.Shiny && _rng.NextDouble() < dt * 1.5)
                SpawnSparks(e.Pos, new Vector2(0f, -1f), new Color(255, 240, 180));

            // Broodmother: periodic litters of lesser enemies.
            if (e.Def is { SummonType.Length: > 0, SummonInterval: > 0f })
            {
                e.SummonTimer -= dt;
                if (e.SummonTimer <= 0f)
                {
                    e.SummonTimer = e.Def.SummonInterval;
                    int count = Math.Max(1, (int)e.Def.SummonCount);
                    for (int s = 0; s < count; s++)
                    {
                        float a = (float)_rng.NextDouble() * MathHelper.TwoPi;
                        _spawnBuffer.Add(MakeEnemy(_data.Type(e.Def.SummonType),
                            e.Pos + new Vector2(MathF.Cos(a), MathF.Sin(a)) * (e.Size + 16f),
                            typeId: e.Def.SummonType));
                    }
                    _rings.Add(new Ring
                    {
                        Pos = e.Pos, Duration = 0.3f, FromSize = e.Size * 0.5f, ToSize = e.Size * 1.8f,
                        Color = e.ColorFull,
                    });
                }
            }

            // Colossus: sheds a child per SplitStep of damage and shrinks.
            if (e.Def is { SplitType.Length: > 0 } && e.SplitStep > 0f)
            {
                while (e.Hp > 0f && e.NextSplitHp >= 0f && e.Hp <= e.NextSplitHp)
                {
                    e.NextSplitHp -= e.SplitStep;
                    float a = (float)_rng.NextDouble() * MathHelper.TwoPi;
                    Vector2 fling = new(MathF.Cos(a), MathF.Sin(a));
                    // Shed children are EJECTED: launched outward hard, then the
                    // boid steering reels them back into the fight.
                    var child = MakeEnemy(_data.Type(e.Def.SplitType),
                        e.Pos + fling * (e.Size + 10f), typeId: e.Def.SplitType);
                    child.Vel = fling * (280f + (float)_rng.NextDouble() * 240f);
                    _spawnBuffer.Add(child);
                    SpawnSparks(child.Pos, fling, e.ColorLow);
                    _rings.Add(new Ring
                    {
                        Pos = e.Pos, Duration = 0.25f, FromSize = e.Size, ToSize = e.Size * 1.5f,
                        Color = e.ColorLow,
                    });
                }
                e.Size = e.OrigSize * (0.45f + 0.55f * MathHelper.Clamp(e.Hp / e.MaxHp, 0f, 1f));
            }

            // Anthem: ranged bolts at whichever target is closer, player or base.
            if (e.Def is { ShotInterval: > 0f, ShotDamage: > 0f })
            {
                e.ShotTimer -= dt;
                if (e.ShotTimer <= 0f && !_dead)
                {
                    Vector2 target = Vector2.DistanceSquared(e.Pos, _playerPos) <
                        Vector2.DistanceSquared(e.Pos, _basePos) ? _playerPos : _basePos;
                    float d = Vector2.Distance(e.Pos, target);
                    if (d < e.Def.ShotRange && d > 1f)
                    {
                        e.ShotTimer = e.Def.ShotInterval;
                        Vector2 dir = (target - e.Pos) / d;
                        _enemyShots.Add(new Bullet
                        {
                            Pos = e.Pos + dir * (e.Size + 6f),
                            Vel = dir * e.Def.ShotSpeed,
                            Life = e.Def.ShotRange / e.Def.ShotSpeed + 0.25f,
                            Damage = e.Def.ShotDamage * (e.Elite ? 3f : 1f),
                            Size = 5f,
                        });
                    }
                    else
                    {
                        e.ShotTimer = 0.2f;
                    }
                }
            }

            // Burning: one damage tick per second until the fire goes out.
            if (e.BurnTime > 0f)
            {
                e.BurnTime -= dt;
                e.BurnTick += dt;
                if (e.BurnTick >= 1f)
                {
                    e.BurnTick -= 1f;
                    e.Hp -= (Balance.Get("flamer.tick") + TowerStat("flameDamage")) *
                        Skills.GlobalDamageMult(_save) * VulnBonus(e) * ResonanceMult() * GuardMult(e);
                    e.Hurt = 0.1f;
                    SpawnSparks(e.Pos, new Vector2(0f, -1f), FlameColor);
                }
            }

            // Shields trickle back while up; once broken they reboot to full
            // after ShieldReboot seconds (0 = stays broken).
            if (e.Def is { ShieldArc: > 0f } && e.ShieldMax > 0f)
            {
                if (e.ShieldHp <= 0f)
                {
                    e.ShieldDown += dt;
                    if (e.Def.ShieldReboot > 0f && e.ShieldDown >= e.Def.ShieldReboot)
                    {
                        e.ShieldHp = e.ShieldMax;
                        e.ShieldDown = 0f;
                        _rings.Add(new Ring
                        {
                            Pos = e.Pos, Duration = 0.3f, FromSize = e.Size * 2f, ToSize = e.Size + 9f,
                            Color = ShieldColor,
                        });
                    }
                }
                else if (e.Def.ShieldRegen > 0f)
                {
                    e.ShieldHp = MathF.Min(e.ShieldMax,
                        e.ShieldHp + e.Def.ShieldRegen * dt);
                }
            }
        }

        foreach (var e in _enemies)
        {
            var d = e.Def;
            if (d == null || (d.HealRadius <= 0f && d.JamRadius <= 0f))
                continue;
            // Overload Protocol: disrupted utility stays dark until it recovers.
            if (e.UtilityDisabled > 0f)
            {
                e.UtilityDisabled -= dt;
                continue;
            }

            e.PulseTimer -= dt;
            if (e.PulseTimer > 0f)
                continue;

            if (d.HealRadius > 0f)
            {
                e.PulseTimer = d.HealInterval;
                float r2 = d.HealRadius * d.HealRadius;
                foreach (var o in _enemies)
                {
                    if (o == e || o.Hp >= o.MaxHp || o.Hp <= 0f)
                        continue;
                    if (Vector2.DistanceSquared(o.Pos, e.Pos) >= r2)
                        continue;
                    o.Hp = MathF.Min(o.MaxHp, o.Hp + d.HealAmount);
                    _rings.Add(new Ring
                    {
                        Pos = o.Pos, Duration = 0.25f, FromSize = o.Size * 1.6f, ToSize = o.Size * 0.5f,
                        Color = HealColor,
                    });
                }
                _rings.Add(new Ring
                {
                    Pos = e.Pos, Duration = 0.45f, FromSize = e.Size, ToSize = d.HealRadius,
                    Color = HealColor,
                });
            }

            if (d.JamRadius > 0f)
            {
                e.PulseTimer = d.JamInterval;
                float r2 = d.JamRadius * d.JamRadius;
                bool jammed = false;
                foreach (var t in _towers)
                {
                    if (Vector2.DistanceSquared(t.Pos, e.Pos) >= r2)
                        continue;
                    t.JamTime = MathF.Max(t.JamTime, d.JamDuration);
                    jammed = true;
                }
                _rings.Add(new Ring
                {
                    Pos = e.Pos, Duration = 0.4f, FromSize = e.Size, ToSize = d.JamRadius,
                    Color = JamColor,
                });
                if (jammed)
                    AddRipple(e.Pos, 0.35f);
            }
        }

        // Boss summons/splits land after iteration, capped by the enemy limit.
        foreach (var spawn in _spawnBuffer)
        {
            if (_enemies.Count >= MaxEnemies)
                break;
            _enemies.Add(spawn);
        }
        _spawnBuffer.Clear();
    }

    /// <summary>Hostile bolts (Anthem etc.): blocked by walls, hurt the player
    /// or chew the base on contact.</summary>
    private void UpdateEnemyShots(float dt)
    {
        for (int i = _enemyShots.Count - 1; i >= 0; i--)
        {
            var b = _enemyShots[i];
            b.Pos += b.Vel * dt;
            b.Life -= dt;
            bool remove = b.Life <= 0f;

            // Player walls and level walls both stop hostile fire.
            if (!remove)
            {
                bool inWall = _wallPolys.Any(p => PointInPoly(b.Pos, p));
                if (b.WallImmune)
                {
                    b.WallImmune = inWall;
                }
                else if (inWall)
                {
                    SpawnSparks(b.Pos, -Vector2.Normalize(b.Vel), ShieldColor);
                    remove = true;
                }
            }

            if (!remove && !_dead && _iFrames <= 0f &&
                Vector2.DistanceSquared(b.Pos, _playerPos) < (PlayerSize + b.Size) * (PlayerSize + b.Size))
            {
                _hp -= b.Damage;
                _iFrames = 0.5f;
                _rings.Add(new Ring
                {
                    Pos = _playerPos, Duration = 0.3f, FromSize = PlayerSize, ToSize = PlayerSize * 3f,
                    Color = DangerColor,
                });
                if (_hp <= 0f)
                    EndRun("SHOT DOWN");
                remove = true;
            }

            if (!remove &&
                Vector2.DistanceSquared(b.Pos, _basePos) < (BaseSize + b.Size) * (BaseSize + b.Size))
            {
                _baseHp -= b.Damage;
                _rings.Add(new Ring
                {
                    Pos = b.Pos, Duration = 0.25f, FromSize = 8f, ToSize = 30f,
                    Color = DangerColor,
                });
                if (_baseHp <= 0f)
                {
                    _baseHp = 0f;
                    EndRun("THE BASE WAS DESTROYED");
                }
                remove = true;
            }

            if (remove)
                _enemyShots.RemoveAt(i);
        }
    }

    // ---------------------------------------------------------------- towers

    private void TowerFlash(string message)
    {
        _towerFlash = message;
        _towerFlashTime = 1.8f;
    }

    private static TowerDef TowerById(string id) => TowerDefs.First(d => d.Id == id);

    // ------------------------------------------------------------ choose-3 draft

    private Rectangle DraftRect(int i, int count)
    {
        // Tall portrait cards with breathing room between them.
        const int W = 180, Gap = 34, H = 210;
        int total = count * (W + Gap) - Gap;
        return new Rectangle((Ctx.Width - total) / 2 + i * (W + Gap), 250, W, H);
    }

    public static Color RarityColor(string rarity) => rarity switch
    {
        "legendary" => new Color(255, 200, 40),
        "epic" => new Color(255, 40, 200),
        "rare" => new Color(0, 240, 255),
        _ => new Color(150, 160, 200),
    };

    // Commons always roll; higher tiers need their tree unlock, then "luck"
    // improves the odds.
    private float PerkWeight(PerkDef p, float luck) => p.Rarity switch
    {
        "legendary" => Skills.Stat(_save, "unlockLegendary") > 0f ? 2.5f * (1f + 0.4f * luck) : 0f,
        "epic" => Skills.Stat(_save, "unlockEpic") > 0f ? 7f * (1f + 0.35f * luck) : 0f,
        "rare" => Skills.Stat(_save, "unlockRare") > 0f ? 22f * (1f + 0.3f * luck) : 0f,
        _ => 100f,
    };

    private void OpenDraft()
    {
        _draftRerolls = (int)Skills.Stat(_save, "rerolls");
        RollDraft();
        if (_draftOptions.Count > 0)
            _draftOpen = true;
    }

    /// <summary>Arsenal unlock: pick a run-defining weapon before wave 1.</summary>
    private void OpenLoadoutDraft()
    {
        var weapons = Perks.All
            .Where(p => p.Enabled && p.Pool == "start")
            .OrderBy(_ => _rng.Next())
            .Take(3)
            .ToList();
        if (weapons.Count == 0)
            return;
        _draftOptions.Clear();
        _draftOptions.AddRange(weapons);
        _draftSel = 0;
        _draftRerolls = 0;   // the weapon choice can't be rerolled
        _draftIsLoadout = true;
        _draftOpen = true;
    }

    private void RollDraft()
    {
        float luck = Skills.Stat(_save, "luck");
        var pool = WavePool(luck);
        _draftOptions.Clear();
        _draftSel = 0;

        int count = 3 + (int)Skills.Stat(_save, "choices");
        for (int i = 0; i < count && pool.Count > 0; i++)
        {
            float total = pool.Sum(p => PerkWeight(p, luck));
            float roll = (float)_rng.NextDouble() * total;
            PerkDef picked = pool[^1];
            foreach (var p in pool)
            {
                roll -= PerkWeight(p, luck);
                if (roll <= 0f)
                {
                    picked = p;
                    break;
                }
            }
            _draftOptions.Add(picked);
            pool.Remove(picked);
        }
    }

    /// <summary>The filtered wave-draft pool (Curated Pool bans included).</summary>
    private List<PerkDef> WavePool(float luck) => Perks.All
        .Where(p => p.Enabled &&
                    (p.Pool is null or "wave") &&
                    !_save.BannedCards.Contains(p.Id) &&
                    (string.IsNullOrEmpty(p.UnlockKey) || Skills.Stat(_save, p.UnlockKey) > 0f) &&
                    (string.IsNullOrEmpty(p.RequiresPerk) || RunStat(p.RequiresPerk) > 0f) &&
                    !(p.OneTime && _runPerkCounts.GetValueOrDefault(p.Id) > 0) &&
                    PerkWeight(p, luck) > 0f)
        .ToList();

    /// <summary>Curated Pool: ban slots left (capacity minus lifetime bans).</summary>
    private int BanSlotsLeft =>
        (int)Skills.Stat(_save, "banSlots") - _save.BannedCards.Count;

    /// <summary>Ban a drafted card forever and refill its slot from the pool.</summary>
    private void BanCard(int index)
    {
        var perk = _draftOptions[index];
        _save.BannedCards.Add(perk.Id);
        _save.Save();

        float luck = Skills.Stat(_save, "luck");
        var pool = WavePool(luck).Where(p => !_draftOptions.Contains(p)).ToList();
        if (pool.Count > 0)
        {
            float total = pool.Sum(p => PerkWeight(p, luck));
            float roll = (float)_rng.NextDouble() * total;
            PerkDef picked = pool[^1];
            foreach (var p in pool)
            {
                roll -= PerkWeight(p, luck);
                if (roll <= 0f)
                {
                    picked = p;
                    break;
                }
            }
            _draftOptions[index] = picked;
        }
        else
        {
            _draftOptions.RemoveAt(index);
            if (_draftOptions.Count == 0)
                _draftOpen = false;
        }
        _draftSel = Math.Clamp(_draftSel, 0, Math.Max(0, _draftOptions.Count - 1));
        TowerFlash($"{perk.Name} banned from the pool ({BanSlotsLeft} bans left)");
    }

    private Rectangle BanRect(int i, int count)
    {
        var card = DraftRect(i, count);
        return new Rectangle(card.X + 4, card.Bottom + 6, card.Width - 8, 22);
    }

    private void UpdateDraft(InputHelper input)
    {
        int count = _draftOptions.Count;
        if (input.Pressed(Keys.Left)) _draftSel = (_draftSel + count - 1) % count;
        if (input.Pressed(Keys.Right)) _draftSel = (_draftSel + 1) % count;

        bool canBan = !_draftIsLoadout && BanSlotsLeft > 0;
        for (int i = 0; i < count; i++)
        {
            if (canBan && input.MouseLeftPressed && BanRect(i, count).Contains(_menuMouse))
            {
                BanCard(i);
                return;
            }
            if (!DraftRect(i, count).Contains(_menuMouse))
                continue;
            _draftSel = i;
            if (input.MouseLeftPressed)
                ApplyPerk(_draftOptions[i]);
        }
        if (input.Pressed(Keys.Enter) || input.Pressed(Keys.Space))
            ApplyPerk(_draftOptions[_draftSel]);
        if (input.Pressed(Keys.B) && canBan)
        {
            BanCard(_draftSel);
            return;
        }
        if (input.Pressed(Keys.R) && _draftRerolls > 0 && !_draftIsLoadout)
        {
            _draftRerolls--;
            RollDraft();
        }
    }

    private void ApplyPerk(PerkDef perk)
    {
        // Echo Draft: the first wave-draft pick of the run lands twice.
        int times = 1;
        if (_draftOpen && !_draftIsLoadout && !_echoUsed &&
            Skills.Stat(_save, "echoDraft") > 0f)
        {
            times = 2;
            _echoUsed = true;
        }

        if (perk.Effects != null)
        {
            for (int rep = 0; rep < times; rep++)
            {
                foreach (var kv in perk.Effects)
                {
                    _runPerks[kv.Key] = RunStat(kv.Key) + kv.Value;
                    if (kv.Key == "maxHp")
                        _hp += kv.Value;   // max hp perks heal what they add
                }
            }
            TowerFlash(times > 1
                ? $"{perk.Name} ECHOED: {perk.Desc} x2"
                : $"{perk.Name}: {perk.Desc}");
        }
        _runPerkCounts[perk.Id] = _runPerkCounts.GetValueOrDefault(perk.Id) + times;
        _draftOpen = false;
        _draftIsLoadout = false;
    }

    // ----------------------------------------------------- card tester (`cards`)

    private const int CardTestVisible = 18;

    private Rectangle CardTestRowRect(int visIndex, int lh) =>
        new(50, 96 + visIndex * (lh + 8), 680, lh + 6);

    private void UpdateCardTest(InputHelper input)
    {
        var all = Perks.All;
        if (all.Count == 0)
        {
            _cardTestOpen = false;
            return;
        }

        if (input.Pressed(Keys.Up)) _cardTestSel = (_cardTestSel + all.Count - 1) % all.Count;
        if (input.Pressed(Keys.Down)) _cardTestSel = (_cardTestSel + 1) % all.Count;
        if (input.ScrollDelta != 0)
            _cardTestScroll -= Math.Sign(input.ScrollDelta) * 3;
        _cardTestScroll = Math.Clamp(_cardTestScroll, 0, Math.Max(0, all.Count - CardTestVisible));

        // Keep the keyboard selection on screen.
        if (_cardTestSel < _cardTestScroll) _cardTestScroll = _cardTestSel;
        if (_cardTestSel >= _cardTestScroll + CardTestVisible) _cardTestScroll = _cardTestSel - CardTestVisible + 1;

        int lh = Ctx.Font.LineSpacing;
        for (int vis = 0; vis < CardTestVisible; vis++)
        {
            int i = _cardTestScroll + vis;
            if (i >= all.Count)
                break;
            if (!CardTestRowRect(vis, lh).Contains(_menuMouse))
                continue;
            _cardTestSel = i;
            if (input.MouseLeftPressed)
                ApplyPerk(all[i]);
            if (input.MouseRightPressed)
                RemovePerk(all[i]);
        }

        if (input.Pressed(Keys.Enter)) ApplyPerk(all[_cardTestSel]);
        if (input.Pressed(Keys.Back) || input.Pressed(Keys.Delete)) RemovePerk(all[_cardTestSel]);
    }

    private void DrawCardTest(SpriteBatch sb)
    {
        var font = Ctx.Font;
        var pixel = Ctx.Pixel;
        int lh = font.LineSpacing;
        var all = Perks.All;

        sb.Draw(pixel, new Rectangle(0, 0, Ctx.Width, Ctx.Height), Color.FromNonPremultiplied(4, 2, 12, 235));
        sb.DrawString(font, "CARD TESTER", new Vector2(50, 24), Color.White, 0f, Vector2.Zero, 1.4f, SpriteEffects.None, 0f);
        sb.DrawString(font, "run-only: effects reset on a new run", new Vector2(50, 24 + lh + 12), Dim);

        for (int vis = 0; vis < CardTestVisible; vis++)
        {
            int i = _cardTestScroll + vis;
            if (i >= all.Count)
                break;
            var perk = all[i];
            var rect = CardTestRowRect(vis, lh);
            bool sel = i == _cardTestSel;
            int taken = _runPerkCounts.GetValueOrDefault(perk.Id);

            if (sel)
                sb.Draw(pixel, rect, Color.FromNonPremultiplied(30, 24, 60, 220));
            var rc = RarityColor(perk.Rarity);
            sb.DrawString(font, sel ? ">" : " ", new Vector2(rect.X + 4, rect.Y + 3), Color.White);
            sb.DrawString(font, perk.Name, new Vector2(rect.X + 22, rect.Y + 3), perk.Enabled ? rc : Faint);
            sb.DrawString(font, perk.Desc, new Vector2(rect.X + 220, rect.Y + 3), sel ? new Color(190, 210, 255) : Dim);
            if (taken > 0)
                sb.DrawString(font, $"x{taken}", new Vector2(rect.Right - 70, rect.Y + 3), Color.White);
            if (perk.OneTime)
                sb.DrawString(font, "1x", new Vector2(rect.Right - 34, rect.Y + 3),
                    taken > 0 ? new Color(255, 90, 130) : Faint);
        }
        if (all.Count > CardTestVisible)
            sb.DrawString(font, $"wheel: scroll ({_cardTestScroll + 1}-{Math.Min(all.Count, _cardTestScroll + CardTestVisible)}/{all.Count})",
                new Vector2(50, CardTestRowRect(CardTestVisible, lh).Y + 4), Faint);

        // Active run-stat totals so effects are visible at a glance.
        int rx = Ctx.Width - 330;
        sb.DrawString(font, "ACTIVE RUN STATS", new Vector2(rx, 96), Cyan);
        if (_runPerks.Count == 0)
            sb.DrawString(font, "none", new Vector2(rx, 96 + lh + 6), Faint);
        int statLine = 0;
        foreach (var kv in _runPerks)
            sb.DrawString(font, $"{kv.Key}  {kv.Value:0.##}", new Vector2(rx, 96 + (++statLine) * (lh + 4) + 2), Dim);

        CenterText(sb, "LMB/enter: add   RMB/backspace: remove   1x = one-time card   esc: close",
            Ctx.Height - lh - 16, Dim);
    }

    /// <summary>Card tester: undo one stack of a perk taken this run.</summary>
    private void RemovePerk(PerkDef perk)
    {
        int count = _runPerkCounts.GetValueOrDefault(perk.Id);
        if (count <= 0)
            return;
        if (count == 1) _runPerkCounts.Remove(perk.Id);
        else _runPerkCounts[perk.Id] = count - 1;

        if (perk.Effects == null)
            return;
        foreach (var kv in perk.Effects)
        {
            float left = RunStat(kv.Key) - kv.Value;
            if (MathF.Abs(left) < 0.0001f) _runPerks.Remove(kv.Key);
            else _runPerks[kv.Key] = left;
        }
        _hp = MathF.Min(_hp, PlayerMaxHp);
    }

    private bool AnyTowerUnlocked =>
        _debugTowers || TowerDefs.Any(d => Skills.TowerUnlocked(_save, d.UnlockKey));

    private List<TowerDef> UnlockedTowers() =>
        // --build all: show the whole roster so the bar layout can be checked.
        _debugAllTowers ? TowerDefs.ToList() : TowerDefs.Where(d => TowerCap(d) > 0).ToList();

    private bool _debugAllTowers;

    /// <summary>Harness: pretend every tower is unlocked (build bar layout).</summary>
    public void DebugAllTowers() => _debugAllTowers = true;

    private const int BuildSlotW = 200, BuildSlotH = 88, BuildSlotGap = 10;

    /// <summary>Slots that fit across the screen; the bar wraps past that so a
    /// full roster never runs off the edge.</summary>
    private int BuildPerRow =>
        Math.Max(1, (Ctx.Width - 30 + BuildSlotGap) / (BuildSlotW + BuildSlotGap));

    private int BuildRowCount(int count) =>
        Math.Max(1, (count + BuildPerRow - 1) / BuildPerRow);

    /// <summary>Total height the bar occupies, for mouse hit testing.</summary>
    private int BuildBarHeight(int count) =>
        BuildRowCount(count) * (BuildSlotH + BuildSlotGap) - BuildSlotGap;

    private Rectangle BuildBarSlot(int i, int count)
    {
        int perRow = BuildPerRow;
        int rows = BuildRowCount(count);
        int row = i / perRow;
        int col = i % perRow;
        int inRow = Math.Min(perRow, count - row * perRow);   // last row centres
        int total = inRow * BuildSlotW + (inRow - 1) * BuildSlotGap;
        int x = (Ctx.Width - total) / 2 + col * (BuildSlotW + BuildSlotGap);
        int y = Ctx.Height - 8 - (rows - row) * (BuildSlotH + BuildSlotGap) + BuildSlotGap;
        return new Rectangle(x, y, BuildSlotW, BuildSlotH);
    }

    private void UpdateBuildMode(float dt, InputHelper input)
    {
        // Enter starts the next wave straight from build mode.
        if (input.Pressed(Keys.Enter) && _phase == WavePhase.Cleared)
        {
            BeginWave(_waveIndex + 1);
            return;
        }

        // Pan: WASD/arrows or middle-mouse drag.
        Vector2 move = Vector2.Zero;
        if (input.Down(Keys.W) || input.Down(Keys.Up)) move.Y -= 1;
        if (input.Down(Keys.S) || input.Down(Keys.Down)) move.Y += 1;
        if (input.Down(Keys.A) || input.Down(Keys.Left)) move.X -= 1;
        if (input.Down(Keys.D) || input.Down(Keys.Right)) move.X += 1;
        _buildCamera += move * 620f * dt;

        if (input.MouseMiddleDown)
        {
            if (!_buildDragging)
            {
                _buildDragging = true;
                _buildDragMouse = _menuMouse;
                _buildDragCam = _buildCamera;
            }
            _buildCamera = _buildDragCam - (_menuMouse - _buildDragMouse);
        }
        else
        {
            _buildDragging = false;
        }
        _buildCamera.X = MathHelper.Clamp(_buildCamera.X, _basePos.X - ArenaRadius - 200, _basePos.X + ArenaRadius + 200);
        _buildCamera.Y = MathHelper.Clamp(_buildCamera.Y, _basePos.Y - ArenaRadius - 200, _basePos.Y + ArenaRadius + 200);

        Vector2 world = ScreenToWorld(input.MousePosition);
        _placeGhostPos = world;

        // Re-aiming an existing turret: next click drops its new marker.
        if (_aimingTower != null)
        {
            if (input.MouseRightPressed)
            {
                _aimingTower = null;
                return;
            }
            if (input.MouseLeftPressed)
            {
                Vector2 aim = world - _aimingTower.Pos;
                if (aim.LengthSquared() > 4f)
                    _aimingTower.Facing = MathF.Atan2(aim.Y, aim.X);
                TowerFlash($"{_aimingTower.Def.Name} re-aimed");
                _aimingTower = null;
            }
            return;
        }

        if (input.MouseRightPressed)
        {
            if (_aimingFacing)
                _aimingFacing = false;
            else if (_placing != null)
                _placing = null;
            else
            {
                var hit = TowerAt(world);
                if (hit != null)
                {
                    _towers.Remove(hit);
                    if (hit.Def.Id == "wall")
                        BuildWallPolys();
                    TowerFlash($"{hit.Def.Name} removed");
                }
            }
            return;
        }

        if (!input.MouseLeftPressed)
            return;

        // Clicks on the bottom bar select a tower.
        var unlocked = UnlockedTowers();
        if (_menuMouse.Y >= Ctx.Height - BuildBarHeight(unlocked.Count) - 12)
        {
            for (int i = 0; i < unlocked.Count; i++)
            {
                if (BuildBarSlot(i, unlocked.Count).Contains(_menuMouse))
                {
                    _placing = unlocked[i];
                    _aimingFacing = false;
                }
            }
            return;
        }

        // With nothing selected, clicking a directional turret adjusts its aim.
        if (_placing == null)
        {
            var hit = TowerAt(world);
            if (hit != null && hit.Def.ConeDegrees > 0f)
            {
                _aimingTower = hit;
                TowerFlash($"aiming {hit.Def.Name} - click the new marker");
            }
            return;
        }

        if (_aimingFacing)
        {
            // Second click: the marker the tower points toward.
            Vector2 aim = world - _pendingPos;
            PlaceTower(_placing, _pendingPos,
                aim.LengthSquared() > 4f ? MathF.Atan2(aim.Y, aim.X) : 0f);
        }
        else if (TowerPlaced(_placing) >= TowerCap(_placing))
        {
            TowerFlash($"all {_placing.Name}s deployed ({TowerPlaced(_placing)}/{TowerCap(_placing)})");
        }
        else if (!TowerPlacementValid(_placing, world))
        {
            TowerFlash(_placing.Id is "wall" or "pylon" or "depot"
                ? $"{_placing.Name.ToLowerInvariant()}s need open ground inside the arena"
                : "turrets must sit fully on a wall");
        }
        else if (_placing.ConeDegrees > 0f)
        {
            _pendingPos = world;   // directional tower: aim with the marker next
            _aimingFacing = true;
        }
        else
        {
            PlaceTower(_placing, world, 0f);
        }
    }

    private Tower TowerAt(Vector2 world) =>
        _towers.FirstOrDefault(t =>
            Vector2.Distance(t.Pos, world) < MathF.Max(20f, t.WallHalf));

    private void PlaceTower(TowerDef def, Vector2 pos, float facing)
    {
        _towers.Add(new Tower
        {
            Def = def, Pos = pos, Facing = facing,
            WallHalf = def.Id == "wall" ? WallBlockHalf : 0f,
        });
        if (def.Id == "wall")
            BuildWallPolys();   // barricades join the collision/render union now
        _aimingFacing = false;   // keep the tower selected for repeat placement
        TowerFlash($"{def.Name} online ({TowerPlaced(def)}/{TowerCap(def)})");
    }

    private const float TurretFootprint = 14f;

    /// <summary>True if the full footprint circle sits on the wall union.
    /// Sampled around the rim so turrets can straddle merged wall shapes.</summary>
    private bool FootprintOnWalls(Vector2 pos, float radius)
    {
        if (!_wallPolys.Any(p => PointInPoly(pos, p)))
            return false;
        for (int i = 0; i < 8; i++)
        {
            float a = i / 8f * MathHelper.TwoPi;
            Vector2 sample = pos + new Vector2(MathF.Cos(a), MathF.Sin(a)) * radius;
            if (!_wallPolys.Any(p => PointInPoly(sample, p)))
                return false;
        }
        return true;
    }

    private bool TowerPlacementValid(TowerDef def, Vector2 pos)
    {
        foreach (var t in _towers)
            if (Vector2.Distance(t.Pos, pos) < 36f)
                return false;
        if (def?.Id is "wall" or "pylon" or "depot")
        {
            // Ground buildables: inside the arena, clear of the base, and not
            // inside an existing wall (butting up against one is fine).
            float half = def.Id == "wall" ? WallBlockHalf : 18f;
            if (Vector2.Distance(pos, _basePos) < BaseSize + half + 24f)
                return false;
            if (Vector2.Distance(pos, _basePos) > ArenaRadius)
                return false;
            return !_wallPolys.Any(p => PointInPoly(pos, p));
        }
        return FootprintOnWalls(pos, TurretFootprint);
    }

    /// <summary>Nearest forward intersection of a ray with a wall edge, with
    /// the surface normal flipped to oppose the ray (for reflection).</summary>
    private bool RayWallHit(Vector2 origin, Vector2 dir, float maxLen, out float tHit, out Vector2 normal)
    {
        tHit = float.MaxValue;
        normal = Vector2.Zero;
        foreach (var poly in _wallPolys)
        {
            for (int i = 0; i < poly.Length; i++)
            {
                Vector2 a = poly[i], b = poly[(i + 1) % poly.Length];
                Vector2 edge = b - a;
                float denom = dir.X * edge.Y - dir.Y * edge.X;
                if (MathF.Abs(denom) < 0.0001f)
                    continue;
                Vector2 ao = a - origin;
                float t = (ao.X * edge.Y - ao.Y * edge.X) / denom;
                float s = (ao.X * dir.Y - ao.Y * dir.X) / denom;
                if (t < 0.5f || t > maxLen || s < 0f || s > 1f || t >= tHit)
                    continue;
                tHit = t;
                Vector2 n = Vector2.Normalize(new Vector2(-edge.Y, edge.X));
                if (Vector2.Dot(n, dir) > 0f)
                    n = -n;
                normal = n;
            }
        }
        return tHit < float.MaxValue;
    }

    private void UpdateMortarShells(float dt)
    {
        for (int i = _mortars.Count - 1; i >= 0; i--)
        {
            var m = _mortars[i];
            m.T += dt / m.Duration;
            if (m.T < 1f)
                continue;
            _mortars.RemoveAt(i);

            // Impact: full damage across the blast, walls irrelevant. Cascade
            // generations arrive with halved Power (damage + radius shrink).
            float power = m.Power;
            float radius = (Balance.Get("mortar.blast") + TowerStat("mortarRadius")) *
                (0.55f + 0.45f * power);
            float dmg = (Balance.Get("mortar.damage") + TowerStat("mortarDamage")) *
                Skills.GlobalDamageMult(_save) * ResonanceMult() * power;
            foreach (var e in _enemies)
            {
                Vector2 away = e.Pos - m.To;
                float d = away.Length();
                if (d >= radius + e.Size)
                    continue;
                e.Hp -= dmg * VulnBonus(e) * GuardMult(e);
                e.Hurt = 0.15f;
                if (d > 0.01f)
                    e.Vel += away / d * 240f * e.KnockbackMult;
                if (RunStat("cryoRounds") > 0f)
                    e.ChillTime = MathF.Max(e.ChillTime, 0.8f);
            }

            // Shrapnel Shells (cores): the blast sprays radial fragments,
            // scaled down alongside cascade power.
            if (TowerStat("mortarShrapnel") > 0f)
            {
                for (int s = 0; s < 8; s++)
                {
                    float a = s / 8f * MathHelper.TwoPi + (float)_rng.NextDouble() * 0.4f;
                    Vector2 sd = new(MathF.Cos(a), MathF.Sin(a));
                    _bullets.Add(new Bullet
                    {
                        Pos = m.To + sd * 6f, Vel = sd * 380f,
                        Life = 0.3f,
                        Damage = dmg * 0.4f,
                        Size = 3f, HitsLeft = 1,
                    });
                }
            }

            // Chain Detonation (cores): a chance to cascade into a smaller
            // blast nearby, which can itself cascade again.
            if (power > 0.15f && PrdRoll("cascade", TowerStat("mortarCascade")))
            {
                float ca = (float)_rng.NextDouble() * MathHelper.TwoPi;
                float cd = 60f + (float)_rng.NextDouble() * 80f;
                _mortars.Add(new MortarShell
                {
                    From = m.To,
                    To = m.To + new Vector2(MathF.Cos(ca), MathF.Sin(ca)) * cd,
                    Duration = 0.45f,
                    Power = power * 0.5f,
                });
            }

            _rings.Add(new Ring
            {
                Pos = m.To, Duration = 0.35f, FromSize = 16f, ToSize = radius,
                Color = new Color(160, 210, 90),
            });
            SpawnSparks(m.To, new Vector2(0f, -1f), new Color(160, 210, 90));
            AddRipple(m.To, 0.6f * power);
            _wallSurge = MathF.Min(1f, _wallSurge + 0.25f);
        }
    }

    private void UpdateTowers(float dt)
    {
        UpdateMortarShells(dt);
        _beamSegs.Clear();

        for (int i = _bolts.Count - 1; i >= 0; i--)
        {
            _bolts[i].Age += dt;
            if (_bolts[i].Age > 0.18f)
                _bolts.RemoveAt(i);
        }

        foreach (var t in _towers)
        {
            t.Anim += dt;
            t.Cooldown -= dt;
            if (t.JamTime > 0f)
            {
                t.JamTime -= dt;
                continue;   // jammed by a pulse: fully offline until it wears off
            }
            switch (t.Def.Id)
            {
                case "machinegun":
                {
                    if (t.Cooldown > 0f)
                        break;
                    // Fires only inside the aimed cone; tree upgrades feed in here.
                    float range = EffectiveRange(t.Def);
                    Enemy target = null;
                    float best = range * range;
                    float coneHalf = MathHelper.ToRadians(EffectiveCone(t.Def) / 2f);
                    foreach (var e in _enemies)
                    {
                        Vector2 to = e.Pos - t.Pos;
                        float d2 = to.LengthSquared();
                        if (d2 >= best)
                            continue;
                        if (MathF.Abs(MathHelper.WrapAngle(MathF.Atan2(to.Y, to.X) - t.Facing)) > coneHalf)
                            continue;
                        best = d2;
                        target = e;
                    }
                    if (target == null)
                        break;
                    Vector2 dir = Vector2.Normalize(target.Pos - t.Pos);
                    // Railshot (cores): bullets punch through everything.
                    int hits = TowerStat("mgPiercing") > 0f ? 99 : 1 + (int)TowerStat("mgPierce");
                    void FireMg(Vector2 d) => _bullets.Add(new Bullet
                    {
                        Pos = t.Pos + d * 16f, Vel = d * 560f,
                        Life = range / 560f + 0.15f,
                        Damage = (Balance.Get("machinegun.damage") + TowerStat("mgDamage")) * Skills.GlobalDamageMult(_save) * ResonanceMult(),
                        Size = 5f, HitsLeft = hits,
                    });
                    FireMg(dir);
                    // Double Tap (cores): a chance the shot doubles.
                    if (PrdRoll("mgdouble", TowerStat("mgDouble")))
                    {
                        float off = ((float)_rng.NextDouble() - 0.5f) * 0.12f;
                        FireMg(new Vector2(
                            dir.X * MathF.Cos(off) - dir.Y * MathF.Sin(off),
                            dir.X * MathF.Sin(off) + dir.Y * MathF.Cos(off)));
                    }
                    _wallSurge = MathF.Min(1f, _wallSurge + 0.22f);
                    t.Cooldown = Balance.Get("machinegun.cooldown") / (1f + TowerStat("mgRateMult")) / DepotBoost(t);
                    break;
                }
                case "cannon":
                {
                    if (t.Cooldown > 0f)
                        break;
                    // Slow, long-range piercing shell; punches warden shields at half damage.
                    float range = EffectiveRange(t.Def);
                    Enemy target = null;
                    float best = range * range;
                    float coneHalf = MathHelper.ToRadians(EffectiveCone(t.Def) / 2f);
                    foreach (var e in _enemies)
                    {
                        Vector2 to = e.Pos - t.Pos;
                        float d2 = to.LengthSquared();
                        if (d2 >= best)
                            continue;
                        if (MathF.Abs(MathHelper.WrapAngle(MathF.Atan2(to.Y, to.X) - t.Facing)) > coneHalf)
                            continue;
                        best = d2;
                        target = e;
                    }
                    if (target == null)
                        break;
                    Vector2 dir2 = Vector2.Normalize(target.Pos - t.Pos);
                    float shellSpeed = Balance.Get("cannon.speed");
                    float shellDmg = (Balance.Get("cannon.damage") + TowerStat("cannonDamage")) *
                        Skills.GlobalDamageMult(_save) * ResonanceMult();
                    _bullets.Add(new Bullet
                    {
                        Pos = t.Pos + dir2 * 20f, Vel = dir2 * shellSpeed,
                        Life = range / shellSpeed + 0.2f,
                        Damage = shellDmg,
                        Size = 9f,
                        HitsLeft = 3 + (int)TowerStat("cannonPierce"),
                        ShieldPierce = true,
                        ExplodeFinal = TowerStat("cannonExplode") > 0f,
                    });
                    // Muzzle Shrapnel (cores): a close-range fan rides each shot.
                    if (TowerStat("cannonShrapnel") > 0f)
                    {
                        float baseAng = MathF.Atan2(dir2.Y, dir2.X);
                        for (int s = 0; s < 6; s++)
                        {
                            float a = baseAng + (s - 2.5f) * 0.22f;
                            Vector2 sd = new(MathF.Cos(a), MathF.Sin(a));
                            _bullets.Add(new Bullet
                            {
                                Pos = t.Pos + sd * 18f, Vel = sd * 430f,
                                Life = 0.22f,
                                Damage = shellDmg * 0.25f,
                                Size = 3f, HitsLeft = 1,
                            });
                        }
                    }
                    _wallSurge = MathF.Min(1f, _wallSurge + 0.4f);
                    AddRipple(t.Pos, 0.4f);
                    t.Cooldown = Balance.Get("cannon.cooldown") / (1f + TowerStat("cannonRateMult")) / DepotBoost(t);
                    break;
                }
                case "flamer":
                {
                    // A single jet stream pans across the aim cone; only what
                    // it touches ignites, and ALL damage comes from burn ticks.
                    // Frenzied Pan sweeps the cone more often for better coverage.
                    float range = EffectiveRange(t.Def);
                    float coneHalf = MathHelper.ToRadians(EffectiveCone(t.Def) / 2f);
                    float panSpeed = Balance.Get("flamer.pan") * (1f + TowerStat("flameSpeed"));
                    float jet = t.Facing + MathF.Sin(t.Anim * panSpeed) * coneHalf;
                    float burnFor = Balance.Get("flamer.burn") + TowerStat("flameDuration");
                    // Twin Nozzles (cores): a mirrored second jet, and jets
                    // deal direct damage on top of igniting.
                    bool twin = TowerStat("flameTwin") > 0f;
                    float jet2 = t.Facing - MathF.Sin(t.Anim * panSpeed) * coneHalf;
                    float jetDps = twin
                        ? (2f + TowerStat("flameDamage")) * Skills.GlobalDamageMult(_save) * ResonanceMult()
                        : 0f;
                    foreach (var e in _enemies)
                    {
                        Vector2 to = e.Pos - t.Pos;
                        float d2 = to.LengthSquared();
                        if (d2 > range * range || d2 < 1f)
                            continue;
                        float widen = e.Size / MathF.Max(50f, MathF.Sqrt(d2));
                        float ang = MathF.Atan2(to.Y, to.X);
                        bool inJet = MathF.Abs(MathHelper.WrapAngle(ang - jet)) <= 0.16f + widen ||
                            (twin && MathF.Abs(MathHelper.WrapAngle(ang - jet2)) <= 0.16f + widen);
                        if (!inJet)
                            continue;
                        e.BurnTime = MathF.Max(e.BurnTime, burnFor);
                        if (jetDps > 0f)
                        {
                            e.Hp -= jetDps * dt * VulnBonus(e) * GuardMult(e);
                            e.Hurt = MathF.Max(e.Hurt, 0.05f);
                        }
                    }
                    break;
                }
                case "mortar":
                {
                    if (t.Cooldown > 0f)
                        break;
                    // Aim at the juiciest cluster: the in-range enemy with the
                    // most neighbors inside the blast radius.
                    float range = EffectiveRange(t.Def);
                    float blast = Balance.Get("mortar.blast") + TowerStat("mortarRadius");
                    Enemy target = null;
                    int bestScore = -1;
                    foreach (var e in _enemies)
                    {
                        if (Vector2.DistanceSquared(e.Pos, t.Pos) > range * range)
                            continue;
                        int score = 0;
                        foreach (var o in _enemies)
                            if (Vector2.DistanceSquared(o.Pos, e.Pos) < blast * blast)
                                score++;
                        if (score > bestScore)
                        {
                            bestScore = score;
                            target = e;
                        }
                    }
                    if (target == null)
                    {
                        t.Cooldown = 0.2f;
                        break;
                    }
                    float dist = Vector2.Distance(target.Pos, t.Pos);
                    _mortars.Add(new MortarShell
                    {
                        From = t.Pos,
                        To = target.Pos,
                        Duration = 0.5f + dist / 600f,   // longer lobs take longer
                    });
                    t.Cooldown = Balance.Get("mortar.cooldown") / (1f + TowerStat("mortarRateMult")) / DepotBoost(t);
                    break;
                }
                case "reflector":
                {
                    // Pulse Array (cores): charge, then a strobing burst at 5x.
                    float dpsMult = 1f;
                    if (TowerStat("beamBurst") > 0f)
                    {
                        if (t.Cooldown <= 0f)
                            t.Cooldown = 2.2f;   // new charge cycle
                        if (t.Cooldown > 0.7f)
                            break;               // charging: beam offline
                        if (MathF.Sin(t.Anim * 45f) <= 0f)
                            break;               // strobe gap between pulses
                        dpsMult = 5f;
                    }
                    // A single low-damage beam along the aim that ricochets off
                    // walls until its total length is spent.
                    float remaining = EffectiveRange(t.Def);
                    Vector2 pos = t.Pos;
                    Vector2 dir = new(MathF.Cos(t.Facing), MathF.Sin(t.Facing));
                    // March out of the mounting wall before tracing bounces.
                    float escape = 0f;
                    while (escape < 60f && _wallPolys.Any(p => PointInPoly(pos, p)))
                    {
                        pos += dir * 4f;
                        escape += 4f;
                    }
                    float dps = (Balance.Get("reflector.dps") + TowerStat("beamDamage")) *
                        Skills.GlobalDamageMult(_save) * ResonanceMult() * dpsMult;
                    int maxBounces = (int)Balance.Get("reflector.bounces") + (int)TowerStat("beamBounce");
                    for (int bounce = 0; bounce <= maxBounces && remaining > 4f; bounce++)
                    {
                        bool hit = RayWallHit(pos, dir, remaining, out float tHit, out Vector2 normal);
                        float segLen = hit ? tHit : remaining;
                        Vector2 end = pos + dir * segLen;
                        _beamSegs.Add((pos, end));

                        foreach (var e in _enemies)
                        {
                            Vector2 to = e.Pos - pos;
                            float along = Vector2.Dot(to, dir);
                            if (along < 0f || along > segLen)
                                continue;
                            float perp = MathF.Abs(to.X * dir.Y - to.Y * dir.X);
                            if (perp > e.Size + 3f)
                                continue;
                            float dmg = dps * dt * VulnBonus(e) * GuardMult(e);
                            if (ShieldActive(e))
                                dmg *= 0.5f;
                            e.Hp -= dmg;
                            e.Hurt = MathF.Max(e.Hurt, 0.05f);
                        }

                        if (!hit)
                            break;
                        remaining -= segLen;
                        dir = Vector2.Reflect(dir, normal);
                        pos = end + dir * 1f;
                    }
                    break;
                }
                case "tesla":
                {
                    if (t.Cooldown > 0f)
                        break;
                    // Overload Protocol (cores): arcs hunt utility enemies
                    // (healers/jammers) first and switch their abilities off.
                    bool disrupt = TowerStat("teslaDisrupt") > 0f;
                    Enemy first = null;
                    float teslaRange = EffectiveRange(t.Def);
                    float best = teslaRange * teslaRange;
                    bool bestUtility = false;
                    foreach (var e in _enemies)
                    {
                        float d2 = Vector2.DistanceSquared(e.Pos, t.Pos);
                        if (d2 >= teslaRange * teslaRange)
                            continue;
                        bool utility = e.Def is { HealRadius: > 0f } or { JamRadius: > 0f };
                        // Utility targets outrank everything when disrupting.
                        if (disrupt && utility != bestUtility)
                        {
                            if (!utility)
                                continue;
                            best = d2;
                            first = e;
                            bestUtility = true;
                            continue;
                        }
                        if (d2 < best)
                        {
                            best = d2;
                            first = e;
                            bestUtility = utility;
                        }
                    }
                    if (first == null)
                    {
                        t.Cooldown = 0.15f;
                        break;
                    }
                    // Chain: keep jumping to the nearest unhit enemy in jump range.
                    var chain = new List<Enemy> { first };
                    var last = first;
                    int maxChain = (int)Balance.Get("tesla.chain") + (int)TowerStat("teslaChain");
                    float jump = Balance.Get("tesla.jump");
                    while (chain.Count < maxChain)
                    {
                        Enemy next = null;
                        float bestJump = jump * jump;
                        foreach (var e in _enemies)
                        {
                            if (chain.Contains(e))
                                continue;
                            float d2 = Vector2.DistanceSquared(e.Pos, last.Pos);
                            if (d2 < bestJump)
                            {
                                bestJump = d2;
                                next = e;
                            }
                        }
                        if (next == null)
                            break;
                        chain.Add(next);
                        last = next;
                    }
                    Vector2 prev = t.Pos;
                    float zap = (Balance.Get("tesla.damage") + TowerStat("teslaDamage")) * Skills.GlobalDamageMult(_save) * ResonanceMult();
                    bool zapCrit = Skills.Stat(_save, "overseer") > 0f;
                    bool ignite = RunStat("flashIgnition") > 0f;
                    foreach (var e in chain)
                    {
                        float hit = zap;
                        if (zapCrit && PrdRoll("crit", PlayerCritChance))
                            hit *= PlayerCritMult;   // Overseer: coils crit too
                        // Lightning arcs through warden shields, at half strength.
                        e.Hp -= (ShieldActive(e) ? hit * 0.5f : hit) * GuardMult(e);
                        e.Hurt = 0.15f;
                        // Flash Ignition: arcs leave their targets burning.
                        if (ignite)
                            e.BurnTime = MathF.Max(e.BurnTime,
                                Balance.Get("flamer.burn") + TowerStat("flameDuration"));
                        // Overload Protocol: zapped utility goes dark for 4s.
                        if (disrupt)
                            e.UtilityDisabled = MathF.Max(e.UtilityDisabled, 4f);
                        _bolts.Add(new Bolt { A = prev, B = e.Pos });
                        prev = e.Pos;
                    }
                    t.Cooldown = Balance.Get("tesla.cooldown") / (1f + TowerStat("teslaRateMult")) / DepotBoost(t);
                    break;
                }
                case "stasis":
                {
                    float sr = EffectiveRange(t.Def);
                    float r2 = sr * sr;
                    // Deep Freeze upgrades push the slow toward a near-stop.
                    float slow = MathF.Max(0.15f, Balance.Get("stasis.slow") - TowerStat("stasisSlow"));
                    foreach (var e in _enemies)
                        if (Vector2.DistanceSquared(e.Pos, t.Pos) < r2)
                            e.SlowFactor = MathF.Min(e.SlowFactor, slow);
                    break;
                }
                case "pylon":
                {
                    // The field-placed slow aura: weaker than stasis at base,
                    // but goes anywhere — chokepoints, spawn lanes, open ground.
                    float pr = EffectiveRange(t.Def);
                    float r2 = pr * pr;
                    float slow = MathF.Max(0.15f, Balance.Get("pylon.slow") - TowerStat("pylonSlow"));
                    float freeze = TowerStat("pylonFreeze");
                    foreach (var e in _enemies)
                    {
                        if (Vector2.DistanceSquared(e.Pos, t.Pos) >= r2)
                            continue;
                        e.SlowFactor = MathF.Min(e.SlowFactor, slow);
                        // Flash Freeze (cores): a chance per second to lock solid.
                        if (freeze > 0f && _rng.NextDouble() < freeze * dt)
                            e.FrozenTime = MathF.Max(e.FrozenTime, 0.8f);
                    }
                    break;
                }
                case "repulsor":
                {
                    if (t.Cooldown > 0f)
                        break;
                    bool fired = false;
                    float rr = EffectiveRange(t.Def);
                    float r2 = rr * rr;
                    float force = Balance.Get("repulsor.force") * (1f + TowerStat("repulsorForce"));
                    foreach (var e in _enemies)
                    {
                        Vector2 away = e.Pos - t.Pos;
                        float d2 = away.LengthSquared();
                        if (d2 >= r2 || d2 < 0.01f)
                            continue;
                        e.Vel += away / MathF.Sqrt(d2) * force * e.KnockbackMult;
                        fired = true;
                    }
                    if (fired)
                    {
                        _rings.Add(new Ring
                        {
                            Pos = t.Pos, Duration = 0.4f, FromSize = 14f, ToSize = rr,
                            Color = t.Def.Color,
                        });
                        AddRipple(t.Pos, 0.5f);
                        t.Cooldown = Balance.Get("repulsor.cooldown") / (1f + TowerStat("repulsorRateMult")) / DepotBoost(t);
                    }
                    else
                    {
                        t.Cooldown = 0.2f;
                    }
                    break;
                }
                case "siphon":
                {
                    float pr = EffectiveRange(t.Def);
                    float r2 = pr * pr;
                    // Refinement: siphoned shards bank at a premium.
                    float refine = 1f + TowerStat("siphonBonus");
                    for (int s = _shards.Count - 1; s >= 0; s--)
                    {
                        var shard = _shards[s];
                        Vector2 to = t.Pos - shard.Pos;
                        float dist = to.Length();
                        if (dist < 26f)
                        {
                            GainShards((long)MathF.Ceiling(shard.Value * refine));
                            _bolts.Add(new Bolt { A = shard.Pos, B = t.Pos, Color = ShardColor });
                            _shards.RemoveAt(s);
                        }
                        else if (dist * dist < r2)
                        {
                            shard.Vel += to / dist * 1200f * dt;
                        }
                    }
                    break;
                }
            }
        }
    }

    private void UpdateBaseAttacks(float dt)
    {
        foreach (var e in _enemies)
        {
            float engageR = BaseSize + e.Size - 4f;
            if ((e.Pos - _basePos).LengthSquared() > (engageR + 10f) * (engageR + 10f))
                continue;

            e.AttackCooldown -= dt;
            if (e.AttackCooldown > 0f)
                continue;
            e.AttackCooldown = e.AttackInterval;

            _baseHp -= e.DamageToBase;
            _rings.Add(new Ring
            {
                Pos = e.Pos, Duration = 0.25f, FromSize = e.Size * 0.5f, ToSize = e.Size * 1.4f,
                Color = e.ColorFull,
            });

            // Thorns damage now scales with the summed stat (1/lv per node).
            float thorns = Skills.Stat(_save, "thorns");
            if (thorns > 0f)
            {
                e.Hp -= thorns;
                e.Hurt = 0.15f;
            }

            // Kinetic Plating: every hit on the base shoves nearby attackers away.
            float shock = Skills.Stat(_save, "baseShock");
            if (shock > 0f)
            {
                foreach (var o in _enemies)
                {
                    Vector2 away = o.Pos - _basePos;
                    float d = away.Length();
                    if (d > 0.01f && d < BaseSize + 120f)
                        o.Vel += away / d * 220f * shock * o.KnockbackMult;
                }
                _rings.Add(new Ring
                {
                    Pos = _basePos, Duration = 0.3f, FromSize = BaseSize, ToSize = BaseSize + 120f,
                    Color = new Color(255, 170, 60),
                });
            }

            if (_baseHp <= 0f)
            {
                _baseHp = 0f;
                _rings.Add(new Ring
                {
                    Pos = _basePos, Duration = 0.9f, FromSize = BaseSize, ToSize = 320f,
                    Color = DangerColor,
                });
                EndRun("THE BASE WAS DESTROYED");
                return;
            }
        }
    }

    private void UpdateFiring(float dt, InputHelper input)
    {
        _fireCooldown -= dt;
        if (_fireCooldown < 0f)
            _fireCooldown = 0f;
        if (_buildMode || _draftOpen)
            return;   // clicks belong to build mode / the draft
        // Held-over click from the level select (or menu): wait for a release.
        if (_suppressFire)
        {
            if (input.MouseLeftDown)
                return;
            _suppressFire = false;
        }
        if (!input.MouseLeftDown && !_autoFire)
            return;

        Vector2 rawAim = _autoFire && !input.MouseLeftDown
            ? _basePos - _playerPos
            : ScreenToWorld(input.MousePosition) - _playerPos;
        if (rawAim.LengthSquared() < 4f)
            return;
        float aimLen = rawAim.Length();
        Vector2 aim = rawAim / aimLen;

        // Beam Laser: continuous hitscan instead of bullets.
        if (RunStat("weaponLaser") > 0f)
        {
            _lastFireTime = _runTime;
            FireLaser(aim, dt);
            return;
        }

        if (_fireCooldown <= 0f)
        {
            _lastFireTime = _runTime;   // Quick Feet: sprint only when guns rest
            float baseAngle = MathF.Atan2(aim.Y, aim.X);

            // Arc Blade: close-range sweeping strikes instead of bullets.
            if (RunStat("weaponMelee") > 0f)
            {
                MeleeSwing(baseAngle);
                _fireCooldown = 1f / (PlayerShotsPerSecond * 0.8f);
                return;
            }

            // Weapon loadouts reshape the shot; the default gun leaves these at 1.
            float dmgMult = 1f, sizeMult = 1f, speedMult = 1f, rateMult = 1f;
            int extraPierce = 0;
            bool shieldPierce = false, grenade = false;
            if (RunStat("weaponCannon") > 0f)
            {
                dmgMult = 5f; sizeMult = 2.6f; speedMult = 0.75f; rateMult = 0.3f;
                extraPierce = 3; shieldPierce = true;
            }
            else if (RunStat("weaponGrenade") > 0f)
            {
                dmgMult = 2.5f; sizeMult = 1.8f; speedMult = 0.6f; rateMult = 0.45f;
                grenade = true;
            }
            else if (RunStat("weaponSmg") > 0f)
            {
                // Shredder: a torrent of weak bolts in a wide spray.
                dmgMult = 0.35f; sizeMult = 0.8f; speedMult = 1.1f; rateMult = 3.2f;
            }

            int count = PlayerBulletCount;
            float spreadStep = 0.12f;
            if (RunStat("scatter") > 0f)
            {
                // Scattergun: a wide 5-bolt fan on top of the bolt count.
                count += 4;
                spreadStep = 0.26f;
            }

            float speed = PlayerBulletSpeed * speedMult;
            // Grenades detonate at the cursor's distance; other shots just expire.
            float life = grenade
                ? MathHelper.Clamp(aimLen / speed, 0.15f, 1.4f)
                : Balance.Get("player.bulletLife") * PlayerBulletRange;
            // The base gun is inaccurate; the accuracy stat tightens it to a laser.
            float jitter = Balance.Get("player.spread") * MathF.Max(0f, 1f - PlayerAccuracy);
            // The Shredder sprays wide; accuracy tightens it but never fully.
            if (RunStat("weaponSmg") > 0f)
                jitter += 0.55f * MathF.Max(0.35f, 1f - PlayerAccuracy);
            void Fire(float angle)
            {
                angle += ((float)_rng.NextDouble() - 0.5f) * jitter;
                Vector2 dir = new(MathF.Cos(angle), MathF.Sin(angle));
                _bullets.Add(new Bullet
                {
                    Pos = _playerPos + dir * PlayerSize,
                    Vel = dir * speed,
                    Life = life,
                    Damage = PlayerDamage * dmgMult,
                    Size = PlayerBulletSize * sizeMult,
                    HitsLeft = grenade ? 1 : 1 + PlayerPierce + extraPierce,
                    Bounces = (int)RunStat("ricochet"),
                    PlayerOwned = true,
                    ShieldPierce = shieldPierce,
                    Grenade = grenade,
                });
            }

            for (int i = 0; i < count; i++)
                Fire(baseAngle + (i - (count - 1) / 2f) * spreadStep);
            if (RunStat("backfire") > 0f)
                Fire(baseAngle + MathF.PI);   // Rear Guard

            _fireCooldown = 1f / (PlayerShotsPerSecond * rateMult);
        }
    }

    /// <summary>Beam Laser loadout: hitscan rays every frame while firing.
    /// Pierces a few enemies per beam; warden shields cut it to half damage.
    /// Scatter fans the beam out, Rear Guard adds a rear beam.</summary>
    private void FireLaser(Vector2 aim, float dt)
    {
        float range = 480f * PlayerBulletRange;
        int maxHits = 2 + PlayerPierce;
        // Scales with the same stats as the gun so damage cards stay relevant.
        float dps = PlayerDamage * PlayerShotsPerSecond * 0.9f;
        float baseAngle = MathF.Atan2(aim.Y, aim.X);

        // Surge crits: instead of per-tick rolls, the beam rolls periodically;
        // a success overcharges the whole beam for a moment.
        _laserCritTimer -= dt;
        if (_laserCritTimer <= 0f)
        {
            _laserCritTimer = 0.4f;
            if (PrdRoll("crit", PlayerCritChance))
            {
                _laserSurge = 0.6f;
                SpawnSparks(_playerPos, aim, new Color(255, 230, 80));
            }
        }
        bool surging = _laserSurge > 0f;
        if (surging)
        {
            _laserSurge -= dt;
            dps *= PlayerCritMult;
        }

        int beams = PlayerBulletCount;
        float spread = 0.1f;
        if (RunStat("scatter") > 0f)
        {
            beams += 4;
            spread = 0.22f;
        }

        void Beam(float angle)
        {
            Vector2 dir = new(MathF.Cos(angle), MathF.Sin(angle));
            Vector2 origin = _playerPos + dir * PlayerSize;

            var hits = new List<(float T, Enemy E)>();
            foreach (var e in _enemies)
            {
                Vector2 to = e.Pos - origin;
                float t = Vector2.Dot(to, dir);
                if (t < 0f || t > range)
                    continue;
                float perp = MathF.Abs(to.X * dir.Y - to.Y * dir.X);
                if (perp < e.Size + 3f)
                    hits.Add((t, e));
            }
            hits.Sort((a, b) => a.T.CompareTo(b.T));

            float endT = range;
            for (int h = 0; h < hits.Count && h < maxHits; h++)
            {
                var e = hits[h].E;
                float dmg = dps * dt * ThreatBonus(e) * VulnBonus(e) * GuardMult(e) * PlayerCondMult(e);
                if (ShieldActive(e))
                    dmg *= 0.5f;   // beams burn through shields at half strength
                e.Hp -= dmg;
                TryExecute(e);
                e.Hurt = 0.1f;
                if (_rng.NextDouble() < dt * 14f)
                    SpawnSparks(e.Pos, -dir, BulletColor);
                if (h == maxHits - 1)
                    endT = hits[h].T;
            }
            _laserBeams.Add((origin, origin + dir * endT));
            if (surging)   // overcharged: double additive pass reads as white-hot
                _laserBeams.Add((origin, origin + dir * endT));
        }

        for (int i = 0; i < beams; i++)
            Beam(baseAngle + (i - (beams - 1) / 2f) * spread);
        if (RunStat("backfire") > 0f)
            Beam(baseAngle + MathF.PI);
    }

    /// <summary>Arc Blade loadout: a sweeping strike in front of the player.
    /// Scatter turns it into a full-circle spin; Rear Guard adds a back swing;
    /// Explosive Rounds detonate on each enemy struck. Warden shields halve
    /// hits landing from their guarded side.</summary>
    private void MeleeSwing(float facing)
    {
        float range = 92f + RunStat("meleeRange");
        bool spin = RunStat("scatter") > 0f;
        float half = MathHelper.ToRadians(spin ? 180f : 62f);
        float damage = PlayerDamage * 2.5f;
        bool explosive = RunStat("explosive") > 0f;
        float crit = PlayerCritChance;
        bool wave = false;   // one crescent per swing, no matter how many crits

        void Swing(float angle)
        {
            foreach (var e in _enemies)
            {
                Vector2 to = e.Pos - _playerPos;
                float d = to.Length();
                if (d > range + e.Size)
                    continue;
                if (MathF.Abs(MathHelper.WrapAngle(MathF.Atan2(to.Y, to.X) - angle)) > half)
                    continue;

                float dmg = damage * ThreatBonus(e) * VulnBonus(e) * GuardMult(e) * PlayerCondMult(e);
                if (PrdRoll("crit", crit))
                {
                    dmg *= PlayerCritMult;
                    SpawnSparks(e.Pos, Vector2.Normalize(to), new Color(255, 230, 80));
                    if (Skills.Stat(_save, "critHaste") > 0f)
                        _critHaste.Add(_runTime + 4f);   // swings haste too, no boom
                    if (!wave)
                    {
                        wave = true;   // blade: crits hurl a flying crescent
                        LaunchSlashWave(angle, damage);
                    }
                }
                TrySplinterProc(e.Pos);
                // Shield check: the blow lands from the player's side.
                if (ShieldActive(e))
                {
                    float sf = ShieldFacing(e);
                    if (Vector2.Dot(new Vector2(MathF.Cos(sf), MathF.Sin(sf)), -Vector2.Normalize(to)) >
                        MathF.Cos(MathHelper.ToRadians(e.Def.ShieldArc * 0.5f)))
                        dmg *= 0.5f;
                }
                e.Hp -= dmg;
                TryExecute(e);
                e.Hurt = 0.15f;
                if (d > 0.01f)
                    e.Vel += to / d * 420f * e.KnockbackMult;
                SpawnSparks(e.Pos, Vector2.Normalize(to), PlayerColor);

                if (explosive)
                {
                    foreach (var other in _enemies)
                    {
                        if (other == e)
                            continue;
                        if (Vector2.DistanceSquared(other.Pos, e.Pos) < 70f * 70f)
                        {
                            other.Hp -= damage * 0.5f;
                            other.Hurt = 0.15f;
                        }
                    }
                    _rings.Add(new Ring
                    {
                        Pos = e.Pos, Duration = 0.25f, FromSize = 10f, ToSize = 70f,
                        Color = new Color(255, 170, 60),
                    });
                }
            }
            _swings.Add(new Swing { Pos = _playerPos, Facing = angle, Range = range, Half = half });
        }

        Swing(facing);
        if (!spin && RunStat("backfire") > 0f)
            Swing(facing + MathF.PI);
        AddRipple(_playerPos, 0.25f);
    }

    private void UpdateBullets(float dt)
    {
        float limit = ArenaRadius + 320f;
        float homing = RunStat("homing");
        bool explosive = RunStat("explosive") > 0f;
        float crit = PlayerCritChance;
        bool overseer = Skills.Stat(_save, "overseer") > 0f;   // turrets crit too

        for (int i = _bullets.Count - 1; i >= 0; i--)
        {
            var b = _bullets[i];

            // Soul Splinters: drift chaotically, then lock onto the nearest enemy.
            if (b.Splinter)
            {
                b.WanderTime -= dt;
                float sSpeed = b.Vel.Length();
                float sAng = MathF.Atan2(b.Vel.Y, b.Vel.X);
                if (b.WanderTime > 0f)
                {
                    sAng += ((float)_rng.NextDouble() - 0.5f) * 10f * dt;
                    b.Vel = new Vector2(MathF.Cos(sAng), MathF.Sin(sAng)) * sSpeed;
                }
                else
                {
                    Enemy prey = null;
                    float bestD = 420f * 420f;
                    foreach (var e in _enemies)
                    {
                        float d2 = Vector2.DistanceSquared(e.Pos, b.Pos);
                        if (d2 < bestD)
                        {
                            bestD = d2;
                            prey = e;
                        }
                    }
                    if (prey != null)
                    {
                        Vector2 to = prey.Pos - b.Pos;
                        float want = MathF.Atan2(to.Y, to.X);
                        sAng += MathHelper.Clamp(MathHelper.WrapAngle(want - sAng), -9f * dt, 9f * dt);
                        b.Vel = new Vector2(MathF.Cos(sAng), MathF.Sin(sAng)) * sSpeed;
                    }
                    // No prey: it just fizzles out when its life ends.
                }
            }

            // Seeker Rounds: steer player bolts toward the nearest fresh enemy.
            if (b.PlayerOwned && homing > 0f && !b.Splinter)
            {
                Enemy target = null;
                float best = 320f * 320f;
                foreach (var e in _enemies)
                {
                    if (b.HitEnemies.Contains(e))
                        continue;
                    float d2 = Vector2.DistanceSquared(e.Pos, b.Pos);
                    if (d2 < best)
                    {
                        best = d2;
                        target = e;
                    }
                }
                if (target != null)
                {
                    float speed = b.Vel.Length();
                    float current = MathF.Atan2(b.Vel.Y, b.Vel.X);
                    Vector2 to = target.Pos - b.Pos;
                    float desired = MathF.Atan2(to.Y, to.X);
                    float turn = MathHelper.Clamp(MathHelper.WrapAngle(desired - current),
                        -3.5f * homing * dt, 3.5f * homing * dt);
                    float a = current + turn;
                    b.Vel = new Vector2(MathF.Cos(a), MathF.Sin(a)) * speed;
                }
            }

            b.Pos += b.Vel * dt;
            b.Life -= dt;

            bool remove = b.Life <= 0f ||
                Vector2.DistanceSquared(b.Pos, _basePos) > limit * limit;

            // Walls stop bullets in a burst of blue sparks. Wall-mounted turret
            // shots start inside their own wall, so immunity lasts until a
            // bullet first reaches open ground.
            if (!remove)
            {
                bool inWall = _wallPolys.Any(p => PointInPoly(b.Pos, p));
                if (b.WallImmune)
                {
                    b.WallImmune = inWall;
                }
                else if (inWall)
                {
                    SpawnSparks(b.Pos, -Vector2.Normalize(b.Vel), ShieldColor);
                    remove = true;
                }
            }

            if (!remove)
            {
                for (int j = 0; j < _enemies.Count && b.HitsLeft > 0; j++)
                {
                    var e = _enemies[j];
                    if (b.HitEnemies.Contains(e))
                        continue;
                    float r = e.Size + b.Size;
                    if ((e.Pos - b.Pos).LengthSquared() >= r * r)
                        continue;

                    // Warden shield: bullets arriving inside the frontal arc
                    // (facing the base) bounce off — but each block chips the
                    // shield's durability until it shatters for good.
                    // Shield-piercing shells (cannon) go through at half damage.
                    bool shielded = false;
                    if (ShieldActive(e))
                    {
                        float sf = ShieldFacing(e);
                        Vector2 facing = new(MathF.Cos(sf), MathF.Sin(sf));
                        Vector2 incoming = -Vector2.Normalize(b.Vel);
                        if (Vector2.Dot(facing, incoming) >
                            MathF.Cos(MathHelper.ToRadians(e.Def.ShieldArc * 0.5f)))
                        {
                            if (!b.ShieldPierce)
                            {
                                SpawnSparks(b.Pos, incoming, ShieldColor);
                                e.Vel += Vector2.Normalize(b.Vel) * 40f * e.KnockbackMult;
                                DamageShield(e, b.Damage);
                                b.HitEnemies.Add(e);
                                b.HitsLeft--;
                                continue;
                            }
                            shielded = true;
                            SpawnSparks(b.Pos, incoming, ShieldColor);
                        }
                    }

                    float dmg = (shielded ? b.Damage * 0.5f : b.Damage) * ThreatBonus(e) * VulnBonus(e) * GuardMult(e)
                        * (b.PlayerOwned ? PlayerCondMult(e) : 1f);
                    if ((b.PlayerOwned || overseer) && PrdRoll("crit", crit))
                    {
                        dmg *= PlayerCritMult;   // Critical Strikes: gold flash
                        SpawnSparks(b.Pos, Vector2.Normalize(b.Vel), new Color(255, 230, 80));
                        if (b.PlayerOwned)
                        {
                            OnPlayerCrit(b.Pos, dmg);
                            if (b.ShieldPierce)
                                CritShrapnel(b, e);   // cannon: shells shatter
                            else if (RunStat("weaponSmg") > 0f && !b.Splinter)
                                ForkBolt(b, e);       // smg: crit bolts split in two
                            else if (!b.Grenade && !b.Splinter)
                                b.HitsLeft++;         // gun: crits overpenetrate
                        }
                    }
                    e.Hp -= dmg;
                    if (b.PlayerOwned)
                    {
                        TryExecute(e);
                        // Incendiary / Frosted Rounds: shots carry the towers'
                        // afflictions at full tower strength.
                        if (Skills.Stat(_save, "shotBurn") > 0f)
                            e.BurnTime = MathF.Max(e.BurnTime,
                                Balance.Get("flamer.burn") + TowerStat("flameDuration"));
                        if (Skills.Stat(_save, "shotChill") > 0f)
                            e.ChillTime = MathF.Max(e.ChillTime, 0.8f);
                        if (!b.Splinter)
                            TrySplinterProc(b.Pos);
                    }
                    // Cryo Rounds: turret bullets leave a brief chill.
                    else if (RunStat("cryoRounds") > 0f)
                        e.ChillTime = MathF.Max(e.ChillTime, 0.8f);
                    e.Hurt = 0.15f;
                    e.Vel += Vector2.Normalize(b.Vel) * 140f * e.KnockbackMult;
                    SpawnSparks(b.Pos, Vector2.Normalize(b.Vel), BulletColor);
                    b.HitEnemies.Add(e);
                    b.HitsLeft--;

                    // Explosive Rounds: splash half damage around the impact.
                    if (b.PlayerOwned && explosive)
                    {
                        foreach (var other in _enemies)
                        {
                            if (other == e)
                                continue;
                            if (Vector2.DistanceSquared(other.Pos, b.Pos) < 70f * 70f)
                            {
                                other.Hp -= b.Damage * 0.5f;
                                other.Hurt = 0.15f;
                            }
                        }
                        _rings.Add(new Ring
                        {
                            Pos = b.Pos, Duration = 0.25f, FromSize = 10f, ToSize = 70f,
                            Color = new Color(255, 170, 60),
                        });
                    }
                }

                if (b.HitsLeft <= 0)
                {
                    // Ricochet Rounds: redirect at the nearest fresh enemy.
                    if (b.PlayerOwned && b.Bounces > 0)
                    {
                        Enemy next = null;
                        float best = 260f * 260f;
                        foreach (var e in _enemies)
                        {
                            if (b.HitEnemies.Contains(e))
                                continue;
                            float d2 = Vector2.DistanceSquared(e.Pos, b.Pos);
                            if (d2 < best)
                            {
                                best = d2;
                                next = e;
                            }
                        }
                        if (next != null)
                        {
                            b.Bounces--;
                            b.HitsLeft = 1;
                            b.Vel = Vector2.Normalize(next.Pos - b.Pos) * b.Vel.Length();
                            b.Life = MathF.Max(b.Life, 0.5f);
                        }
                    }
                    if (b.HitsLeft <= 0)
                        remove = true;
                }
            }

            // Grenades detonate wherever they stop — impact or end of flight.
            if (b.Grenade && remove)
                DetonateGrenade(b);

            // Bursting Shells: cannon rounds blast on their final impact.
            if (b.ExplodeFinal && remove && !b.Grenade)
                DetonateShell(b);

            if (remove)
                _bullets.RemoveAt(i);
        }
    }

    /// <summary>Bursting Shells: the cannon shell's terminal explosion, sized
    /// and powered by its follow-up upgrades.</summary>
    private void DetonateShell(Bullet b)
    {
        float radius = 60f + TowerStat("cannonBlastRadius");
        float dmg = b.Damage * (0.5f + TowerStat("cannonBlastDmg"));
        foreach (var e in _enemies)
        {
            Vector2 away = e.Pos - b.Pos;
            float d = away.Length();
            if (d >= radius + e.Size)
                continue;
            e.Hp -= dmg * VulnBonus(e) * GuardMult(e);
            e.Hurt = 0.15f;
            if (d > 0.01f)
                e.Vel += away / d * 200f * e.KnockbackMult;
        }
        _rings.Add(new Ring
        {
            Pos = b.Pos, Duration = 0.3f, FromSize = 10f, ToSize = radius,
            Color = new Color(255, 180, 90),
        });
        AddRipple(b.Pos, 0.4f);
    }

    /// <summary>Chip a breakable shield; at 0 it shatters with a flash.</summary>
    private void DamageShield(Enemy e, float amount)
    {
        if (e.ShieldMax <= 0f)
            return;   // unbreakable
        bool wasUp = e.ShieldHp > 0f;
        e.ShieldHp -= amount;
        if (wasUp && e.ShieldHp <= 0f)
        {
            e.ShieldDown = 0f;   // the reboot countdown starts at the break
            e.ShieldHp = 0f;
            _rings.Add(new Ring
            {
                Pos = e.Pos, Duration = 0.35f, FromSize = e.Size + 9f, ToSize = e.Size * 2.6f,
                Color = ShieldColor,
            });
            SpawnSparks(e.Pos, new Vector2(0f, -1f), ShieldColor);
            e.Hurt = 0.15f;
        }
    }

    private void DetonateGrenade(Bullet b)
    {
        float radius = 110f + RunStat("grenadeRadius");
        float damage = b.Damage;
        // Critical payload: the whole blast crits — bigger, harder, gold-ringed.
        if (PrdRoll("crit", PlayerCritChance))
        {
            damage *= PlayerCritMult;
            radius *= 1.4f;
            _rings.Add(new Ring
            {
                Pos = b.Pos, Duration = 0.4f, FromSize = 20f, ToSize = radius * 1.15f,
                Color = new Color(255, 230, 80),
            });
            OnPlayerCrit(b.Pos, damage);
        }
        foreach (var e in _enemies)
        {
            Vector2 away = e.Pos - b.Pos;
            float d = away.Length();
            if (d >= radius + e.Size)
                continue;
            e.Hp -= damage * PlayerCondMult(e);   // full damage across the blast
            e.Hurt = 0.15f;
            if (d > 0.01f)
                e.Vel += away / d * 260f * e.KnockbackMult;
        }
        _rings.Add(new Ring
        {
            Pos = b.Pos, Duration = 0.3f, FromSize = 14f, ToSize = radius,
            Color = new Color(255, 170, 60),
        });
        SpawnSparks(b.Pos, new Vector2(0f, -1f), new Color(255, 170, 60));
        AddRipple(b.Pos, 0.5f);
        _wallSurge = MathF.Min(1f, _wallSurge + 0.25f);
    }

    private void SweepDeadEnemies()
    {
        for (int i = _enemies.Count - 1; i >= 0; i--)
        {
            var e = _enemies[i];
            if (e.Hp > 0f)
                continue;

            _kills++;
            _rings.Add(new Ring
            {
                Pos = e.Pos, Duration = 0.35f, FromSize = e.Size * 0.6f, ToSize = e.Size * 2.4f,
                Color = e.ColorLow,
            });
            SpawnShatter(e);
            AddRipple(e.Pos, e.Boss ? 1f : 0.3f);
            if (e.Boss)
                _hitStop = MathF.Max(_hitStop, 0.09f);

            // Volatile: the death blast hurts the player AND other enemies, so
            // where it dies matters — pop it in the flock, never at your feet.
            if (e.Def is { ExplodeRadius: > 0f })
            {
                float br = e.Def.ExplodeRadius;
                foreach (var o in _enemies)
                {
                    if (o == e)
                        continue;
                    Vector2 away = o.Pos - e.Pos;
                    float d = away.Length();
                    if (d >= br + o.Size)
                        continue;
                    o.Hp -= e.Def.ExplodeDamage;
                    o.Hurt = 0.15f;
                    if (d > 0.01f)
                        o.Vel += away / d * 300f * o.KnockbackMult;
                }
                if (!_dead && _iFrames <= 0f &&
                    Vector2.DistanceSquared(_playerPos, e.Pos) < (br + PlayerSize) * (br + PlayerSize))
                {
                    _hp -= e.Def.ExplodeDamage;
                    _iFrames = 0.5f;
                    _rings.Add(new Ring
                    {
                        Pos = _playerPos, Duration = 0.3f, FromSize = PlayerSize, ToSize = PlayerSize * 3f,
                        Color = DangerColor,
                    });
                    if (_hp <= 0f)
                        EndRun("CAUGHT IN THE BLAST");
                }
                _rings.Add(new Ring
                {
                    Pos = e.Pos, Duration = 0.35f, FromSize = e.Size, ToSize = br,
                    Color = new Color(255, 170, 60),
                });
                SpawnSparks(e.Pos, new Vector2(0f, -1f), new Color(255, 170, 60));
                AddRipple(e.Pos, 0.7f);
            }

            // Momentum: every kill feeds a 5-second speed stack.
            if (Skills.Stat(_save, "momentum") > 0f)
                _momentum.Add(_runTime + 5f);

            // Chain Judgement: an afflicted kill passes its burn/chill on to
            // the nearest few enemies.
            float judge = Skills.Stat(_save, "chainJudge");
            if (judge > 0f && (e.BurnTime > 0f || e.ChillTime > 0f || e.FrozenTime > 0f || e.WasSlowed))
            {
                var near = _enemies.Where(o => o != e && o.Hp > 0f)
                    .OrderBy(o => Vector2.DistanceSquared(o.Pos, e.Pos))
                    .Take((int)judge);
                foreach (var o in near)
                {
                    if (e.BurnTime > 0f)
                    {
                        o.BurnTime = MathF.Max(o.BurnTime, e.BurnTime);
                        SpawnSparks(o.Pos, new Vector2(0f, -1f), FlameColor);
                    }
                    if (e.ChillTime > 0f || e.FrozenTime > 0f || e.WasSlowed)
                    {
                        o.ChillTime = MathF.Max(o.ChillTime, 1f);
                        SpawnSparks(o.Pos, new Vector2(0f, -1f), new Color(120, 200, 255));
                    }
                }
            }

            // Threat Analysis tallies every kill by type, forever.
            _save.KillsByType[e.TypeId] = _save.KillsByType.GetValueOrDefault(e.TypeId) + 1;

            float scaled = e.Bounty * Skills.ShardMultiplier(_save);
            // Blood Money: bosses pay double, elites (shield/heal/jam) +50%.
            if (Skills.Stat(_save, "bloodMoney") > 0f)
            {
                if (e.Boss)
                    scaled *= 2f;
                else if (e.Def is { ShieldArc: > 0f } or { HealRadius: > 0f } or { JamRadius: > 0f })
                    scaled *= 1.5f;
            }
            // Shining kills pay out at 2x, raised further by Midas Touch.
            if (e.Shiny)
                scaled *= 2f + Skills.Stat(_save, "shinyLoot");

            long value = (long)scaled + (_rng.NextDouble() < scaled - (long)scaled ? 1 : 0);
            // Jackpot: a chance the whole drop doubles.
            if (value > 0 && PrdRoll("jackpot", Skills.Stat(_save, "doubleShardChance")))
            {
                value *= 2;
                SpawnSparks(e.Pos, new Vector2(0f, -1f), ShardColor);
            }
            for (long dropped = 0; dropped < value; dropped += 3)
            {
                float a = (float)_rng.NextDouble() * MathHelper.TwoPi;
                _shards.Add(new Shard
                {
                    Pos = e.Pos,
                    Vel = new Vector2(MathF.Cos(a), MathF.Sin(a)) * (60f + (float)_rng.NextDouble() * 90f),
                    Life = 15f,
                    Value = Math.Min(3, value - dropped),
                });
            }

            _enemies.RemoveAt(i);

            // Wave-ending kill: freeze the moment.
            if (_enemies.Count == 0 && _phase == WavePhase.Running &&
                _groups.All(g => g.Queue.Count == 0))
                _hitStop = MathF.Max(_hitStop, 0.12f);
        }
    }

    private void UpdateShards(float dt, InputHelper input)
    {
        const float ShardLifetime = 15f;
        const float AutoPickupDelay = 2.5f;   // shards fly to the player on their own
        // Cursor sweep-grab radius, widened by Magnetism upgrades.
        float mouseGrab = 70f + Skills.Stat(_save, "magnetRadius") + RunStat("magnetRadius");

        Vector2 mouseWorld = ScreenToWorld(input.MousePosition);
        for (int i = _shards.Count - 1; i >= 0; i--)
        {
            var s = _shards[i];
            s.Life -= dt;
            s.Vel *= MathF.Exp(-3f * dt);

            Vector2 toPlayer = _playerPos - s.Pos;
            float dist = toPlayer.Length();
            if (dist < 26f)
            {
                GainShards(s.Value);
                _shards.RemoveAt(i);
                continue;
            }

            if (!s.Homing &&
                (ShardLifetime - s.Life > AutoPickupDelay ||
                 Vector2.DistanceSquared(mouseWorld, s.Pos) < mouseGrab * mouseGrab))
                s.Homing = true;

            if (s.Homing && dist > 0.01f)
                s.Vel += toPlayer / dist * 2600f * dt;

            s.Pos += s.Vel * dt;
            if (s.Life <= 0f)
            {
                // Scavenger Drones: expired shards are banked at a discount.
                float salvage = Skills.Stat(_save, "scavenger");
                if (salvage > 0f)
                    GainShards((long)MathF.Ceiling(s.Value * salvage));
                _shards.RemoveAt(i);
            }
        }
    }

    private void UpdateContactDamage()
    {
        if (_iFrames > 0f)
            return;

        foreach (var e in _enemies)
        {
            float r = PlayerSize + e.Size - 6f;
            if ((e.Pos - _playerPos).LengthSquared() >= r * r)
                continue;

            _hp -= MathF.Max(1f, e.ContactDamage - Skills.ContactReduction(_save));
            _iFrames = 0.5f;
            _rings.Add(new Ring
            {
                Pos = _playerPos, Duration = 0.3f, FromSize = PlayerSize, ToSize = PlayerSize * 3f,
                Color = DangerColor,
            });

            bool shockwave = Skills.HasShockwave(_save);
            foreach (var other in _enemies)
            {
                Vector2 away = other.Pos - _playerPos;
                float d = away.Length();
                if (d > 0.01f && d < 130f)
                {
                    other.Vel += away / d * 380f * other.KnockbackMult;
                    if (shockwave)
                    {
                        other.Hp -= 3f;
                        other.Hurt = 0.15f;
                    }
                }
            }

            if (_hp <= 0f)
            {
                _rings.Add(new Ring
                {
                    Pos = _playerPos, Duration = 0.8f, FromSize = PlayerSize, ToSize = 240f,
                    Color = PlayerColor,
                });
                EndRun("YOU WERE OVERRUN");
            }
            break;
        }
    }

    /// <summary>All shard income funnels through here. Shards granted BY
    /// ascension upgrades pass counted: false so essence can't mint essence —
    /// they spend fine but never feed the lifetime total.</summary>
    private void GainShards(long amount, bool counted = true)
    {
        _save.Shards += amount;
        if (counted)
            _save.TotalShardsEarned += amount;
        _runShards += amount;
    }

    /// <summary>Lives this ascension cycle: 3 plus Second Wind levels.</summary>
    private int MaxLives => 3 + (int)Skills.Stat(_save, "extraLife");

    private bool _ascensionPending;   // out of lives: only the ASCEND button remains

    private void EndRun(string reason)
    {
        if (_dead)
            return;
        _dead = true;
        _deathReason = reason;
        _save.TotalRuns++;
        _save.TotalKills += _kills;
        _save.BestTime = Math.Max(_save.BestTime, _runTime);

        // Blueprints: remember this level's final tower layout.
        if (Skills.Stat(_save, "blueprints") > 0f && _level != null)
            _save.Blueprints[_level.Name] = _towers.Select(t => new BlueprintTower
            {
                Id = t.Def.Id,
                X = t.Pos.X - _basePos.X,
                Y = t.Pos.Y - _basePos.Y,
                Facing = t.Facing,
                WallHalf = t.WallHalf,
            }).ToList();

        // Ascension: each defeat costs a life; at zero, the death screen offers
        // only the ASCEND button — the actual burn happens when it's pressed.
        _save.LivesLost++;
        _ascensionPending = _save.LivesLost >= MaxLives;
        _save.Save();
    }

    /// <summary>The ascension: mint pending essence, zero the shard bank
    /// (Legacy keeps a cut), refill lives. Skill tree purchases persist.</summary>
    private void PerformAscension(bool openTree = true)
    {
        _save.ConvertEssence();   // shards gathered this cycle mint essence NOW
        long kept = (long)(_save.Shards * MathHelper.Clamp(Skills.Stat(_save, "legacy"), 0f, 1f));
        _save.WaveRecords.Clear();   // Fast Forward records are per-cycle
        _save.Shards = kept;
        _save.LivesLost = 0;
        _save.Ascensions++;   // the first one unlocks the ascension tree
        _save.StipendClaimed = false;   // the next run gets its rebuild stipend
        Skills.EnsureFreeUnlocks(_save);
        _save.Save();
        _ascensionPending = false;
        if (openTree)
            _ascMenu.IsOpen = true;
    }

    private void UpdateRings(float dt)
    {
        for (int i = _rings.Count - 1; i >= 0; i--)
        {
            _rings[i].Age += dt;
            if (_rings[i].Age >= _rings[i].Duration)
                _rings.RemoveAt(i);
        }
    }

    public override void FillGridRipples(Vector4[] target)
    {
        int n = 0;
        for (int i = _ripples.Count - 1; i >= 0 && n < target.Length; i--, n++)
            target[n] = _ripples[i];
    }

    public override float WallSurge => _wallSurge;

    private void AddRipple(Vector2 pos, float strength) =>
        _ripples.Add(new Vector4(pos.X, pos.Y, 0f, strength));

    private void UpdateFx(float dt)
    {
        for (int i = _swings.Count - 1; i >= 0; i--)
        {
            _swings[i].Age += dt;
            if (_swings[i].Age > 0.22f)
                _swings.RemoveAt(i);
        }
        for (int i = _fx.Count - 1; i >= 0; i--)
        {
            var f = _fx[i];
            f.Age += dt;
            if (f.Age >= f.Life)
            {
                _fx.RemoveAt(i);
                continue;
            }
            f.Pos += f.Vel * dt;
            f.Vel *= MathF.Exp(-4f * dt);
            f.Angle += f.Spin * dt;
        }

        for (int i = _ghosts.Count - 1; i >= 0; i--)
        {
            _ghosts[i] = (_ghosts[i].Pos, _ghosts[i].Age + dt);
            if (_ghosts[i].Age > 0.25f)
                _ghosts.RemoveAt(i);
        }

        for (int i = _ripples.Count - 1; i >= 0; i--)
        {
            var r = _ripples[i];
            _ripples[i] = new Vector4(r.X, r.Y, r.Z + dt, r.W);
            if (r.Z > 2f)
                _ripples.RemoveAt(i);
        }

        _wallSurge = MathF.Max(0f, _wallSurge - dt * 1.8f);

        _posHistory.Insert(0, _playerPos);
        if (_posHistory.Count > 16)
            _posHistory.RemoveAt(_posHistory.Count - 1);
    }

    private void SpawnSparks(Vector2 pos, Vector2 dir, Color color)
    {
        float baseAngle = MathF.Atan2(dir.Y, dir.X);
        for (int i = 0; i < 4; i++)
        {
            float a = baseAngle + ((float)_rng.NextDouble() - 0.5f) * 1.7f;
            float speed = 220f + (float)_rng.NextDouble() * 260f;
            _fx.Add(new Fx
            {
                Pos = pos,
                Vel = new Vector2(MathF.Cos(a), MathF.Sin(a)) * speed,
                Angle = a,
                Spin = ((float)_rng.NextDouble() - 0.5f) * 10f,
                HalfLen = 4f + (float)_rng.NextDouble() * 3f,
                Life = 0.16f + (float)_rng.NextDouble() * 0.1f,
                Color = color,
            });
        }
    }

    /// <summary>Local outline vertices for the shatter effect.</summary>
    private static Vector2[] OutlineLocal(ShapeKind kind, float size)
    {
        switch (kind)
        {
            case ShapeKind.Square:
                return new[] { new Vector2(-size, -size), new Vector2(size, -size),
                    new Vector2(size, size), new Vector2(-size, size) };
            case ShapeKind.Triangle:
                return new[] { new Vector2(0f, 1.155f * size),
                    new Vector2(-size, -0.577f * size), new Vector2(size, -0.577f * size) };
            case ShapeKind.Pentagon:
            {
                var pts = new Vector2[5];
                for (int i = 0; i < 5; i++)
                {
                    float a = MathHelper.PiOver2 + i * MathHelper.TwoPi / 5f;
                    pts[i] = new Vector2(MathF.Cos(a), MathF.Sin(a)) * size * 0.96f;
                }
                return pts;
            }
            case ShapeKind.Hexagon:
            {
                var pts = new Vector2[6];
                for (int i = 0; i < 6; i++)
                {
                    float a = MathHelper.ToRadians(60f * i + 30f);
                    pts[i] = new Vector2(MathF.Cos(a), MathF.Sin(a)) * size * 1.15f;
                }
                return pts;
            }
            case ShapeKind.Circle:
            {
                var pts = new Vector2[8];
                for (int i = 0; i < 8; i++)
                {
                    float a = i * MathHelper.TwoPi / 8f;
                    pts[i] = new Vector2(MathF.Cos(a), MathF.Sin(a)) * size;
                }
                return pts;
            }
            default:   // dart
                return new[] { new Vector2(0f, size), new Vector2(-0.5f * size, -0.9f * size),
                    new Vector2(0.5f * size, -0.9f * size) };
        }
    }

    /// <summary>Break an enemy's outline into flying, spinning edge fragments.</summary>
    private void SpawnShatter(Enemy e)
    {
        Vector2 aim = _basePos - e.Pos;
        float rot = MathF.Atan2(aim.Y, aim.X) - MathHelper.PiOver2;
        float cs = MathF.Cos(rot), sn = MathF.Sin(rot);
        float size = e.Kind == ShapeKind.Dart ? e.Size * 1.15f : e.Size;
        var local = OutlineLocal(e.Kind, size);

        for (int i = 0; i < local.Length; i++)
        {
            Vector2 a = local[i];
            Vector2 b = local[(i + 1) % local.Length];
            Vector2 ra = new(a.X * cs - a.Y * sn, a.X * sn + a.Y * cs);
            Vector2 rb = new(b.X * cs - b.Y * sn, b.X * sn + b.Y * cs);
            Vector2 mid = e.Pos + (ra + rb) / 2f;
            Vector2 edge = rb - ra;
            Vector2 outward = mid - e.Pos;
            if (outward.LengthSquared() > 0.01f)
                outward.Normalize();

            _fx.Add(new Fx
            {
                Pos = mid,
                Vel = outward * (70f + (float)_rng.NextDouble() * 130f) + e.Vel * 0.3f,
                Angle = MathF.Atan2(edge.Y, edge.X),
                Spin = ((float)_rng.NextDouble() - 0.5f) * 9f,
                HalfLen = edge.Length() / 2f,
                Life = 0.4f + (float)_rng.NextDouble() * 0.25f,
                Color = e.ColorLow,
            });
        }
    }

    // ------------------------------------------------------------------ draw

    private static Color Rainbow(float h)
    {
        h = (h % 1f + 1f) % 1f;
        float r = MathHelper.Clamp(MathF.Abs(h * 6f - 3f) - 1f, 0f, 1f);
        float g = MathHelper.Clamp(2f - MathF.Abs(h * 6f - 2f), 0f, 1f);
        float b = MathHelper.Clamp(2f - MathF.Abs(h * 6f - 4f), 0f, 1f);
        return new Color(r, g, b);
    }

    public override bool HasWalls => _mode != SwarmMode.Title;

    public override void DrawWallMask(float time)
    {
        switch (_mode)
        {
            case SwarmMode.Playing:
                MaskLevel(_level);
                // Player-built barricades render through the same wall shader.
                foreach (var t in _towers)
                    if (t.Def.Id == "wall")
                        Ctx.Shapes.Draw(ShapeKind.Square, t.Pos, t.WallHalf, 0f, Color.White);
                break;
            case SwarmMode.Editor:
                MaskLevel(_editEntry.Level);
                break;
            case SwarmMode.LevelSelect:
                if (_levelIndex < _levels.Count)
                    MaskLevel(_levels[_levelIndex].Level);
                break;
        }
    }

    private void MaskLevel(LevelDef level)
    {
        if (level == null)
            return;
        foreach (var ob in level.Obstacles ?? Enumerable.Empty<ObstacleDef>())
            Ctx.Shapes.Draw(KindOf(ob.Shape), ObstacleCenter(ob), ob.Size, 0f, Color.White);
        foreach (var poly in level.Polygons ?? Enumerable.Empty<PolygonDef>())
            if (poly.Points is { Count: >= 3 })
                Ctx.Shapes.DrawPolygon(
                    poly.Points.Select(p => _basePos + new Vector2(p.X, p.Y)).ToList(), Color.White);
    }

    /// <summary>Neon line between two world points (editor overlays).</summary>
    private void DrawSegment(Vector2 a, Vector2 b, Color color, float intensity)
    {
        Vector2 d = b - a;
        float len = d.Length();
        if (len < 2f)
            return;
        float rot = MathF.Atan2(d.Y, d.X) - MathHelper.PiOver2;
        Ctx.Shapes.Draw(ShapeKind.Line, (a + b) / 2f, len / 1.6f, rot, color, 2f, 12f, intensity);
    }

    public override void DrawWorld(float time)
    {
        _lastDrawTime = time;

        switch (_mode)
        {
            case SwarmMode.Title:
            case SwarmMode.LevelSelect:
                Ctx.Shapes.Draw(ShapeKind.Circle, _basePos, ArenaRadius, 0f, BoundsColor, 1.5f, 16f, 0.4f);
                Ctx.Shapes.Draw(ShapeKind.Hexagon, _basePos, 170f, time * 0.15f, Cyan, 2.5f, 90f, 0.25f);
                Ctx.Shapes.Draw(ShapeKind.Circle, _basePos, BaseSize, 0f, Rainbow(time * 0.12f), 3f, 70f, 0.45f);
                if (_mode == SwarmMode.LevelSelect)
                    DrawLivesDisplay(time);
                break;

            case SwarmMode.Editor:
                Ctx.Shapes.Draw(ShapeKind.Circle, _basePos, ArenaRadius, 0f, BoundsColor, 1.5f, 16f, 0.5f);
                Ctx.Shapes.Draw(ShapeKind.Circle, _basePos, BaseSize, 0f, Rainbow(time * 0.12f), 3.5f, 95f, 0.6f);
                DrawEditorOverlay();
                break;

            case SwarmMode.Playing:
                DrawPlayingWorld(time);
                break;
        }
    }

    private void DrawPlayingWorld(float time)
    {
        Ctx.Shapes.Draw(ShapeKind.Circle, _basePos, ArenaRadius, 0f, BoundsColor, 1.5f, 16f, 0.5f);

        // Heartbeat: the base pulses faster and redder as it loses hp.
        float baseFracHp = MathHelper.Clamp(_baseHp / MathF.Max(1f, Skills.BaseMaxHp(_save)), 0f, 1f);
        float beat = 0.82f + 0.18f * MathF.Sin(time * MathHelper.Lerp(9f, 2f, baseFracHp));
        var baseCol = Color.Lerp(new Color(255, 45, 45), Rainbow(time * 0.12f),
            MathHelper.Clamp(baseFracHp * 1.7f, 0f, 1f));
        float baseIntensity = (_baseHp > 0f ? 1f : 0.25f) * beat;
        Ctx.Shapes.Draw(ShapeKind.Circle, _basePos, BaseSize, 0f, baseCol, 3.5f, 95f, baseIntensity);
        Ctx.Shapes.Draw(ShapeKind.Circle, _basePos, 12f, 0f, Rainbow(time * 0.12f + 0.18f), 12f, 40f, baseIntensity);

        foreach (var ring in _rings)
        {
            float t = ring.Age / ring.Duration;
            Ctx.Shapes.Draw(ShapeKind.Circle, ring.Pos, MathHelper.Lerp(ring.FromSize, ring.ToSize, t),
                0f, ring.Color, 2f, 30f, (1f - t) * 0.9f);
        }

        foreach (var s in _shards)
        {
            float fade = MathHelper.Clamp(s.Life / 3f, 0f, 1f);
            Ctx.Shapes.Draw(ShapeKind.Circle, s.Pos, 4f, 0f, ShardColor, 4f, 26f, fade);
        }

        foreach (var b in _bullets)
        {
            float scale = b.Size / 5f;
            Vector2 vd = Vector2.Normalize(b.Vel);
            // Tracer tail behind the bolt.
            DrawSegment(b.Pos - vd * 34f * scale, b.Pos - vd * 10f * scale, BulletColor, 0.28f);
            float brot = MathF.Atan2(b.Vel.Y, b.Vel.X) - MathHelper.PiOver2;
            Ctx.Shapes.Draw(ShapeKind.Line, b.Pos, 11f * scale, brot, BulletColor,
                2.4f * MathF.Min(scale, 1.5f), 20f * scale);
        }

        // Chilling Presence: the base's slow aura, faintly visible.
        if (_mode == SwarmMode.Playing && Skills.Stat(_save, "baseSlowRadius") > 0f)
            Ctx.Shapes.Draw(ShapeKind.Circle, _basePos,
                BaseSize + Skills.Stat(_save, "baseSlowRadius"), 0f,
                new Color(120, 200, 255), 1f, 8f, 0.08f);

        // Laser beams: a bright core over a wide glow line.
        foreach (var (a, bpt) in _laserBeams)
        {
            DrawSegment(a, bpt, BulletColor, 0.35f);
            DrawSegment(a, bpt, Color.White, 0.8f);
        }

        // Hostile fire: red bolts with short tails.
        foreach (var b in _enemyShots)
        {
            Vector2 vd = Vector2.Normalize(b.Vel);
            DrawSegment(b.Pos - vd * 26f, b.Pos - vd * 8f, DangerColor, 0.3f);
            float brot = MathF.Atan2(b.Vel.Y, b.Vel.X) - MathHelper.PiOver2;
            Ctx.Shapes.Draw(ShapeKind.Line, b.Pos, 10f, brot, DangerColor, 2.4f, 18f);
        }

        // Reflector beams: crimson ricochet paths.
        foreach (var (a, bpt) in _beamSegs)
        {
            DrawSegment(a, bpt, new Color(255, 70, 120), 0.55f);
            DrawSegment(a, bpt, Color.White, 0.25f);
        }

        // Mortar shells: an arcing dot that swells at apex, plus the target reticle.
        foreach (var m in _mortars)
        {
            Vector2 pos = Vector2.Lerp(m.From, m.To, m.T);
            float arc = MathF.Sin(m.T * MathF.PI);   // fake height
            var mc = new Color(160, 210, 90);
            Ctx.Shapes.Draw(ShapeKind.Circle, pos, 4f + arc * 6f, 0f, mc, 2.5f, 20f, 0.9f);
            Ctx.Shapes.Draw(ShapeKind.Circle, m.To, 12f + (1f - m.T) * 20f, 0f, mc, 1.5f, 12f, 0.4f);
        }

        // Melee swings: fading arc sweep in front of the player.
        foreach (var s in _swings)
        {
            float fade = 1f - s.Age / 0.22f;
            const int SwingSegs = 8;
            Vector2 prev = s.Pos + new Vector2(MathF.Cos(s.Facing - s.Half), MathF.Sin(s.Facing - s.Half)) * s.Range;
            for (int k = 1; k <= SwingSegs; k++)
            {
                float ang = s.Facing - s.Half + s.Half * 2f * k / SwingSegs;
                Vector2 pt = s.Pos + new Vector2(MathF.Cos(ang), MathF.Sin(ang)) * s.Range;
                DrawSegment(prev, pt, PlayerColor, fade * 0.9f);
                prev = pt;
            }
        }

        foreach (var e in _enemies)
        {
            float damage = 1f - e.Hp / e.MaxHp;
            var color = e.Hurt > 0f ? Color.White : Color.Lerp(e.ColorFull, e.ColorLow, damage);
            // Volatile enemies telegraph the death blast with a fast flash.
            if (e.Def is { ExplodeRadius: > 0f } && e.Hurt <= 0f)
                color = Color.Lerp(color, Color.White,
                    0.3f + 0.3f * MathF.Sin(_runTime * 9f + e.WobblePhase));
            // Flash Freeze: iced over.
            if (e.FrozenTime > 0f)
                color = Color.Lerp(color, new Color(150, 220, 255), 0.7f);
            // Dart/triangle/pentagon tips are +y at rotation 0, so the same
            // aim math orients them all toward the base.
            Vector2 aim = _basePos - e.Pos;
            float rot = MathF.Atan2(aim.Y, aim.X) - MathHelper.PiOver2;
            float size = e.Kind == ShapeKind.Dart ? e.Size * 1.15f : e.Size;
            Ctx.Shapes.Draw(e.Kind, e.Pos, size, rot, color, 2.5f, e.Size * 1.6f);

            // Burning: a flickering flame above the enemy.
            if (e.BurnTime > 0f)
            {
                float fl = 0.6f + 0.4f * MathF.Sin(_lastDrawTime * 24f + e.WobblePhase * 7f);
                Ctx.Shapes.Draw(ShapeKind.Triangle, e.Pos + new Vector2(0f, -e.Size - 7f), 5f,
                    MathF.PI, FlameColor, 2f, 14f, fl);
            }

            // Shining: a slowly spinning sparkle cross and shimmering ring.
            if (e.Shiny)
            {
                float tw = _lastDrawTime * 3.5f + e.WobblePhase;
                var shine = Color.Lerp(new Color(255, 240, 180), Color.White,
                    0.5f + 0.5f * MathF.Sin(tw * 2.6f));
                Ctx.Shapes.Draw(ShapeKind.Line, e.Pos, e.Size + 7f, tw * 0.6f, shine, 1.4f, 10f, 0.5f);
                Ctx.Shapes.Draw(ShapeKind.Line, e.Pos, e.Size + 7f, tw * 0.6f + MathHelper.PiOver2,
                    shine, 1.4f, 10f, 0.5f);
                Ctx.Shapes.Draw(ShapeKind.Circle, e.Pos, e.Size + 4f, 0f, shine, 1.2f, 8f,
                    0.25f + 0.15f * MathF.Sin(tw * 2f));
            }

            // Elite dressing: two counter-rotating gold frames + a hot core.
            if (e.Elite)
            {
                var gold = new Color(255, 200, 40);
                float spin = _lastDrawTime * 1.7f + e.WobblePhase;
                Ctx.Shapes.Draw(ShapeKind.Square, e.Pos, e.Size + 10f, spin, gold, 1.6f, 14f, 0.55f);
                Ctx.Shapes.Draw(ShapeKind.Square, e.Pos, e.Size + 10f, -spin + MathHelper.PiOver4,
                    gold, 1f, 10f, 0.3f);
                Ctx.Shapes.Draw(ShapeKind.Circle, e.Pos, 3f, 0f, gold, 2.5f, 9f,
                    0.5f + 0.3f * MathF.Sin(_lastDrawTime * 6f + e.WobblePhase));
            }

            // Warden shield: an arc drawn across the blocked frontal angle,
            // fading and reddening as its durability is chipped away.
            if (ShieldActive(e))
            {
                float frac = e.ShieldMax > 0f
                    ? MathHelper.Clamp(e.ShieldHp / e.ShieldMax, 0f, 1f)
                    : 1f;
                var scol = frac < 0.4f
                    ? Color.Lerp(DangerColor, ShieldColor, frac / 0.4f)
                    : ShieldColor;
                float glow = 0.8f * (0.4f + 0.6f * frac);
                float fa = ShieldFacing(e);
                float half = MathHelper.ToRadians(e.Def.ShieldArc * 0.5f);
                float sr = e.Size + 9f;
                const int SegN = 6;
                Vector2 prev = e.Pos + new Vector2(MathF.Cos(fa - half), MathF.Sin(fa - half)) * sr;
                for (int k = 1; k <= SegN; k++)
                {
                    float a = fa - half + half * 2f * k / SegN;
                    Vector2 pt = e.Pos + new Vector2(MathF.Cos(a), MathF.Sin(a)) * sr;
                    DrawSegment(prev, pt, scol, glow);
                    prev = pt;
                }
            }

            // Mender / jammer: faint aura circles so the pulse range is readable
            // (they vanish while Overload Protocol has the utility disabled).
            if (e.UtilityDisabled <= 0f)
            {
                if (e.Def is { HealRadius: > 0f })
                    Ctx.Shapes.Draw(ShapeKind.Circle, e.Pos, e.Def.HealRadius, 0f, HealColor, 1f, 8f, 0.07f);
                if (e.Def is { JamRadius: > 0f })
                    Ctx.Shapes.Draw(ShapeKind.Circle, e.Pos, e.Def.JamRadius, 0f, JamColor, 1f, 8f, 0.07f);
            }

            // Choir link: a gold thread to the nearest same-type packmate.
            if (e.Def is { PackGuard: > 0f })
            {
                Enemy mate = null;
                float best = float.MaxValue;
                foreach (var o in _enemies)
                {
                    if (o == e || o.TypeId != e.TypeId)
                        continue;
                    float d2 = Vector2.DistanceSquared(o.Pos, e.Pos);
                    if (d2 < best)
                    {
                        best = d2;
                        mate = o;
                    }
                }
                if (mate != null)
                    DrawSegment(e.Pos, mate.Pos, new Color(255, 200, 40),
                        0.35f + 0.15f * MathF.Sin(_lastDrawTime * 4f + e.WobblePhase));
            }
        }

        // Sparks and shatter fragments.
        foreach (var f in _fx)
        {
            Vector2 d = new Vector2(MathF.Cos(f.Angle), MathF.Sin(f.Angle)) * f.HalfLen;
            DrawSegment(f.Pos - d, f.Pos + d, f.Color, (1f - f.Age / f.Life) * 0.9f);
        }

        DrawTowers();
        DrawEnemyIndicators();
        DrawIncomingIndicators();

        // Dash afterimages, then speed-trail echoes when moving fast.
        foreach (var (gpos, gage) in _ghosts)
            Ctx.Shapes.Draw(ShapeKind.Circle, gpos, PlayerSize, 0f, PlayerColor, 3f, 40f,
                (1f - gage / 0.25f) * 0.45f);
        if (!_dead && _posHistory.Count > 12 &&
            Vector2.Distance(_posHistory[0], _posHistory[6]) > 42f)
        {
            Ctx.Shapes.Draw(ShapeKind.Circle, _posHistory[3], PlayerSize * 0.95f, 0f, PlayerColor, 2.5f, 32f, 0.26f);
            Ctx.Shapes.Draw(ShapeKind.Circle, _posHistory[7], PlayerSize * 0.9f, 0f, PlayerColor, 2f, 26f, 0.15f);
            Ctx.Shapes.Draw(ShapeKind.Circle, _posHistory[11], PlayerSize * 0.85f, 0f, PlayerColor, 2f, 20f, 0.08f);
        }

        if (!_dead)
        {
            float intensity = _iFrames > 0f ? 0.55f + 0.45f * MathF.Sin(_runTime * 45f) : 1f;
            // Dash recharge readout: dimmest right after a dash, back to full
            // brightness as the cooldown refills.
            float recharge = 1f - MathHelper.Clamp(_dashCooldown / _dashCooldownMax, 0f, 1f);
            intensity *= 0.55f + 0.45f * recharge;
            Ctx.Shapes.Draw(ShapeKind.Circle, _playerPos, PlayerSize, 0f, PlayerColor, 3f, 55f, intensity);
        }

        // Final death: the burnt-out lives glow red under the death message.
        if (_dead && _ascensionPending)
        {
            for (int i = 0; i < MaxLives; i++)
            {
                Vector2 wp = ScreenToWorld(new Vector2(
                    Ctx.Width / 2f + (i - (MaxLives - 1) / 2f) * 64f, 336f));
                Ctx.Shapes.Draw(ShapeKind.Circle, wp, 17f, 0f, DangerColor, 2.5f, 42f, 0.5f);
                float a = _lastDrawTime * 1.1f + i * 2.1f;
                Ctx.Shapes.Draw(ShapeKind.Circle,
                    wp + new Vector2(MathF.Cos(a), MathF.Sin(a)) * 25f, 3.5f, 0f,
                    DangerColor, 3f, 14f, 0.45f);
            }
        }
    }

    private void DrawTowers()
    {
        foreach (var t in _towers)
        {
            var c = t.Def.Color;
            if (t.JamTime > 0f)
                c = MathF.Sin(t.Anim * 40f) > 0f ? new Color(130, 85, 190) : new Color(55, 45, 85);
            if (t.Def.Range > 0f)
                Ctx.Shapes.Draw(ShapeKind.Circle, t.Pos, EffectiveRange(t.Def), 0f, c, 1f, 8f, 0.09f);

            switch (t.Def.Id)
            {
                case "machinegun":
                {
                    Ctx.Shapes.Draw(ShapeKind.Square, t.Pos, 13f, 0f, c, 2.5f, 30f);
                    Vector2 dir = new(MathF.Cos(t.Facing), MathF.Sin(t.Facing));
                    DrawSegment(t.Pos, t.Pos + dir * 24f, c, 0.9f);
                    float half = MathHelper.ToRadians(EffectiveCone(t.Def) / 2f);
                    foreach (float a in new[] { t.Facing - half, t.Facing + half })
                        DrawSegment(t.Pos, t.Pos + new Vector2(MathF.Cos(a), MathF.Sin(a)) * 52f, c, 0.25f);
                    break;
                }
                case "cannon":
                {
                    Ctx.Shapes.Draw(ShapeKind.Square, t.Pos, 16f, t.Facing, c, 3f, 34f);
                    Vector2 dir = new(MathF.Cos(t.Facing), MathF.Sin(t.Facing));
                    DrawSegment(t.Pos, t.Pos + dir * 34f, c, 0.95f);
                    float half = MathHelper.ToRadians(EffectiveCone(t.Def) / 2f);
                    foreach (float a in new[] { t.Facing - half, t.Facing + half })
                        DrawSegment(t.Pos, t.Pos + new Vector2(MathF.Cos(a), MathF.Sin(a)) * 60f, c, 0.22f);
                    break;
                }
                case "wall":
                    // The wall shader renders the body; this is just a faint
                    // marker so it stays clickable for removal in build mode.
                    if (_buildMode)
                        Ctx.Shapes.Draw(ShapeKind.Square, t.Pos, t.WallHalf, 0f, c, 1.5f, 10f, 0.3f);
                    break;
                case "flamer":
                {
                    // Nozzle body pointing along the aim, plus the panning jet:
                    // a stream of flickering flame orbs sweeping the arc.
                    Ctx.Shapes.Draw(ShapeKind.Triangle, t.Pos, 14f,
                        t.Facing - MathHelper.PiOver2, c, 2.5f, 30f);
                    float coneHalf = MathHelper.ToRadians(EffectiveCone(t.Def) / 2f);
                    float panSpeed = Balance.Get("flamer.pan") * (1f + TowerStat("flameSpeed"));
                    float range = EffectiveRange(t.Def);
                    void DrawJet(float jetAng, float phase)
                    {
                        Vector2 jdir = new(MathF.Cos(jetAng), MathF.Sin(jetAng));
                        const int FlameSteps = 6;
                        for (int k = 0; k < FlameSteps; k++)
                        {
                            float frac = (k + 1f) / FlameSteps;
                            float flick = 0.55f + 0.45f * MathF.Sin(_lastDrawTime * 26f + k * 2.3f + phase);
                            var fc = Color.Lerp(new Color(255, 230, 90), new Color(255, 70, 20), frac);
                            Ctx.Shapes.Draw(ShapeKind.Circle, t.Pos + jdir * (16f + frac * (range - 24f)),
                                3f + frac * 7f, 0f, fc, 2f, 14f, flick * (1f - frac * 0.4f));
                        }
                    }
                    DrawJet(t.Facing + MathF.Sin(t.Anim * panSpeed) * coneHalf, 0f);
                    if (TowerStat("flameTwin") > 0f)
                        DrawJet(t.Facing - MathF.Sin(t.Anim * panSpeed) * coneHalf, 1.7f);
                    foreach (float a in new[] { t.Facing - coneHalf, t.Facing + coneHalf })
                        DrawSegment(t.Pos, t.Pos + new Vector2(MathF.Cos(a), MathF.Sin(a)) * range, c, 0.2f);
                    break;
                }
                case "pylon":
                {
                    Ctx.Shapes.Draw(ShapeKind.Triangle, t.Pos, 13f, MathF.PI, c, 2.5f, 30f);
                    // Inward-collapsing ring sells the "everything drags" effect.
                    float phase = 1f - t.Anim % 2.2f / 2.2f;
                    Ctx.Shapes.Draw(ShapeKind.Circle, t.Pos, EffectiveRange(t.Def) * phase, 0f, c, 1.5f, 14f,
                        (1f - phase) * 0.35f);
                    break;
                }
                case "depot":
                    Ctx.Shapes.Draw(ShapeKind.Square, t.Pos, 12f, MathHelper.PiOver4, c, 2.5f, 30f);
                    Ctx.Shapes.Draw(ShapeKind.Square, t.Pos, 6f, t.Anim * 0.8f, c, 2f, 16f,
                        0.6f + 0.3f * MathF.Sin(t.Anim * 4f));
                    break;
                case "mortar":
                {
                    // A stout ring with a raised barrel dot; recoil pulse on fire.
                    Ctx.Shapes.Draw(ShapeKind.Circle, t.Pos, 13f, 0f, c, 3f, 30f);
                    float recoil = MathHelper.Clamp(t.Cooldown / 0.4f, 0f, 1f);
                    Ctx.Shapes.Draw(ShapeKind.Circle, t.Pos, 5f + recoil * 3f, 0f, c, 2.5f, 14f,
                        0.7f + 0.3f * recoil);
                    break;
                }
                case "reflector":
                {
                    Ctx.Shapes.Draw(ShapeKind.Square, t.Pos, 12f, t.Facing, c, 2.5f, 30f);
                    Ctx.Shapes.Draw(ShapeKind.Circle, t.Pos, 4f, 0f, Color.White, 2f, 12f,
                        0.6f + 0.3f * MathF.Sin(t.Anim * 8f));
                    // Pulse Array: the charge visibly builds between bursts.
                    if (TowerStat("beamBurst") > 0f && t.Cooldown > 0.7f)
                    {
                        float charge = 1f - (t.Cooldown - 0.7f) / 1.5f;
                        Ctx.Shapes.Draw(ShapeKind.Circle, t.Pos, 6f + charge * 8f, 0f, c, 2f, 16f,
                            0.3f + 0.6f * charge);
                    }
                    break;
                }
                case "tesla":
                    Ctx.Shapes.Draw(ShapeKind.Hexagon, t.Pos, 13f, t.Anim * 0.3f, c, 2.5f, 30f);
                    Ctx.Shapes.Draw(ShapeKind.Circle, t.Pos, 4f, 0f, c, 4f, 16f,
                        0.6f + 0.4f * MathF.Sin(t.Anim * 6f));
                    break;
                case "stasis":
                {
                    Ctx.Shapes.Draw(ShapeKind.Circle, t.Pos, 13f, 0f, c, 2.5f, 30f);
                    float phase = t.Anim % 2f / 2f;
                    Ctx.Shapes.Draw(ShapeKind.Circle, t.Pos, t.Def.Range * phase, 0f, c, 1.5f, 14f,
                        (1f - phase) * 0.35f);
                    break;
                }
                case "repulsor":
                    Ctx.Shapes.Draw(ShapeKind.Triangle, t.Pos, 14f, t.Anim * 0.5f, c, 2.5f, 30f);
                    break;
                case "siphon":
                {
                    Ctx.Shapes.Draw(ShapeKind.Circle, t.Pos, 12f, 0f, c, 2.5f, 30f);
                    Vector2 orbit = new(MathF.Cos(t.Anim * 3f), MathF.Sin(t.Anim * 3f));
                    Ctx.Shapes.Draw(ShapeKind.Circle, t.Pos + orbit * 20f, 3f, 0f, c, 3f, 12f, 0.8f);
                    break;
                }
            }
        }

        foreach (var b in _bolts)
            DrawSegment(b.A, b.B, b.Color, (1f - b.Age / 0.18f) * 0.95f);

        // Re-aim preview: marker + candidate cone on the selected turret.
        if (_buildMode && _aimingTower != null)
        {
            var t = _aimingTower;
            var c = t.Def.Color;
            Vector2 aim = _placeGhostPos - t.Pos;
            float facing = aim.LengthSquared() > 4f ? MathF.Atan2(aim.Y, aim.X) : t.Facing;
            Ctx.Shapes.Draw(ShapeKind.Circle, _placeGhostPos, 6f, 0f, c, 2f, 16f, 0.9f);
            DrawSegment(t.Pos, _placeGhostPos, c, 0.5f);
            float chalf = MathHelper.ToRadians(EffectiveCone(t.Def) / 2f);
            foreach (float a in new[] { facing - chalf, facing + chalf })
                DrawSegment(t.Pos, t.Pos + new Vector2(MathF.Cos(a), MathF.Sin(a)) * EffectiveRange(t.Def), c, 0.4f);
        }

        // Placement ghost with range preview (build mode only).
        if (_buildMode && _placing != null)
        {
            Vector2 pos = _aimingFacing ? _pendingPos : _placeGhostPos;
            bool valid = _aimingFacing || TowerPlacementValid(_placing, pos);
            var c = valid ? _placing.Color : DangerColor;
            if (_placing.Id == "wall")
                Ctx.Shapes.Draw(ShapeKind.Square, pos, WallBlockHalf, 0f, c, 2f, 24f, 0.5f);
            else
            {
                Ctx.Shapes.Draw(ShapeKind.Circle, pos, EffectiveRange(_placing), 0f, c, 1.5f, 12f, 0.3f);
                Ctx.Shapes.Draw(ShapeKind.Square, pos, 13f, 0f, c, 2f, 24f, 0.55f);
            }
            if (_aimingFacing)
            {
                // The aim marker: the tower will point at this.
                Vector2 aim = _placeGhostPos - pos;
                float facing = aim.LengthSquared() > 4f ? MathF.Atan2(aim.Y, aim.X) : 0f;
                Ctx.Shapes.Draw(ShapeKind.Circle, _placeGhostPos, 6f, 0f, c, 2f, 16f, 0.9f);
                DrawSegment(pos, _placeGhostPos, c, 0.5f);
                float half = MathHelper.ToRadians(EffectiveCone(_placing) / 2f);
                foreach (float a in new[] { facing - half, facing + half })
                    DrawSegment(pos, pos + new Vector2(MathF.Cos(a), MathF.Sin(a)) * EffectiveRange(_placing), c, 0.4f);
            }
        }
    }

    /// <summary>
    /// Pulsing warning chevrons at the screen edge for groups about to spawn —
    /// shown only within the last 3 seconds of their delay, pointing along the
    /// direction the group will attack from.
    /// </summary>
    /// <summary>Chevron pair at the screen edge pointing inward along a compass
    /// attack direction, with faint side ticks marking the spawn arc's width.
    /// Records its screen spot so the UI pass can label it on hover.</summary>
    private void DrawEdgeChevron(float compassDeg, float spreadDeg, float intensity, string types)
    {
        float marginW = Ctx.Width / 2f - 60f, marginH = Ctx.Height / 2f - 60f;
        float rad = MathHelper.ToRadians(compassDeg);
        Vector2 dir = new(MathF.Sin(rad), -MathF.Cos(rad));   // base -> spawn side
        Vector2 rel = _basePos + dir * (ArenaRadius + 220f) - _cameraPos;
        if (rel.LengthSquared() < 1f)
            return;
        Vector2 outward = Vector2.Normalize(rel);
        Vector2 edge = EdgePoint(outward, marginW, marginH);
        var warn = new Color(255, 170, 60);

        float rot = MathF.Atan2(-dir.Y, -dir.X) - MathHelper.PiOver2;
        Ctx.Shapes.Draw(ShapeKind.Dart, _cameraPos + edge, 15f, rot, warn, 2.5f, 26f, intensity);
        Ctx.Shapes.Draw(ShapeKind.Dart, _cameraPos + edge + outward * 22f, 10f, rot, warn, 2f, 18f,
            intensity * 0.75f);

        // Spawn-arc ticks: the group can arrive anywhere inside +-spread/2, so
        // mark the arc edges instead of implying a single point.
        if (spreadDeg > 1f)
        {
            foreach (float s in new[] { -spreadDeg / 2f, spreadDeg / 2f })
            {
                float srad = MathHelper.ToRadians(compassDeg + s);
                Vector2 sdir = new(MathF.Sin(srad), -MathF.Cos(srad));
                Vector2 srel = _basePos + sdir * (ArenaRadius + 220f) - _cameraPos;
                if (srel.LengthSquared() < 1f)
                    continue;
                Vector2 sedge = EdgePoint(Vector2.Normalize(srel), marginW, marginH);
                float srot = MathF.Atan2(-sdir.Y, -sdir.X) - MathHelper.PiOver2;
                Ctx.Shapes.Draw(ShapeKind.Dart, _cameraPos + sedge, 7f, srot, warn, 1.5f, 12f,
                    intensity * 0.4f);
            }
        }

        // Screen-space spot for the hover label (world - camera + screen center).
        Vector2 screen = edge + new Vector2(Ctx.Width / 2f, Ctx.Height / 2f);
        if (!string.IsNullOrEmpty(types))
            _chevronLabels.Add((screen, types));
    }

    private readonly List<(Vector2 Screen, string Types)> _chevronLabels = new();

    private static string GroupTypes(GroupState g) =>
        (g.Def.Elite ? "ELITE " : "") + string.Join(" + ", g.Queue.Distinct());

    private void DrawIncomingIndicators()
    {
        _chevronLabels.Clear();
        const float WarnWindow = 3f;
        foreach (var g in _groups)
        {
            if (g.Queue.Count == 0 || g.Delay <= 0f || g.Delay > WarnWindow)
                continue;
            if (g.Direction is not float deg)
                continue;   // "anywhere" groups have no single direction to telegraph
            float pulse = 0.5f + 0.5f * MathF.Sin(_runTime * 10f);
            DrawEdgeChevron(deg, g.Def.Spread, 0.55f + 0.45f * pulse, GroupTypes(g));
        }

        // Intermission preview: the pre-rolled next wave's directions, steady.
        if (_phase == WavePhase.Cleared && !_dead && _nextPlan != null)
        {
            float pulse = 0.5f + 0.5f * MathF.Sin(_runTime * 2.5f);
            foreach (var g in _nextPlan)
                if (g.Direction is float deg && g.Queue.Count > 0)
                    DrawEdgeChevron(deg, g.Def.Spread, 0.35f + 0.2f * pulse, GroupTypes(g));
        }
    }

    private void DrawEditorOverlay()
    {
        var level = _editEntry.Level;

        // Spawn marker: bright when the level defines one, faint at the default spot.
        Vector2 spawnRel = level.Spawn != null
            ? new Vector2(level.Spawn.X, level.Spawn.Y)
            : new Vector2(0, 150);
        Ctx.Shapes.Draw(ShapeKind.Circle, _basePos + spawnRel, PlayerSize, 0f, PlayerColor, 3f, 40f,
            level.Spawn != null ? 0.9f : 0.35f);

        if (_waveEditOpen)
            return;   // no placement ghost while the wave panel is up

        Vector2 ghost = _basePos + EditorMouseRel();
        if (_tool == EditorTool.Spawn)
        {
            Ctx.Shapes.Draw(ShapeKind.Circle, ghost, PlayerSize, 0f, PlayerColor, 3f, 30f, 0.4f);
        }
        else if (_tool == EditorTool.Vertex)
        {
            // In-progress polygon: vertices, edges, and a preview edge to the mouse.
            for (int i = 0; i < _pendingVerts.Count; i++)
            {
                Vector2 v = _basePos + _pendingVerts[i];
                Ctx.Shapes.Draw(ShapeKind.Circle, v, 5f, 0f, Lime, 5f, 20f, i == 0 ? 1f : 0.7f);
                if (i > 0)
                    DrawSegment(_basePos + _pendingVerts[i - 1], v, Lime, 0.7f);
            }
            if (_pendingVerts.Count > 0)
                DrawSegment(_basePos + _pendingVerts[^1], ghost, Lime, 0.35f);
            Ctx.Shapes.Draw(ShapeKind.Circle, ghost, 4f, 0f, Cyan, 4f, 16f, 0.6f);
        }
        else
        {
            var kind = _tool switch
            {
                EditorTool.Circle => ShapeKind.Circle,
                EditorTool.Triangle => ShapeKind.Triangle,
                EditorTool.Hexagon => ShapeKind.Hexagon,
                _ => ShapeKind.Square,
            };
            bool primary = true;
            foreach (var p in MirrorPoints(EditorMouseRel()))
            {
                Ctx.Shapes.Draw(kind, _basePos + p, _editHalf, 0f, Cyan, 2f, 20f, primary ? 0.35f : 0.18f);
                primary = false;
            }
        }

        // Mirrored previews of the in-progress polygon.
        if (_tool == EditorTool.Vertex && _pendingVerts.Count > 1)
            foreach (var t in MirrorTransforms().Skip(1))
                for (int i = 1; i < _pendingVerts.Count; i++)
                    DrawSegment(_basePos + t(_pendingVerts[i - 1]), _basePos + t(_pendingVerts[i]),
                        Lime, 0.22f);
    }

    private void DrawEnemyIndicators()
    {
        float halfW = Ctx.Width / 2f, halfH = Ctx.Height / 2f;
        float marginW = halfW - 44f, marginH = halfH - 44f;

        List<(Vector2 Sum, int Count, Vector2 Edge)> clusters = null;
        foreach (var e in _enemies)
        {
            Vector2 rel = e.Pos - _cameraPos;
            if ((MathF.Abs(rel.X) <= halfW + 20f && MathF.Abs(rel.Y) <= halfH + 20f) ||
                rel.LengthSquared() < 1f)
                continue;

            Vector2 dir = Vector2.Normalize(rel);
            Vector2 edge = EdgePoint(dir, marginW, marginH);

            clusters ??= new List<(Vector2, int, Vector2)>();
            bool merged = false;
            for (int i = 0; i < clusters.Count; i++)
            {
                if (Vector2.DistanceSquared(clusters[i].Edge, edge) >= 70f * 70f)
                    continue;
                var c = clusters[i];
                c.Sum += dir;
                c.Count++;
                c.Edge = EdgePoint(Vector2.Normalize(c.Sum), marginW, marginH);
                clusters[i] = c;
                merged = true;
                break;
            }
            if (!merged)
                clusters.Add((dir, 1, edge));
        }
        if (clusters == null)
            return;

        foreach ((Vector2 sum, int count, Vector2 edge) in clusters)
        {
            Vector2 dir = Vector2.Normalize(sum);
            float rot = MathF.Atan2(dir.Y, dir.X) - MathHelper.PiOver2;
            float size = 7f + MathF.Min(count, 6) * 1.3f;
            Ctx.Shapes.Draw(ShapeKind.Dart, _cameraPos + edge, size, rot,
                new Color(255, 150, 0), 2f, 15f, 0.85f);
        }
    }

    private static Vector2 EdgePoint(Vector2 dir, float marginW, float marginH)
    {
        float tx = MathF.Abs(dir.X) > 0.0001f ? marginW / MathF.Abs(dir.X) : float.MaxValue;
        float ty = MathF.Abs(dir.Y) > 0.0001f ? marginH / MathF.Abs(dir.Y) : float.MaxValue;
        return dir * MathF.Min(tx, ty);
    }

    // ------------------------------------------------------------------- UI

    /// <summary>Greedy word wrap to at most maxLines; the final line is
    /// clipped with an ellipsis rather than running past the width.</summary>
    private static List<string> WrapText(string text, SpriteFont font, float width, int maxLines)
    {
        var lines = new List<string>();
        string line = "";
        bool dropped = false;
        var words = (text ?? "").Split(' ');
        for (int i = 0; i < words.Length; i++)
        {
            string next = line.Length == 0 ? words[i] : line + " " + words[i];
            if (font.MeasureString(next).X <= width || line.Length == 0)
            {
                line = next;
                continue;
            }
            lines.Add(line);
            if (lines.Count == maxLines)
            {
                // Out of lines with words still to place.
                line = "";
                dropped = true;
                break;
            }
            line = words[i];
        }
        if (line.Length > 0 && lines.Count < maxLines)
            lines.Add(line);
        else if (line.Length > 0)
            dropped = true;

        // Anything cut short says so, and the mark itself has to fit.
        if (lines.Count > 0 && (dropped || font.MeasureString(lines[^1]).X > width))
        {
            string last = lines[^1];
            while (last.Length > 1 && font.MeasureString(last + "...").X > width)
                last = last[..^1];
            lines[^1] = last + "...";
        }
        return lines;
    }

    private void CenterText(SpriteBatch sb, string text, int y, Color color, float scale = 1f)
    {
        var size = Ctx.Font.MeasureString(text) * scale;
        sb.DrawString(Ctx.Font, text, new Vector2((Ctx.Width - size.X) / 2f, y), color,
            0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
    }

    /// <summary>A screen's headline: display font, centred, lit like a sign.
    /// Headlines carrying digits fall back to the body font (scaled up), since
    /// the display face has no numerals.</summary>
    private void CenterTitle(SpriteBatch sb, string text, int y, Color color, float scale = 1f)
    {
        bool sign = NeonUI.TitleSafe(text);
        var font = sign ? Ctx.TitleFont : Ctx.Font;
        float s = sign ? scale : scale * 2f;
        var size = font.MeasureString(text) * s;
        NeonUI.GlowText(sb, font, text, new Vector2((Ctx.Width - size.X) / 2f, y), color, s);
    }

    public override void DrawUI(SpriteBatch sb)
    {
        switch (_mode)
        {
            case SwarmMode.Title:
                DrawTitleUI(sb);
                break;
            case SwarmMode.LevelSelect:
                DrawLevelSelectUI(sb);
                break;
            case SwarmMode.Editor:
                DrawEditorUI(sb);
                break;
            case SwarmMode.Playing:
                DrawPlayingUI(sb);
                break;
        }
    }

    private void DrawTitleUI(SpriteBatch sb)
    {
        CenterTitle(sb, "NEON SWARM", 150, Magenta, 1.7f);
        CenterText(sb, "defend the core", 258, Dim);

        // Each entry gets its own palette hue so the menu reads as a sign board.
        var hues = new[] { NeonPalette.Cyan, NeonPalette.Violet, NeonPalette.Pink };
        for (int i = 0; i < TitleItems.Length; i++)
            NeonUI.Button(sb, Ctx.Font, Ctx.Pixel, TitleItemRect(i), TitleItems[i],
                hues[i % hues.Length], i == _menuIndex);
    }

    /// <summary>Select screen: one spinning glow-circle per life under the
    /// LIVES header — green while held, red once spent. World-space draw
    /// (camera sits on the base here, so world == screen coordinates).</summary>
    private void DrawLivesDisplay(float time)
    {
        if (_selectForEditor || (_save.LivesLost == 0 && _save.Ascensions == 0))
            return;
        int max = MaxLives;
        const float Spacing = 64f, Radius = 17f;
        float x0 = _basePos.X - (max - 1) * Spacing / 2f;
        float y = _basePos.Y - Ctx.Height / 2f + 118f;
        for (int i = 0; i < max; i++)
        {
            bool spent = i >= max - _save.LivesLost;
            var col = spent ? DangerColor : Lime;
            Vector2 c = new(x0 + i * Spacing, y);
            float pulse = spent ? 0.45f : 0.75f + 0.25f * MathF.Sin(time * 3f + i * 1.3f);
            Ctx.Shapes.Draw(ShapeKind.Circle, c, Radius, 0f, col, 2.5f, 42f, pulse);
            // An orbiting mote makes each ring visibly rotate.
            float a = time * (spent ? 1.1f : 2.6f) + i * 2.1f;
            Vector2 orbit = new(MathF.Cos(a), MathF.Sin(a));
            Ctx.Shapes.Draw(ShapeKind.Circle, c + orbit * (Radius + 8f), 3.5f, 0f, col, 3f, 14f, pulse);
        }
    }

    private void DrawLevelSelectUI(SpriteBatch sb)
    {
        int lh = Ctx.Font.LineSpacing;
        CenterTitle(sb, _selectForEditor ? "EDIT LEVEL" : "SELECT LEVEL", 176, Magenta);

        // Once the player has tasted a loss, the stakes stay visible here:
        // big LIVES header; the glowing circles render in the world pass.
        if (!_selectForEditor && (_save.LivesLost > 0 || _save.Ascensions > 0))
            CenterTitle(sb, "LIVES", 26, Lime);

        // Controlled Burn: the voluntary-ascension button.
        if (BurnButtonVisible)
        {
            var rect = BurnButtonRect;
            bool hover = rect.Contains(_menuMouse);
            // Armed burns go red; the label sits high to leave room for the hint.
            var burnColor = _burnArmed ? new Color(255, 90, 130) : NeonPalette.Yellow;
            NeonUI.Frame(sb, Ctx.Pixel, rect, hover ? Color.Lerp(burnColor, Color.White, 0.5f) : burnColor,
                _burnArmed ? 2f : hover ? 1.6f : 1f);
            string label = _burnArmed ? "CONFIRM BURN" : "CONTROLLED BURN";
            Vector2 size = Ctx.Font.MeasureString(label);
            sb.DrawString(Ctx.Font, label,
                new Vector2(rect.X + (rect.Width - size.X) / 2f, rect.Y + 6),
                hover ? Color.White : burnColor);
            sb.DrawString(Ctx.Font, $"mints +{_save.PendingEssence} essence",
                new Vector2(rect.X + 14, rect.Y + 6 + lh), Faint);
        }
        if (_selectFlashTime > 0f)
            CenterText(sb, _selectFlash, 154, new Color(255, 200, 40));

        if (_levelManage)
            CenterText(sb, "MANAGER: N rename   ctrl+up/down reorder   left/right +shards   , . +cores",
                 190 + lh + 6, new Color(255, 200, 40));

        int x = Ctx.Width / 2 - 320;
        int count = LevelEntryCount;
        for (int i = 0; i < count; i++)
        {
            bool sel = i == _levelIndex;
            int y = LevelListY + i * LevelRowH;
            string label;
            string bonus = "";
            if (i == _levels.Count)
            {
                label = "+ new level";
            }
            else
            {
                var lv = _levels[i].Level;
                int blocks = (lv.Obstacles?.Count ?? 0) + (lv.Polygons?.Count ?? 0);
                string waves = lv.Waves is { Count: > 0 } ? $"{lv.Waves.Count} waves" : "1 starter wave";
                string name = sel && _lvRenaming ? _lvRenameBuffer + "_" : lv.Name;
                label = $"{(_levelManage ? $"{i + 1}. " : "")}{name,-24} {blocks,2} walls   {waves}";
                if (lv.BonusShards > 0 || lv.BonusCores > 0)
                    bonus = $"  first clear: +{lv.BonusShards}s" +
                        (lv.BonusCores > 0 ? $" +{lv.BonusCores}c" : "");
            }
            // The selected level lights up as a neon slab; the rest stay plain.
            if (sel)
                NeonUI.Frame(sb, Ctx.Pixel, new Rectangle(x - 14, y - 6, 668, LevelRowH - 6),
                    _lvRenaming ? NeonPalette.Green : NeonPalette.Cyan, 1.2f, 6, true, 2);
            sb.DrawString(Ctx.Font, (sel ? "> " : "  ") + label, new Vector2(x, y),
                sel && _lvRenaming ? Lime : sel ? Cyan : Dim);
            if (bonus.Length > 0)
                sb.DrawString(Ctx.Font, bonus,
                    new Vector2(x + 660 - Ctx.Font.MeasureString(bonus).X, y), new Color(255, 200, 40));
        }

        CenterText(sb, _selectForEditor
            ? "enter/click: choose   esc: back"
            : "enter/click: choose   F2: manage levels   esc: back", Ctx.Height - 44, Faint);

        // Tree menus can sit on top (Controlled Burn opens ascension here).
        _menu.Draw(sb, Ctx.Font, Ctx.Pixel, Ctx.Width, Ctx.Height);
        _ascMenu.Draw(sb, Ctx.Font, Ctx.Pixel, Ctx.Width, Ctx.Height);
    }

    private void DrawEditorUI(SpriteBatch sb)
    {
        // Editor chrome uses the compact face: lots of dense status text.
        var font = Ctx.SmallFont;
        int lh = font.LineSpacing;
        var level = _editEntry.Level;
        int walls = (level.Obstacles?.Count ?? 0) + (level.Polygons?.Count ?? 0);
        sb.DrawString(font, $"LEVEL EDITOR - {level.Name}", new Vector2(12, 10), Magenta);
        string mirror = _mirrorX && _mirrorY ? "XY" : _mirrorX ? "X" : _mirrorY ? "Y" : "off";
        sb.DrawString(font, $"walls {walls}   size {(int)(_editHalf * 2)}px   field {level.ArenaRadius:0}   mirror {mirror}   " +
            $"boss bars {(level.HideBossBars ? "OFF" : "on")}   tool: {_tool}",
            new Vector2(12, 12 + lh), Dim);

        // Tool bar: laid out by measured width, so no entry collides with the
        // next whatever the font's advance widths are.
        string[] tools = { "1 square", "2 circle", "3 triangle", "4 hexagon", "5 vertex", "6 spawn" };
        float tx = 12;
        for (int i = 0; i < tools.Length; i++)
        {
            sb.DrawString(font, tools[i], new Vector2(tx, 16 + lh * 2),
                (int)_tool == i ? Cyan : Faint);
            tx += font.MeasureString(tools[i]).X + 22;
        }

        string hint = _tool switch
        {
            EditorTool.Spawn => "LMB: set player spawn   RMB: reset to default spawn",
            EditorTool.Vertex when _pendingVerts.Count > 0 =>
                $"verts {_pendingVerts.Count}   click first vertex / enter: close   RMB: undo   esc: cancel",
            EditorTool.Vertex => "LMB: place vertices (3+ make a wall)   RMB: delete wall under cursor",
            _ => "LMB: place   RMB: remove   wheel: size   +/-: field size   WASD/MMB: pan",
        };
        if (!_waveEditOpen)
        {
            sb.DrawString(font, hint, new Vector2(12, Ctx.Height - lh * 2 - 22), Faint);
            sb.DrawString(font, "X/Y: mirror   B: boss bars   ctrl+S / F5: save   esc: back (unsaved changes are lost)",
                new Vector2(12, Ctx.Height - lh - 16), Faint);
        }
        if (_editorFlashTime > 0f)
            sb.DrawString(font, _editorFlash, new Vector2(12, 22 + lh * 3), Lime);

        // WAVES button (toggles the wave panel).
        var wb = WavesButtonRect;
        int waveCount = level.Waves?.Count ?? 0;
        string wlabel = $"WAVES ({waveCount})";
        NeonUI.Frame(sb, Ctx.Pixel, wb,
            _waveEditOpen || wb.Contains(_menuMouse) ? Cyan : new Color(90, 100, 150), 0.8f, 5);
        Vector2 wls = font.MeasureString(wlabel);
        sb.DrawString(font, wlabel,
            new Vector2(wb.X + (wb.Width - wls.X) / 2f, wb.Y + (wb.Height - wls.Y) / 2f),
            _waveEditOpen ? Cyan : Dim);

        if (_waveEditOpen)
            DrawWaveEditorUI(sb);
    }

    private void DrawPlayingUI(SpriteBatch sb)
    {
        var font = Ctx.Font;
        var pixel = Ctx.Pixel;
        int lh = font.LineSpacing;

        // Base HP bar: top center, neon-framed, number centered inside the bar.
        float baseMax = Skills.BaseMaxHp(_save);
        int bw = 420, bh = 24;
        int bx = (Ctx.Width - bw) / 2, by = 10;
        float baseFrac = MathHelper.Clamp(_baseHp / baseMax, 0f, 1f);
        NeonUI.Bar(sb, pixel, new Rectangle(bx, by, bw, bh), baseFrac,
            Rainbow(_lastDrawTime * 0.12f), NeonPalette.Cyan);
        string baseText = $"{MathF.Ceiling(_baseHp)}/{baseMax:0}";
        Vector2 ts = font.MeasureString(baseText);
        Vector2 tp = new(bx + (bw - ts.X) / 2f, by + (bh - ts.Y) / 2f);
        sb.DrawString(font, baseText, tp + new Vector2(1, 1), Color.Black);
        sb.DrawString(font, baseText, tp, Color.White);

        // Top-left status chips: wave progress, lives, shards, cores. Hidden
        // under the tree menus, whose own header sits in the same corner.
        if (!_menu.IsOpen && !_ascMenu.IsOpen && !_cardEditor.IsOpen &&
            !_balanceEditor.IsOpen && !_cardTestOpen)
        {
            int totalWaves = _level?.Waves?.Count ?? 0;
            int cx = 14, cy = 10, ch = 30;
            void StatChip(string text, Color color)
            {
                int w = (int)font.MeasureString(text).X + 26;
                NeonUI.Chip(sb, font, pixel, new Rectangle(cx, cy, w, ch), text, color);
                cx += w + 8;
            }
            int shown = Math.Max(1, _waveIndex + 1);   // before wave 1 it reads 1
            StatChip(totalWaves > 0 ? $"{shown}/{totalWaves}" : $"W{shown}", NeonPalette.Cyan);
            if (_save.LivesLost > 0 || _save.Ascensions > 0)
                StatChip($"@ {MaxLives - _save.LivesLost}", NeonPalette.Green);
            StatChip($"* {_save.Shards}", NeonPalette.Lime);
            if (_save.Cores > 0)
                StatChip($"o {_save.Cores}", NeonPalette.Magenta);
        }

        float nextDelay = _groups.Where(g => g.Queue.Count > 0)
            .Select(g => g.Delay).DefaultIfEmpty(0f).Min();
        string waveText = _phase switch
        {
            WavePhase.Incoming => $"WAVE {_waveIndex + 1}  incoming in {MathF.Max(0f, nextDelay):0.0}s",
            WavePhase.Cleared => _waveIndex < 0 ? "WAVE 1  ready" : $"WAVE {_waveIndex + 1}  cleared",
            _ => $"WAVE {_waveIndex + 1}  hostiles {_enemies.Count + _groups.Sum(g => g.Queue.Count)}",
        };
        Vector2 ws = font.MeasureString(waveText);
        sb.DrawString(font, waveText, new Vector2((Ctx.Width - ws.X) / 2f, by + bh + 6),
            _phase == WavePhase.Incoming ? new Color(255, 170, 60) : Dim);

        if (_towerFlashTime > 0f)
            CenterText(sb, _towerFlash, by + bh + 6 + lh,
                _towerFlash.StartsWith("can't") || _towerFlash.StartsWith("build") ||
                _towerFlash.StartsWith("turrets")
                    ? new Color(255, 90, 130) : Lime);

        if (_phase == WavePhase.Cleared && !_dead && !_menu.IsOpen && !_draftOpen && !_buildMode)
        {
            // Intermission stays quiet: only the level-complete payoff and the
            // first-wave prompt speak up. The wave contents read from the edge
            // chevrons (hover them for types) and the minimap instead.
            if (_levelComplete)
            {
                CenterTitle(sb, "LEVEL COMPLETE", 138, Magenta);
                CenterText(sb, _coreAwarded ? "+1 core earned" : "core already earned for this level",
                    150 + (int)(lh * 2.2f), _coreAwarded ? Lime : Faint);
            }
            else if (_waveIndex < 0)
            {
                CenterTitle(sb, "GET READY", 158, Lime);
            }

            DrawStartButton(sb);

            // Fast Forward: gold skip button while the record covers this wave.
            if (WaveSkipAvailable)
            {
                var rect = WaveSkipButtonRect;
                bool hover = rect.Contains(_menuMouse);
                NeonUI.Frame(sb, pixel, rect, hover ? Color.White : NeonPalette.Yellow,
                    hover ? 1.8f : 1f);
                string label = $"SKIP WAVE {_nextIndex + 1} >>";
                Vector2 size = font.MeasureString(label);
                sb.DrawString(font, label,
                    new Vector2(rect.X + (rect.Width - size.X) / 2f, rect.Y + 4),
                    hover ? Color.White : NeonPalette.Yellow);
                sb.DrawString(font, $"beaten this cycle (record {_save.WaveRecords.GetValueOrDefault(_level?.Name ?? "")})",
                    new Vector2(rect.X + 8, rect.Y + 4 + lh), Faint);
            }
        }

        if (!_dead && !_menu.IsOpen && !_draftOpen && !_buildMode)
            DrawSkipButton(sb);

        // Boss health bars: every boss alive, side by side under the HUD —
        // unless this level opts out (bosses used as regular heavies).
        if (!(_level?.HideBossBars ?? false) && !_menu.IsOpen && !_ascMenu.IsOpen)
        {
            var bosses = _enemies.Where(e => e.Boss)
                .OrderByDescending(e => e.MaxHp).Take(4).ToList();
            if (bosses.Count > 0)
            {
                const int TotalW = 560, Gap = 10;
                int barW = (TotalW - Gap * (bosses.Count - 1)) / bosses.Count;
                int startX = (Ctx.Width - TotalW) / 2, bossY = 92;
                for (int i = 0; i < bosses.Count; i++)
                {
                    var boss = bosses[i];
                    int barX = startX + i * (barW + Gap);
                    string bname = boss.TypeId.ToUpperInvariant() + (boss.Elite ? " [E]" : "");
                    float nameScale = bosses.Count > 2 ? 0.85f : 1f;
                    Vector2 ns = font.MeasureString(bname) * nameScale;
                    sb.DrawString(font, bname,
                        new Vector2(barX + (barW - ns.X) / 2f, bossY - lh * nameScale - 2),
                        DangerColor, 0f, Vector2.Zero, nameScale, SpriteEffects.None, 0f);
                    sb.Draw(pixel, new Rectangle(barX - 2, bossY - 2, barW + 4, 14),
                        Color.FromNonPremultiplied(10, 4, 10, 220));
                    sb.Draw(pixel, new Rectangle(barX, bossY,
                        (int)(barW * MathHelper.Clamp(boss.Hp / boss.MaxHp, 0f, 1f)), 10), DangerColor);
                }
            }
        }

        // Tactical Overlay: the ascension minimap, top-right.
        if (!_dead && !_menu.IsOpen && !_ascMenu.IsOpen && !_draftOpen &&
            Skills.Stat(_save, "minimap") > 0f)
            DrawMinimap(sb);

        // Hovering an edge indicator names the enemy types coming from there.
        if (!_menu.IsOpen && !_draftOpen)
        {
            foreach (var (spot, types) in _chevronLabels)
            {
                if (Vector2.Distance(_menuMouse, spot) > 36f)
                    continue;
                Vector2 size = font.MeasureString(types);
                float lx = MathHelper.Clamp(spot.X - size.X / 2f, 8f, Ctx.Width - size.X - 8f);
                float ly = MathHelper.Clamp(spot.Y + 28f, 8f, Ctx.Height - lh - 8f);
                sb.Draw(pixel, new Rectangle((int)lx - 6, (int)ly - 3, (int)size.X + 12, lh + 6),
                    Color.FromNonPremultiplied(8, 4, 20, 235));
                sb.DrawString(font, types, new Vector2(lx, ly), new Color(255, 170, 60));
            }
        }

        if (_buildMode)
            DrawBuildBar(sb);
        if (_draftOpen)
            DrawDraft(sb);

        if (_dead && !_menu.IsOpen && !_ascMenu.IsOpen)
        {
            sb.Draw(pixel, new Rectangle(0, 0, Ctx.Width, Ctx.Height), Color.FromNonPremultiplied(0, 0, 0, 120));
            CenterTitle(sb, _deathReason, 226, new Color(255, 60, 90), 0.9f);
            // Roomy leading: each line is its own beat, not a paragraph.
            int statY = 306, statStep = lh + 16;
            if (!_ascensionPending)
            {
                CenterText(sb, $"reached wave {_waveIndex + 1}   kills {_kills}   shards +{_runShards}",
                    statY, new Color(190, 210, 255));
                CenterText(sb, $"best {(int)(_save.BestTime / 60)}:{(int)_save.BestTime % 60:00}   total kills {_save.TotalKills}",
                    statY + statStep, Dim);
            }
            if (_ascensionPending)
            {
                // Just the reason, the dead lives (world pass), and the button.
                var rect = AscendButtonRect;
                NeonUI.Button(sb, font, pixel, rect, "A S C E N D", NeonPalette.Yellow,
                    rect.Contains(_menuMouse), 1.2f);
            }
            else
            {
                CenterText(sb, $"lives left: {MaxLives - _save.LivesLost}/{MaxLives} - at zero your shards reset",
                    statY + statStep * 2 + 10, new Color(255, 170, 60));
                var rows = DeathRowsNow;
                for (int i = 0; i < rows.Length; i++)
                    DrawMenuRow(sb, DeathRowRect(i), rows[i].Label, rows[i].Hint);
            }
        }

        if (_paused && !_menu.IsOpen && !_ascMenu.IsOpen)
            DrawPauseMenu(sb);

        _menu.Draw(sb, font, pixel, Ctx.Width, Ctx.Height);
        _ascMenu.Draw(sb, font, pixel, Ctx.Width, Ctx.Height);
        _cardEditor.Draw(sb, Ctx.MonoFont, pixel, Ctx.Width, Ctx.Height);
        _balanceEditor.Draw(sb, Ctx.MonoFont, pixel, Ctx.Width, Ctx.Height);
        if (_cardTestOpen)
            DrawCardTest(sb);
    }

    private Rectangle StartButtonRect => new(Ctx.Width - 220, Ctx.Height - 66, 200, 46);

    private Rectangle WaveSkipButtonRect => new(Ctx.Width - 220, Ctx.Height - 116, 200, 40);

    /// <summary>Fast Forward: the upcoming wave can be skipped when it was
    /// already beaten on this level during this ascension cycle.</summary>
    private bool WaveSkipAvailable =>
        _phase == WavePhase.Cleared && !_dead && !_levelComplete &&
        Skills.Stat(_save, "waveSkip") > 0f &&
        _nextIndex + 1 <= _save.WaveRecords.GetValueOrDefault(_level?.Name ?? "");

    private void SkipBeatenWave()
    {
        TowerFlash($"wave {_nextIndex + 1} skipped - beaten this cycle");
        _waveIndex = _nextIndex;
        _nextIndex = _waveIndex + 1;
        _nextWave = GetWave(_nextIndex);
        _nextPlan = BuildWavePlan(_nextWave);

        // The skipped wave's draft still fires: fast-forwarding gives up the
        // shards and kills, not the card picks.
        if (Skills.Stat(_save, "choose3") > 0f)
            OpenDraft();
    }

    private Rectangle AscendButtonRect => new(Ctx.Width / 2 - 120, 408, 240, 48);

    // Testing skip: sits immediately left of the start-wave button.
    private Rectangle SkipButtonRect => new(Ctx.Width - 356, Ctx.Height - 66, 128, 46);

    /// <summary>Testing: skip the running wave (despawn everything, no bounty)
    /// or, in an intermission, skip the upcoming wave without playing it.</summary>
    private void SkipWave()
    {
        if (_phase == WavePhase.Cleared)
        {
            _waveIndex = _nextIndex;
            _nextIndex = _waveIndex + 1;
            _nextWave = GetWave(_nextIndex);
            _nextPlan = BuildWavePlan(_nextWave);
            TowerFlash($"skipped ahead - next is wave {_nextIndex + 1}");
        }
        else
        {
            _enemies.Clear();
            foreach (var g in _groups)
                g.Queue.Clear();
            if (_phase == WavePhase.Incoming)
                _phase = WavePhase.Running;   // let the cleared transition fire
            TowerFlash("wave skipped");
        }
    }

    /// <summary>Tactical Overlay: a small top-right map of the whole arena —
    /// base, player, towers, walls, and every enemy as colored dots.</summary>
    private void DrawMinimap(SpriteBatch sb)
    {
        var pixel = Ctx.Pixel;
        const int Size = 176;
        var panel = new Rectangle(Ctx.Width - Size - 12, 42, Size, Size);
        float scale = (Size / 2f - 8f) / (ArenaRadius + 100f);
        Vector2 center = new(panel.X + Size / 2f, panel.Y + Size / 2f);

        Vector2 Map(Vector2 world)
        {
            Vector2 p = center + (world - _basePos) * scale;
            p.X = MathHelper.Clamp(p.X, panel.X + 2, panel.Right - 3);
            p.Y = MathHelper.Clamp(p.Y, panel.Y + 2, panel.Bottom - 3);
            return p;
        }

        void Dot(Vector2 world, Color color, int size)
        {
            Vector2 p = Map(world);
            sb.Draw(pixel, new Rectangle((int)p.X - size / 2, (int)p.Y - size / 2, size, size), color);
        }

        sb.Draw(pixel, panel, Color.FromNonPremultiplied(6, 3, 16, 215));
        var border = new Color(70, 75, 105);
        sb.Draw(pixel, new Rectangle(panel.X, panel.Y, panel.Width, 1), border);
        sb.Draw(pixel, new Rectangle(panel.X, panel.Bottom - 1, panel.Width, 1), border);
        sb.Draw(pixel, new Rectangle(panel.X, panel.Y, 1, panel.Height), border);
        sb.Draw(pixel, new Rectangle(panel.Right - 1, panel.Y, 1, panel.Height), border);

        // Walls as faint dots along each polygon edge.
        var wallDot = Color.FromNonPremultiplied(150, 130, 255, 130);
        foreach (var poly in _wallPolys)
            for (int i = 0; i < poly.Length; i++)
            {
                Vector2 a = poly[i], b = poly[(i + 1) % poly.Length];
                int steps = Math.Max(1, (int)(Vector2.Distance(a, b) * scale / 4f));
                for (int s = 0; s <= steps; s++)
                    Dot(Vector2.Lerp(a, b, s / (float)steps), wallDot, 1);
            }

        foreach (var t in _towers)
            Dot(t.Pos, t.Def.Color, 3);
        foreach (var e in _enemies)
            Dot(e.Pos, e.ColorFull, e.Boss ? 4 : 2);
        Dot(_basePos, Color.White, 5);
        Dot(_playerPos, PlayerColor, 4);
    }

    private void DrawSkipButton(SpriteBatch sb)
    {
        var rect = SkipButtonRect;
        NeonUI.Button(sb, Ctx.Font, Ctx.Pixel, rect, "SKIP >>", NeonPalette.Violet,
            rect.Contains(_menuMouse), 1f, false);
    }

    private void DrawStartButton(SpriteBatch sb)
    {
        var rect = StartButtonRect;
        NeonUI.Button(sb, Ctx.Font, Ctx.Pixel, rect, "START",
            NeonPalette.Cyan, rect.Contains(_menuMouse));
    }

    /// <summary>Compass rose: markers on the rim are the group's directions,
    /// with their spawn arcs (spread) sketched inward.</summary>
    private void DrawDial(SpriteBatch sb, List<float> dirs, float spread)
    {
        var font = Ctx.Font;
        var pixel = Ctx.Pixel;
        Vector2 c = DialCenter;
        float r = DialRadius;

        void Line(Vector2 a, Vector2 b, Color color, float width = 1f)
        {
            Vector2 d = b - a;
            sb.Draw(pixel, a, null, color, MathF.Atan2(d.Y, d.X), new Vector2(0f, 0.5f),
                new Vector2(d.Length(), width), SpriteEffects.None, 0f);
        }

        sb.Draw(pixel, new Rectangle((int)(c.X - r) - 26, (int)(c.Y - r) - 26,
            (int)(r * 2) + 52, (int)(r * 2) + 52), Color.FromNonPremultiplied(8, 4, 20, 210));

        // Rim.
        var rim = new Color(90, 100, 150);
        for (int i = 0; i < 48; i++)
        {
            float a0 = i / 48f * MathHelper.TwoPi;
            float a1 = (i + 1) / 48f * MathHelper.TwoPi;
            Line(c + new Vector2(MathF.Cos(a0), MathF.Sin(a0)) * r,
                 c + new Vector2(MathF.Cos(a1), MathF.Sin(a1)) * r, rim);
        }

        // 16 snap ticks; cardinals longer with labels.
        for (int i = 0; i < 16; i++)
        {
            float deg = i * 22.5f;
            Vector2 v = CompassVector(deg);
            bool cardinal = i % 4 == 0;
            Line(c + v * (r - (cardinal ? 14f : 7f)), c + v * r, cardinal ? Dim : rim);
            if (cardinal)
            {
                string label = CompassNames[i];
                Vector2 size = font.MeasureString(label);
                sb.DrawString(font, label, c + v * (r + 15f) - size / 2f, Dim);
            }
        }

        // Directions: spread wedge edges plus a marker on the rim.
        foreach (float deg in dirs)
        {
            foreach (float edge in new[] { deg - spread / 2f, deg + spread / 2f })
            {
                Vector2 ev = CompassVector(edge);
                Line(c + ev * (r * 0.35f), c + ev * r, Color.FromNonPremultiplied(57, 255, 20, 70));
            }
            Vector2 v = CompassVector(deg);
            Line(c + v * (r * 0.35f), c + v * r, new Color(57, 255, 20), 2f);

            Vector2 m = c + v * r;
            bool hover = Vector2.Distance(_menuMouse, m) < 15f;
            var mc = hover ? Color.White : Lime;
            sb.Draw(pixel, new Rectangle((int)m.X - 5, (int)m.Y - 5, 10, 10), mc);
            string dtext = $"{deg:0}";
            sb.DrawString(font, dtext, m + v * 22f - font.MeasureString(dtext) / 2f, mc);
        }

        if (dirs.Count == 0)
        {
            string any = "anywhere";
            sb.DrawString(font, any, c - font.MeasureString(any) / 2f, Faint);
        }

        // Ghost marker under the cursor when hovering empty rim space.
        Vector2 rel = _menuMouse - c;
        if (_dialDrag < 0 && rel.Length() < r + 26f &&
            !dirs.Any(d => Vector2.Distance(_menuMouse, c + CompassVector(d) * r) < 15f))
        {
            bool free = false;   // preview always shows the snapped position
            Vector2 gv = CompassVector(SnapCompass(CompassFromVector(rel), free));
            sb.Draw(pixel, new Rectangle((int)(c.X + gv.X * r) - 4, (int)(c.Y + gv.Y * r) - 4, 8, 8),
                Color.FromNonPremultiplied(0, 240, 255, 120));
        }
    }

    private void DrawBuildBar(SpriteBatch sb)
    {
        var font = Ctx.Font;
        var pixel = Ctx.Pixel;
        int lh = font.LineSpacing;

        CenterTitle(sb, "BUILD MODE", 78, Magenta, 0.7f);
        string hint = _aimingTower != null
            ? $"aiming {_aimingTower.Def.Name}   click: set marker   RMB: cancel"
            : _aimingFacing
                ? "click to place the aim marker   RMB: back"
                : _placing != null
                    ? $"placing {_placing.Name}   LMB: place   RMB: deselect"
                    : "bar: build   LMB turret: re-aim   RMB turret: remove   B/esc: resume";
        CenterText(sb, hint, 122, Faint);

        var unlocked = UnlockedTowers();
        for (int i = 0; i < unlocked.Count; i++)
        {
            var def = unlocked[i];
            var rect = BuildBarSlot(i, unlocked.Count);
            bool sel = _placing == def;
            int placed = TowerPlaced(def);
            int cap = TowerCap(def);

            var towerColor = new Color(def.Color.R, def.Color.G, def.Color.B);
            NeonUI.Frame(sb, pixel, rect, sel ? Color.White : towerColor,
                sel ? 1.8f : 0.9f, 6, true, sel ? 3 : 2);

            // Everything is measured against the slot: the name shrinks to fit
            // one line, the description wraps to two, nothing leaves the box.
            var small = Ctx.SmallFont;
            int slh = small.LineSpacing;
            int inner = rect.Width - 20;

            float nw = font.MeasureString(def.Name).X;
            float nscale = MathHelper.Clamp(inner / MathF.Max(nw, 1f), 0.7f, 1f);
            sb.DrawString(font, def.Name, new Vector2(rect.X + 10, rect.Y + 6),
                sel ? Color.White : towerColor, 0f, Vector2.Zero, nscale, SpriteEffects.None, 0f);

            int dy = rect.Y + 8 + lh;
            foreach (var dline in WrapText(def.Desc, small, inner, 2))
            {
                sb.DrawString(small, dline, new Vector2(rect.X + 10, dy), Faint);
                dy += slh;
            }
            sb.DrawString(small, $"{placed}/{cap} placed",
                new Vector2(rect.X + 10, rect.Bottom - slh - 6),
                placed < cap ? Lime : Faint);
        }
    }

    private void DrawDraft(SpriteBatch sb)
    {
        var font = Ctx.Font;
        var pixel = Ctx.Pixel;
        int lh = font.LineSpacing;
        int count = _draftOptions.Count;

        sb.Draw(pixel, new Rectangle(0, 0, Ctx.Width, Ctx.Height), Color.FromNonPremultiplied(0, 0, 0, 140));
        CenterTitle(sb, _draftIsLoadout
            ? "CHOOSE YOUR WEAPON"
            : _waveIndex < 0 ? "OPENING GAMBIT" : "CHOOSE ONE", 178, Magenta, 0.8f);

        for (int i = 0; i < count; i++)
        {
            var perk = _draftOptions[i];
            var rect = DraftRect(i, count);
            bool sel = i == _draftSel;
            var rc = RarityColor(perk.Rarity);

            // The border itself carries the rarity: each card keeps its own
            // design, picked from that rarity's set by its id.
            NeonUI.CardFrame(sb, pixel, rect, rc, perk.Rarity,
                NeonUI.VariantFor(perk.Id, perk.Rarity), sel, _lastDrawTime);

            // Name sits under a divider at the top, shrunk to fit if long.
            float nw = font.MeasureString(perk.Name).X;
            float ns = MathHelper.Clamp((rect.Width - 26) / MathF.Max(nw, 1f), 0.7f, 1f);
            sb.DrawString(font, perk.Name, new Vector2(rect.X + 12, rect.Y + 12),
                sel ? Color.White : rc, 0f, Vector2.Zero, ns, SpriteEffects.None, 0f);
            sb.Draw(pixel, new Rectangle(rect.X + 12, rect.Y + 14 + lh, rect.Width - 24, 1), rc * 0.5f);

            // Description wraps to fill the taller body.
            int ty = rect.Y + 24 + lh;
            string line = "";
            foreach (var w in perk.Desc.Split(' '))
            {
                if (font.MeasureString(line + w).X > rect.Width - 26 && line.Length > 0)
                {
                    sb.DrawString(font, line.TrimEnd(), new Vector2(rect.X + 12, ty), Dim);
                    ty += lh;
                    line = "";
                }
                line += w + " ";
            }
            if (line.Length > 0)
                sb.DrawString(font, line.TrimEnd(), new Vector2(rect.X + 12, ty), Dim);

            // Rarity name, centred along the bottom edge like a plaque.
            string rlabel = perk.Rarity.ToUpperInvariant();
            Vector2 rs = font.MeasureString(rlabel);
            sb.Draw(pixel, new Rectangle(rect.X + 12, rect.Bottom - lh - 14, rect.Width - 24, 1), rc * 0.5f);
            sb.DrawString(font, rlabel,
                new Vector2(rect.X + (rect.Width - rs.X) / 2f, rect.Bottom - lh - 8), rc);

            // Curated Pool: a BAN strip under each card while slots remain.
            if (!_draftIsLoadout && BanSlotsLeft > 0)
            {
                var ban = BanRect(i, count);
                bool hover = ban.Contains(_menuMouse);
                sb.Draw(pixel, ban, Color.FromNonPremultiplied(24, 8, 10, 235));
                var bc = hover ? new Color(255, 90, 130) : new Color(120, 55, 70);
                sb.Draw(pixel, new Rectangle(ban.X, ban.Y, ban.Width, 1), bc);
                sb.Draw(pixel, new Rectangle(ban.X, ban.Bottom - 1, ban.Width, 1), bc);
                string btxt = "BAN";
                Vector2 bs = font.MeasureString(btxt);
                sb.DrawString(font, btxt,
                    new Vector2(ban.X + (ban.Width - bs.X) / 2f, ban.Y + (ban.Height - bs.Y) / 2f),
                    hover ? new Color(255, 90, 130) : new Color(180, 100, 115));
            }
        }

        bool banning = !_draftIsLoadout && BanSlotsLeft > 0;
        string banHint = banning ? $"   B: ban ({BanSlotsLeft} left)" : "";
        string footer = _draftRerolls > 0
            ? $"click/enter: take   R: reroll ({_draftRerolls} left){banHint}   esc: skip"
            : $"click/enter: take{banHint}   esc: skip";
        CenterText(sb, footer, DraftRect(0, count).Bottom + (banning ? 52 : 24), Faint);
    }

    public override IEnumerable<string> DebugLines()
    {
        yield return $"mode     {_mode}";
        if (_mode != SwarmMode.Playing)
            yield break;
        yield return $"level    {_level?.Name}";
        yield return $"wave     {_waveIndex + 1} ({_phase})";
        yield return $"groups   {_groups.Count(g => g.Queue.Count > 0)}/{_groups.Count} pending";
        yield return $"enemies  {_enemies.Count} (+{_groups.Sum(g => g.Queue.Count)} queued)";
        yield return $"towers   {_towers.Count}";
        yield return $"perks    {_runPerks.Count} stats boosted";
        yield return $"cores    {_save.Cores}";
        yield return $"bullets  {_bullets.Count}";
        yield return $"base hp  {_baseHp:0}";
        yield return $"player   {_playerPos.X:0},{_playerPos.Y:0}";
    }

    public override IEnumerable<(Vector2 Pos, float Half, float Rotation)> DebugBounds()
    {
        if (_mode != SwarmMode.Playing)
            yield break;
        yield return (_playerPos, Ctx.Shapes.QuadHalf(PlayerSize, 55f), 0f);
        yield return (_basePos, Ctx.Shapes.QuadHalf(BaseSize, 95f), 0f);
        foreach (var ob in _obstacles)
            yield return (ObstacleCenter(ob), ob.Size, 0f);
        foreach (var e in _enemies)
            yield return (e.Pos, Ctx.Shapes.QuadHalf(e.Size, e.Size * 1.6f), 0f);
    }
}
