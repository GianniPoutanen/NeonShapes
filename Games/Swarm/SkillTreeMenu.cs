using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace NeonShapes;

/// <summary>
/// Radial skill tree: one root in the middle, branches spreading outward.
/// Middle-mouse drag pans, hover shows a tooltip, left click buys.
/// </summary>
public class SkillTreeMenu
{
    private const int NodeSize = 36;
    private const int RootSize = 46;

    public bool IsOpen;

    private readonly SwarmSave _save;
    private Vector2 _pan;            // tree-space point shown at screen center
    private bool _dragging;
    private Vector2 _dragMouseStart;
    private Vector2 _panStart;
    private Vector2 _mouse;
    private string _flash = "";
    private float _flashTime;

    // Upgrade editor (F2): palette of addable upgrades, drag nodes, per-stage
    // costs, parent linking, deletion, save to json.
    private bool _editMode;
    private SkillNode _selNode;
    private SkillNode _dragNode;
    private Vector2 _nodeDragMouse;
    private Vector2 _nodeStart;
    private int _editRow;
    private bool _linkParentMode;
    private SkillNode _linkDragFrom;   // MMB drag: draw a line to link nodes
    private int _paletteScroll;

    // Node-drag grid snapping, adjustable with [ and ].
    private static readonly float[] SnapSizes = { 1f, 5f, 10f, 20f, 40f };
    private int _snapIndex = 1;   // default 5px
    private float Snap => SnapSizes[_snapIndex];

    // Box selection: drag on empty space to lasso nodes, then move them together.
    private readonly List<SkillNode> _multiSel = new();
    private readonly List<(SkillNode Node, Vector2 Start)> _dragGroup = new();
    private bool _boxSelecting;
    private Vector2 _boxStart;

    private static Rectangle RectBetween(Vector2 a, Vector2 b) => new(
        (int)MathF.Min(a.X, b.X), (int)MathF.Min(a.Y, b.Y),
        (int)MathF.Abs(b.X - a.X), (int)MathF.Abs(b.Y - a.Y));

    /// <summary>An upgrade the palette can stamp into the tree, any number of times.</summary>
    private record Template(string Category, string IdBase, string Name, string Desc, string Icon,
        int MaxLevel, float BaseCost, float Growth, (string Key, float Val)[] Effects,
        string Currency = null);

    private static readonly Template[] Templates =
    {
        new("PLAYER ATTACK", "damage",    "Sharper Bolts",   "+0.5 damage /lv",        "*", 5, 5, 1.5f, new[] { ("damage", 0.5f) }),
        new("PLAYER ATTACK", "firerate",  "Rapid Fire",      "+12% fire rate /lv",     "^", 5, 12, 1.5f, new[] { ("fireRateMult", 0.12f) }),
        new("PLAYER ATTACK", "pierce",    "Piercing Bolts",  "+1 pierce /lv",          "=", 2, 45, 1.5f, new[] { ("pierce", 1f) }),
        new("PLAYER ATTACK", "twin",      "Twin Cannon",     "+1 bolt per shot",       "2", 1, 80, 1.5f, new[] { ("bulletCount", 1f) }),
        new("PLAYER ATTACK", "velocity",  "Hot Rounds",      "+15% bullet speed /lv",  ">", 3, 10, 1.5f, new[] { ("bulletSpeedMult", 0.15f) }),
        new("PLAYER ATTACK", "accuracy",  "Stabilizers",     "-25% bullet spread /lv", "|", 4, 8, 1.5f, new[] { ("accuracy", 0.25f) }),
        new("PLAYER ATTACK", "bigbore",   "Big Bore",        "+50% bullet size",       "0", 1, 35, 1.5f, new[] { ("bulletSizeMult", 0.5f) }),
        new("PLAYER ATTACK", "crit",      "Critical Strikes", "+5% crit chance /lv",   "x", 5, 20, 1.5f, new[] { ("critChance", 0.05f) }),
        new("PLAYER ATTACK", "critdmg",   "Lethal Strikes",  "+0.5x crit damage /lv",  "X", 4, 25, 1.5f, new[] { ("critDamage", 0.5f) }),
        new("PLAYER ATTACK", "crithaste", "Adrenal Crits",   "crits grant +10% fire rate for 4s /lv", "^", 2, 30, 1.5f, new[] { ("critHaste", 0.1f) }),
        new("PLAYER ATTACK", "critboom",  "Detonating Crits", "crit shots explode for 50% damage", "O", 1, 50, 1.5f, new[] { ("critBoom", 1f) }),
        new("PLAYER ATTACK", "critboomr", "Wider Detonation", "+25px crit blast /lv",  ">", 3, 25, 1.5f, new[] { ("critBoomRadius", 25f) }),
        new("PLAYER ATTACK", "critboomd", "Hotter Detonation", "+25% crit blast damage /lv", "*", 3, 25, 1.5f, new[] { ("critBoomDmg", 0.25f) }),
        new("PLAYER ATTACK", "longshot",  "Long Shots",      "+15% bullet range /lv",  "-", 3, 10, 1.5f, new[] { ("bulletRangeMult", 0.15f) }),

        new("PLAYER DEFENSE", "movespeed", "Swift Circle",   "+6% move speed /lv",     "~", 5, 3, 1.5f, new[] { ("moveSpeedMult", 0.06f) }),
        new("PLAYER DEFENSE", "maxhp",     "Vitality",       "+5 max hp /lv",          "+", 5, 10, 1.5f, new[] { ("maxHp", 5f) }),
        new("PLAYER DEFENSE", "regen",     "Regeneration",   "+0.5 hp per sec /lv",    "&", 3, 30, 1.5f, new[] { ("regen", 0.5f) }),
        new("PLAYER DEFENSE", "thickskin", "Thick Skin",     "-1 contact damage /lv",  "#", 3, 25, 1.5f, new[] { ("contactReduction", 1f) }),
        new("PLAYER DEFENSE", "shockwave", "Shockwave",      "hits blast nearby foes", "!", 1, 60, 1.5f, new[] { ("shockwave", 1f) }),
        new("PLAYER DEFENSE", "phasedash", "Phase Dash",     "-10% dash cooldown /lv", "/", 3, 15, 1.5f, new[] { ("dashCooldown", 0.1f) }),
        new("PLAYER DEFENSE", "quickfeet", "Quick Feet",     "+25% move speed while not shooting /lv", "Q", 3, 15, 1.5f, new[] { ("sprintBonus", 0.25f) }),

        new("PROCS", "splinter",      "Soul Splinters", "15% chance on hit to loose a seeking splinter", "s", 1, 40, 1.5f, new[] { ("splinterChance", 0.15f) }),
        new("PROCS", "splinterchance", "Splinter Bloom", "+10% splinter chance /lv", "%", 3, 20, 1.5f, new[] { ("splinterChance", 0.1f) }),
        new("PROCS", "splintercount", "Splinter Swarm", "+1 splinter per proc /lv",  "+", 2, 30, 1.5f, new[] { ("splinterCount", 1f) }),
        new("PROCS", "splinterdmg",   "Honed Splinters", "+1 splinter damage /lv",   "*", 3, 20, 1.5f, new[] { ("splinterDamage", 1f) }),
        new("PROCS", "chainjudge",    "Chain Judgement", "afflicted kills spread burn/chill to 2 nearby /lv", "J", 2, 45, 1.5f, new[] { ("chainJudge", 2f) }),
        new("PROCS", "bloodtide",     "Bloodtide",      "+2% damage per 25 kills this run /lv", "b", 3, 35, 1.5f, new[] { ("bloodtide", 0.02f) }),

        new("MACHINE GUN", "towermg",  "Machine Gun",  "+1 turret /lv",          "M", 1, 10, 1.5f, new[] { ("towerMachinegun", 1f) }),
        new("MACHINE GUN", "mgdamage", "AP Rounds",    "+0.5 turret damage /lv", "*", 5, 15, 1.5f, new[] { ("mgDamage", 0.5f) }),
        new("MACHINE GUN", "mgrate",   "Rapid Servos", "+15% turret rate /lv",   "^", 4, 20, 1.5f, new[] { ("mgRateMult", 0.15f) }),
        new("MACHINE GUN", "mgrange",  "Long Barrels", "+12% turret range /lv",  ">", 3, 20, 1.5f, new[] { ("mgRangeMult", 0.12f) }),
        new("MACHINE GUN", "mgpierce", "Drill Rounds", "+1 turret pierce /lv",   "=", 2, 40, 1.5f, new[] { ("mgPierce", 1f) }),
        new("MACHINE GUN", "mgdouble", "Double Tap",   "50% chance to fire a second bullet", "2", 1, 2, 2f, new[] { ("mgDouble", 0.5f) }, "cores"),
        new("MACHINE GUN", "mgrail",   "Railshot",     "turret bullets pierce everything",   "!", 1, 3, 2f, new[] { ("mgPiercing", 1f) }, "cores"),
        new("MACHINE GUN", "mgarc",    "Wide Mount",   "+10 deg turret arc /lv", "<", 3, 20, 1.5f, new[] { ("mgArc", 10f) }),

        new("CANNON", "towercannon", "Cannon",       "+1 cannon /lv",           "C", 1, 35, 1.5f, new[] { ("towerCannon", 1f) }),
        new("CANNON", "cannondmg",   "Siege Shells", "+2 cannon damage /lv",    "*", 4, 25, 1.5f, new[] { ("cannonDamage", 2f) }),
        new("CANNON", "cannonrate",  "Autoloader",   "+15% cannon rate /lv",    "^", 3, 30, 1.5f, new[] { ("cannonRateMult", 0.15f) }),
        new("CANNON", "cannonrange", "Rifled Barrel", "+12% cannon range /lv",  ">", 3, 20, 1.5f, new[] { ("cannonRangeMult", 0.12f) }),
        new("CANNON", "cannonpierce", "Heavy Bore",  "+1 shell pierce /lv",     "=", 2, 45, 1.5f, new[] { ("cannonPierce", 1f) }),
        new("CANNON", "cannonarc",   "Wide Cradle",  "+10 deg cannon arc /lv",  "<", 3, 25, 1.5f, new[] { ("cannonArc", 10f) }),
        new("CANNON", "cannonburst", "Bursting Shells", "shells explode on final impact", "O", 1, 2, 2f, new[] { ("cannonExplode", 1f) }, "cores"),
        new("CANNON", "cannonblastr", "Wider Burst",  "+20px shell blast /lv",   ">", 3, 1, 2f, new[] { ("cannonBlastRadius", 20f) }, "cores"),
        new("CANNON", "cannonblastd", "Packed Charges", "+25% shell blast damage /lv", "*", 3, 1, 2f, new[] { ("cannonBlastDmg", 0.25f) }, "cores"),
        new("CANNON", "cannonshrap", "Muzzle Shrapnel", "each shot sprays close-range shrapnel", "%", 1, 2, 2f, new[] { ("cannonShrapnel", 1f) }, "cores"),

        new("FLAMETHROWER", "towerflamer", "Flamethrower", "+1 flamethrower /lv", "F", 2, 30, 1.5f, new[] { ("towerFlamer", 1f) }),
        new("FLAMETHROWER", "flamedmg",   "Hotter Flames",    "+0.5 burn damage per tick /lv", "*", 4, 20, 1.5f, new[] { ("flameDamage", 0.5f) }),
        new("FLAMETHROWER", "flamedur",   "Lingering Burn",   "+1s burn duration /lv",  "&", 3, 20, 1.5f, new[] { ("flameDuration", 1f) }),
        new("FLAMETHROWER", "flamearc",   "Wide Nozzle",      "+10 deg flame arc /lv",  "<", 3, 20, 1.5f, new[] { ("flameArc", 10f) }),
        new("FLAMETHROWER", "flamerange", "Pressurized Tank", "+15% flame range /lv",   ">", 3, 20, 1.5f, new[] { ("flameRangeMult", 0.15f) }),
        new("FLAMETHROWER", "flamespeed", "Frenzied Pan",     "+30% jet pan speed /lv", "^", 3, 20, 1.5f, new[] { ("flameSpeed", 0.3f) }),
        new("FLAMETHROWER", "flamevuln",  "Melting Point",    "burning enemies take +15% damage /lv", "!", 3, 2, 2f, new[] { ("burnVuln", 0.15f) }, "cores"),
        new("FLAMETHROWER", "shotburn",   "Incendiary Rounds", "your shots ignite at full flamer strength", "f", 1, 60, 1.5f, new[] { ("shotBurn", 1f) }),
        new("FLAMETHROWER", "flametwin",  "Twin Nozzles",     "second jet, and jets deal direct damage", "2", 1, 3, 2f, new[] { ("flameTwin", 1f) }, "cores"),

        new("TESLA COIL", "towertesla", "Tesla Coil",   "+1 tesla coil /lv",       "Z", 1, 30, 1.5f, new[] { ("towerTesla", 1f) }),
        new("TESLA COIL", "teslazap",   "High Voltage", "+0.5 tesla damage /lv",   "*", 4, 20, 1.5f, new[] { ("teslaDamage", 0.5f) }),
        new("TESLA COIL", "teslachain", "Arc Splitter", "+1 chain jump /lv",       "+", 3, 30, 1.5f, new[] { ("teslaChain", 1f) }),
        new("TESLA COIL", "teslarate",  "Capacitors",   "+20% tesla rate /lv",     "^", 3, 25, 1.5f, new[] { ("teslaRateMult", 0.2f) }),
        new("TESLA COIL", "teslarange", "Conductors",   "+12% tesla range /lv",    ">", 3, 20, 1.5f, new[] { ("teslaRangeMult", 0.12f) }),
        new("TESLA COIL", "tesladisrupt", "Overload Protocol", "arcs hunt utility enemies and disable them", "U", 1, 3, 2f, new[] { ("teslaDisrupt", 1f) }, "cores"),

        new("MORTAR", "towermortar",  "Mortar",           "+1 mortar /lv",           "m", 2, 35, 1.5f, new[] { ("towerMortar", 1f) }),
        new("MORTAR", "mortardmg",    "Bigger Payload",   "+2 shell damage /lv",     "*", 4, 25, 1.5f, new[] { ("mortarDamage", 2f) }),
        new("MORTAR", "mortarradius", "Wider Blast",      "+20px blast radius /lv",  "O", 3, 25, 1.5f, new[] { ("mortarRadius", 20f) }),
        new("MORTAR", "mortarrate",   "Rapid Loaders",    "+20% mortar rate /lv",    "^", 3, 25, 1.5f, new[] { ("mortarRateMult", 0.2f) }),
        new("MORTAR", "mortarrange",  "Extended Barrels", "+15% mortar range /lv",   ">", 3, 20, 1.5f, new[] { ("mortarRangeMult", 0.15f) }),
        new("MORTAR", "mortarshrap",  "Shrapnel Shells",  "blasts spray radial shrapnel", "%", 1, 2, 2f, new[] { ("mortarShrapnel", 1f) }, "cores"),
        new("MORTAR", "mortarcascade", "Chain Detonation", "35% chance blasts cascade into smaller blasts", "C", 1, 3, 2f, new[] { ("mortarCascade", 0.35f) }, "cores"),

        new("REFLECTOR", "towerreflector", "Reflector",   "+1 bouncing beam /lv",    "r", 2, 35, 1.5f, new[] { ("towerReflector", 1f) }),
        new("REFLECTOR", "beamdmg",   "Focused Beam",     "+0.5 beam damage/s /lv",  "*", 4, 20, 1.5f, new[] { ("beamDamage", 0.5f) }),
        new("REFLECTOR", "beambounce", "Silvered Walls",  "+1 wall bounce /lv",      "s", 3, 30, 1.5f, new[] { ("beamBounce", 1f) }),
        new("REFLECTOR", "beamrange", "Long Beam",        "+15% beam length /lv",    ">", 3, 20, 1.5f, new[] { ("beamRangeMult", 0.15f) }),
        new("REFLECTOR", "beamburst", "Pulse Array",      "charges up, then a strobing 5x burst", "P", 1, 3, 2f, new[] { ("beamBurst", 1f) }, "cores"),

        new("STASIS FIELD", "towerstasis", "Stasis Field", "+1 stasis field /lv",  "S", 1, 30, 1.5f, new[] { ("towerStasis", 1f) }),
        new("STASIS FIELD", "stasisslow",  "Deep Freeze",  "+10% stasis slow /lv", "*", 3, 25, 1.5f, new[] { ("stasisSlow", 0.1f) }),
        new("STASIS FIELD", "stasisrange", "Wide Field",   "+15% stasis range /lv", ">", 3, 20, 1.5f, new[] { ("stasisRangeMult", 0.15f) }),

        new("CRYO PYLON", "towerpylon", "Cryo Pylon",  "+1 field slow pylon /lv", "P", 2, 25, 1.5f, new[] { ("towerPylon", 1f) }),
        new("CRYO PYLON", "pylonslow",  "Deep Chill",  "+10% pylon slow /lv",     "*", 3, 25, 1.5f, new[] { ("pylonSlow", 0.1f) }),
        new("CRYO PYLON", "pylonrange", "Wide Lattice", "+15% pylon range /lv",   ">", 3, 20, 1.5f, new[] { ("pylonRangeMult", 0.15f) }),
        new("CRYO PYLON", "pylonvuln",  "Brittle Cold", "slowed enemies take +15% damage /lv", "!", 3, 2, 2f, new[] { ("slowVuln", 0.15f) }, "cores"),
        new("CRYO PYLON", "shotchill",  "Frosted Rounds", "your shots chill at full pylon strength", "c", 1, 60, 1.5f, new[] { ("shotChill", 1f) }),
        new("CRYO PYLON", "pylonfreeze", "Flash Freeze", "15%/s chance to freeze enemies solid /lv", "F", 2, 2, 2f, new[] { ("pylonFreeze", 0.15f) }, "cores"),

        new("REPULSOR", "towerrepulsor", "Repulsor",       "+1 repulsor /lv",          "R", 1, 30, 1.5f, new[] { ("towerRepulsor", 1f) }),
        new("REPULSOR", "repulseforce",  "Heavy Impulse",  "+25% repulse force /lv",   "*", 3, 20, 1.5f, new[] { ("repulsorForce", 0.25f) }),
        new("REPULSOR", "repulserate",   "Quick Recharge", "+20% repulse recharge /lv", "^", 3, 25, 1.5f, new[] { ("repulsorRateMult", 0.2f) }),
        new("REPULSOR", "repulserange",  "Long Reach",     "+12% repulse range /lv",   ">", 3, 20, 1.5f, new[] { ("repulsorRangeMult", 0.12f) }),

        new("WALLS", "towerwall", "Barricade",       "+1 placeable wall /lv",   "#", 3, 20, 1.5f, new[] { ("towerWall", 1f) }),
        new("WALLS", "wallsize",  "Broad Barricade", "+20% barricade size /lv", "+", 3, 25, 1.5f, new[] { ("wallSizeMult", 0.2f) }),

        new("SHARD SIPHON", "towersiphon", "Shard Siphon", "+1 shard siphon /lv",       "$", 1, 30, 1.5f, new[] { ("towerSiphon", 1f) }),
        new("SHARD SIPHON", "siphonvalue", "Refinement",   "+10% siphoned value /lv",   "*", 3, 30, 1.6f, new[] { ("siphonBonus", 0.1f) }),
        new("SHARD SIPHON", "siphonrange", "Wide Intake",  "+15% siphon range /lv",     ">", 3, 15, 1.5f, new[] { ("siphonRangeMult", 0.15f) }),

        new("BASE", "basehp",     "Reinforced Core", "+5 base hp /lv",          "B", 4, 15, 1.5f, new[] { ("baseHp", 5f) }),
        new("BASE", "baserepair", "Nanite Repair",   "+1 base hp per wave /lv", "%", 3, 30, 1.5f, new[] { ("baseRepair", 1f) }),
        new("BASE", "thorns",     "Static Field",    "attackers take 1 dmg /lv", "T", 1, 50, 1.5f, new[] { ("thorns", 1f) }),
        new("BASE", "baseshock",  "Kinetic Plating", "base hits shove attackers", "K", 3, 35, 1.5f, new[] { ("baseShock", 1f) }),
        new("BASE", "guardpost",  "Guardian's Post", "+20% fire rate near the base /lv", "G", 3, 20, 1.5f, new[] { ("guardPost", 0.2f) }),
        new("BASE", "baseaura",   "Chilling Presence", "+100px base slow aura /lv", "S", 3, 30, 1.5f, new[] { ("baseSlowRadius", 100f) }),

        new("ECONOMY", "prospector", "Prospector", "+20% shard value /lv",   "$", 5, 8, 1.5f, new[] { ("shardValueMult", 0.2f) }),
        new("ECONOMY", "dividends",  "Dividends",  "+2 shards per wave /lv", "W", 3, 20, 1.5f, new[] { ("waveShards", 2f) }),
        new("ECONOMY", "interest",   "Compound Interest", "+5% banked shards per wave /lv", "I", 4, 30, 1.6f, new[] { ("waveInterest", 0.05f) }),
        new("ECONOMY", "magnet",     "Magnetism",  "+40px shard grab range /lv", "U", 3, 10, 1.5f, new[] { ("magnetRadius", 40f) }),

    };

    /// <summary>Ascension palette: big, run-defining upgrades bought with
    /// essence (1 per 100 lifetime shards). Kept separate from the shard tree.</summary>
    private static readonly Template[] AscTemplates =
    {
        new("ASCENSION", "ascadapt",   "Adaptation",  "unlock the choose-3 draft",       "3", 1, 1, 2f, new[] { ("choose3", 1f) }),
        new("ASCENSION", "asclife",    "Second Wind", "+1 life per cycle /lv",           "+", 2, 5, 2f, new[] { ("extraLife", 1f) }),
        new("ASCENSION", "ascdamage",  "Overclock",   "+10% ALL damage /lv",             "*", 5, 3, 1.6f, new[] { ("globalDamageMult", 0.1f) }),
        new("ASCENSION", "asclegacy",  "Legacy",      "keep 25% of shards on reset /lv", "$", 3, 4, 2f, new[] { ("legacy", 0.25f) }),
        new("ASCENSION", "ascwealth",  "Prosperity",  "+25% shard value /lv",            "%", 4, 3, 1.6f, new[] { ("shardValueMult", 0.25f) }),
        new("ASCENSION", "asccore",    "Iron Core",   "+10 base hp /lv",                 "B", 3, 3, 1.6f, new[] { ("baseHp", 10f) }),
        new("ASCENSION", "ascarsenal", "Arsenal",     "choose a weapon at level start",  "A", 1, 8, 2f, new[] { ("loadout", 1f) }),
        new("ASCENSION", "asckindling", "Kindling",   "+1% ALL damage per wave cleared, forever", "K", 1, 6, 2f, new[] { ("kindling", 0.01f) }),
        new("ASCENSION", "ascburn",    "Controlled Burn", "ascend anytime from level select", "C", 1, 3, 2f, new[] { ("controlledburn", 1f) }),
        new("ASCENSION", "ascsurplus", "War Surplus", "+1 machine gun turret, always", "M", 1, 4, 2f, new[] { ("towerMachinegun", 1f) }),
        new("ASCENSION", "ascmomentum", "Momentum",   "kills grant +1% speed for 5s (20 stacks)", "M", 1, 5, 2f, new[] { ("momentum", 0.01f) }),
        new("ASCENSION", "ascexecute", "Executioner", "your hits kill enemies below 15% hp", "E", 1, 6, 2f, new[] { ("executioner", 0.15f) }),
        new("ASCENSION", "ascfastfwd", "Fast Forward", "skip waves already beaten this cycle", ">", 1, 4, 2f, new[] { ("waveSkip", 1f) }),
        new("ASCENSION", "ascblueprint", "Blueprints", "your last tower layout auto-builds at run start", "b", 1, 6, 2f, new[] { ("blueprints", 1f) }),
        new("ASCENSION", "ascthreat", "Threat Analysis", "+5% damage per 100 lifetime kills of each type", "T", 1, 5, 2f, new[] { ("threatAnalysis", 0.05f) }),
        new("ASCENSION", "ascmap",    "Tactical Overlay", "minimap of the whole arena, top right", "#", 1, 3, 2f, new[] { ("minimap", 1f) }),

        new("AWAKENED CORE", "ascawaken", "Awakened Core", "the base fires at nearby enemies", "O", 1, 8, 2f, new[] { ("awakenedCore", 1f) }),
        new("AWAKENED CORE", "asccoredmg", "Core Focus",   "+2 core damage /lv",   "*", 4, 4, 1.7f, new[] { ("coreDamage", 2f) }),
        new("AWAKENED CORE", "asccorerate", "Core Cadence", "+25% core fire rate /lv", "^", 4, 4, 1.7f, new[] { ("coreRateMult", 0.25f) }),
        new("AWAKENED CORE", "asccorereach", "Core Reach",  "+15% core range /lv",  ">", 3, 3, 1.6f, new[] { ("coreRangeMult", 0.15f) }),

        new("TURRETS", "ascdepot",    "Ammo Depot", "+1 field depot: nearby turrets +25% rate", "D", 2, 4, 2f, new[] { ("towerDepot", 1f) }),
        new("TURRETS", "ascoverseer", "Overseer",   "turrets crit with your crit stats", "V", 1, 5, 2f, new[] { ("overseer", 1f) }),
        new("TURRETS", "ascfirectl",  "Fire Control", "tower cards can appear in the draft", "T", 1, 4, 2f, new[] { ("unlockTowerCards", 1f) }),

        new("ECONOMY", "ascvaults",  "Deep Vaults", "+5% banked shards per wave /lv", "I", 3, 4, 1.8f, new[] { ("waveInterest", 0.05f) }),
        new("ECONOMY", "ascwindfall", "Windfall",   "+10 shards per wave /lv",        "W", 3, 3, 1.6f, new[] { ("waveShards", 10f) }),
        new("ECONOMY", "ascstipend", "Stipend",     "+25 shards once per ascension /lv", "S", 3, 3, 1.6f, new[] { ("runStipend", 25f) }),
        new("ECONOMY", "ascscavenge", "Scavenger Drones", "expired shards bank at 50%", "G", 1, 3, 2f, new[] { ("scavenger", 0.5f) }),
        new("ECONOMY", "ascblood",   "Blood Money", "bosses 2x bounty, elites +50%",  "$", 1, 4, 2f, new[] { ("bloodMoney", 1f) }),
        new("ECONOMY", "ascjackpot", "Jackpot",     "+10% double-shard chance /lv",   "J", 3, 3, 1.6f, new[] { ("doubleShardChance", 0.1f) }),
        new("ECONOMY", "ascshiny",   "Gilded Ones", "5% of enemies spawn shining with 2x loot", "g", 1, 4, 2f, new[] { ("shinyChance", 0.05f) }),
        new("ECONOMY", "ascshinymore", "Gilded Horde", "+5% shining spawn chance /lv", "h", 3, 3, 1.7f, new[] { ("shinyChance", 0.05f) }),
        new("ECONOMY", "ascmidas",   "Midas Touch", "+1x shining loot /lv",           "M", 3, 4, 1.8f, new[] { ("shinyLoot", 1f) }),
        new("ECONOMY", "ascrefined", "Refined Essence", "-20 shards per essence point /lv", "F", 3, 5, 2f, new[] { ("essenceRate", 20f) }),

        new("DRAFT", "reroll",     "Second Look",  "+1 draft reroll /lv",   "?", 3, 2, 1.6f, new[] { ("rerolls", 1f) }),
        new("DRAFT", "luck",       "Fortune",      "better draft odds /lv", "L", 5, 2, 1.6f, new[] { ("luck", 1f) }),
        new("DRAFT", "choices",    "Wider Menu",   "draft shows 4 options", "4", 1, 4, 2f, new[] { ("choices", 1f) }),
        new("DRAFT", "unlockrare", "Rare Finds",   "rare cards can appear", "R", 1, 3, 2f, new[] { ("unlockRare", 1f) }),
        new("DRAFT", "unlockepic", "Epic Finds",   "epic cards can appear", "E", 1, 5, 2f, new[] { ("unlockEpic", 1f) }),
        new("DRAFT", "unlocklegendary", "Legendary Finds", "legendary cards appear", "!", 1, 8, 2f, new[] { ("unlockLegendary", 1f) }),
        new("DRAFT", "asccurate", "Curated Pool", "+1 draft ban slot /lv (BAN button in the draft)", "X", 4, 3, 2f, new[] { ("banSlots", 1f) }),
        new("DRAFT", "ascecho",   "Echo Draft",   "your first card each run applies twice", "2", 1, 5, 2f, new[] { ("echoDraft", 1f) }),
        new("DRAFT", "ascgambit", "Opening Gambit", "+1 free draft pick at run start /lv", "G", 2, 4, 2f, new[] { ("openingGambit", 1f) }),
    };

    /// <summary>Palette display rows: category headers interleaved with templates.</summary>
    private record PaletteEntry(string Header, Template T);

    private readonly List<PaletteEntry> _paletteEntries;

    private static List<PaletteEntry> BuildPaletteEntries(Template[] templates)
    {
        var rows = new List<PaletteEntry>();
        string current = null;
        foreach (var t in templates)
        {
            if (t.Category != current)
            {
                current = t.Category;
                rows.Add(new PaletteEntry(current, null));
            }
            rows.Add(new PaletteEntry(null, t));
        }
        return rows;
    }

    private const int PaletteX = 8, PaletteY = 44, PaletteW = 252;
    private int PaletteRowH => 24;

    private int PaletteVisible(int screenH) =>
        Math.Min(_paletteEntries.Count, Math.Max(1, (screenH - PaletteY - 105) / PaletteRowH));

    private Rectangle PaletteRowRect(int visIndex) =>
        new(PaletteX + 4, PaletteY + 26 + visIndex * PaletteRowH, PaletteW - 8, PaletteRowH - 2);

    private Rectangle PaletteArea(int screenH) =>
        new(PaletteX, PaletteY, PaletteW, 34 + PaletteVisible(screenH) * PaletteRowH);

    private static readonly Color Cyan = new(0, 240, 255);
    private static readonly Color Magenta = new(255, 40, 200);
    private static readonly Color Lime = new(57, 255, 20);
    private static readonly Color Dim = new(170, 180, 220);
    private static readonly Color Faint = new(120, 130, 170);
    private static readonly Color Red = new(255, 90, 130);
    private static readonly Color LockedColor = new(70, 75, 105);

    private readonly bool _asc;   // ascension mode: other tree, other currency

    /// <summary>Set when the player presses A to jump to the other tree;
    /// the scene swaps menus and clears this.</summary>
    public bool SwitchRequested;

    public SkillTreeMenu(SwarmSave save, bool ascension = false)
    {
        _save = save;
        _asc = ascension;
        _paletteEntries = BuildPaletteEntries(ascension ? AscTemplates : Templates);
    }

    // --- Mode plumbing: which tree, which levels dict, which currency ---
    private SkillTreeData Tree => _asc ? Skills.Asc : Skills.Main;
    private int Level(string id) => _asc ? _save.AscLevel(id) : _save.Level(id);
    private void SetLevel(string id, int lv)
    {
        if (_asc) _save.SetAscLevel(id, lv);
        else _save.SetLevel(id, lv);
    }

    private long Currency => _asc ? _save.Essence : _save.Shards;
    private string CurrencyName => _asc ? "essence" : "shards";

    private void SpendCurrency(long amount)
    {
        if (_asc) _save.EssenceSpent += amount;
        else _save.Shards -= amount;
    }

    private void RefundCurrency(long amount)
    {
        if (_asc) _save.EssenceSpent = Math.Max(0, _save.EssenceSpent - amount);
        else _save.Shards += amount;
    }

    private bool NodeUnlocked(SkillNode node)
    {
        if (string.IsNullOrEmpty(node.Requires))
            return true;
        var parent = Tree.ById(node.Requires);
        if (parent == null)
            return false;
        // Full-gate parents hold their children until every level is bought.
        int need = parent.GateFull && parent.MaxLevel > 0
            ? parent.MaxLevel
            : node.RequiresLevel;
        return Level(parent.Id) >= need;
    }

    // --- Per-node cost model: currency override + infinite upgradability ---

    private static bool IsMaxed(SkillNode node, int level) =>
        node.MaxLevel > 0 && level >= node.MaxLevel;

    private string NodeCurrency(SkillNode node) =>
        node.Currency ?? (_asc ? "essence" : "shards");

    private long NodeBalance(SkillNode node) => NodeCurrency(node) switch
    {
        "cores" => _save.Cores,
        "essence" => _save.Essence,
        _ => _save.Shards,
    };

    private void NodeSpend(SkillNode node, long amount)
    {
        switch (NodeCurrency(node))
        {
            case "cores": _save.Cores -= amount; break;
            case "essence": _save.EssenceSpent += amount; break;
            default: _save.Shards -= amount; break;
        }
    }

    private void NodeRefund(SkillNode node, long amount)
    {
        switch (NodeCurrency(node))
        {
            case "cores": _save.Cores += amount; break;
            case "essence": _save.EssenceSpent = Math.Max(0, _save.EssenceSpent - amount); break;
            default: _save.Shards += amount; break;
        }
    }

    /// <summary>The node's name at its current level (beep -> boop -> bop).</summary>
    private string DisplayName(SkillNode node) =>
        node.Names is { Count: > 0 }
            ? node.Names[Math.Clamp(Level(node.Id), 0, node.Names.Count - 1)]
            : node.Name;

    // Purchase juice: the node's name flies out of the button.
    private class FloatText
    {
        public string Text;
        public Vector2 Pos, Vel;
        public float Age, Life, Scale;
    }

    private readonly List<FloatText> _floaters = new();
    private static readonly Random FloatRng = new();
    private int _screenW, _screenH;

    // Rename mode (N in the editor): typed text replaces the node's name;
    // slashes split it into per-level names ("beep/boop/bop").
    private bool _renaming;
    private string _renameBuffer = "";

    private bool _closeWarned;   // one warning before leaving essence unspent

    private bool CanAffordAnyUpgrade() => Tree.All.Any(n =>
        !IsMaxed(n, Level(n.Id)) && NodeUnlocked(n) &&
        NodeBalance(n) >= Skills.Cost(n, Level(n.Id)));

    /// <summary>Escape pressed while this menu is open: cancel an in-progress
    /// rename instead of closing. True = consumed.</summary>
    public bool ConsumeEscape()
    {
        if (_renaming)
        {
            _renaming = false;
            return true;
        }
        return false;
    }

    /// <summary>Leaving the ascension screen with affordable upgrades warns
    /// once; the second attempt goes through. Other trees close freely.</summary>
    public bool TryClose()
    {
        if (_asc && !_closeWarned && CanAffordAnyUpgrade())
        {
            _closeWarned = true;
            Flash("essence unspent - you can afford an upgrade! press again to leave");
            return false;
        }
        _closeWarned = false;
        return true;
    }

    /// <summary>Harness: open the tree with the upgrade editor active.</summary>
    public void DebugEnterEdit()
    {
        IsOpen = true;
        _editMode = true;
        _selNode ??= Tree.All.FirstOrDefault(n => n.Effects is { Count: > 0 });
    }

    private float _time;   // drives the affordable-node glimmer
    private float _zoom = 1f;   // tree view zoom (wheel)

    /// <summary>Zoom keeping the tree point under the cursor fixed.</summary>
    private void ZoomBy(int wheelDelta, int screenW, int screenH)
    {
        Vector2 center = new(screenW / 2f, screenH / 2f);
        Vector2 treeAtMouse = _pan + (_mouse - center) / _zoom;
        _zoom = MathHelper.Clamp(_zoom * (wheelDelta > 0 ? 1.1f : 1f / 1.1f), 0.4f, 1.8f);
        _pan = treeAtMouse - (_mouse - center) / _zoom;
    }

    public void Update(float dt, InputHelper input, int screenW, int screenH)
    {
        _time += dt;
        _flashTime -= dt;
        for (int i = _floaters.Count - 1; i >= 0; i--)
        {
            var ft = _floaters[i];
            ft.Age += dt;
            ft.Pos += ft.Vel * dt;
            ft.Vel *= MathF.Exp(-1.2f * dt);
            if (ft.Age >= ft.Life)
                _floaters.RemoveAt(i);
        }

        if (!IsOpen)
        {
            _closeWarned = false;   // fresh warning each visit
            _renaming = false;
            return;
        }

        _mouse = input.MousePosition;
        _screenW = screenW;
        _screenH = screenH;

        // Rename mode swallows ALL input until enter/esc.
        if (_editMode && _renaming)
        {
            HandleRename(input);
            return;
        }

        if (input.Pressed(Keys.U) || input.Pressed(Keys.Tab))
        {
            if (TryClose())
                IsOpen = false;
            return;
        }

        // A jumps between the skill tree and the ascension tree (view mode only).
        // The ascension tree stays sealed until the first tree-burn.
        if (!_editMode && input.Pressed(Keys.A))
        {
            if (!_asc && _save.Ascensions == 0)
            {
                Flash("the ascension tree opens after your first ascension");
                return;
            }
            if (!TryClose())
                return;
            SwitchRequested = true;
            return;
        }

        if (input.Pressed(Keys.F2))
        {
            _editMode = !_editMode;
            _dragNode = null;
            _multiSel.Clear();
            _boxSelecting = false;
            Flash(_editMode ? "upgrade editor ON" : "upgrade editor OFF");
        }
        if (_editMode &&
            (input.Pressed(Keys.F5) || (input.Pressed(Keys.S) && input.Down(Keys.LeftControl))))
        {
            Tree.Save();
            Flash("skills.json saved");
        }

        // In edit mode, MMB starting on a node draws a link line instead of panning:
        // release on another node to make it require the drag source.
        if (_editMode)
        {
            if (input.MouseMiddlePressed)
            {
                var hit = HitTest(screenW, screenH);
                if (hit != null)
                    _linkDragFrom = hit;
            }
            if (_linkDragFrom != null && !input.MouseMiddleDown)
            {
                var target = HitTest(screenW, screenH);
                if (target != null && target != _linkDragFrom)
                {
                    if (WouldCycle(target, _linkDragFrom))
                        Flash("that would create a requirement loop");
                    else
                    {
                        target.Requires = _linkDragFrom.Id;
                        Flash($"{target.Name} now requires {_linkDragFrom.Name}");
                    }
                }
                _linkDragFrom = null;
            }
        }

        // Middle-mouse drag pans the tree (unless a link line is being drawn).
        if (input.MouseMiddleDown && _linkDragFrom == null)
        {
            if (!_dragging)
            {
                _dragging = true;
                _dragMouseStart = _mouse;
                _panStart = _pan;
            }
            _pan = _panStart - (_mouse - _dragMouseStart) / _zoom;
        }
        else
        {
            _dragging = false;
        }

        // View mode: the wheel zooms (edit mode routes it below).
        if (!_editMode && input.ScrollDelta != 0)
            ZoomBy(input.ScrollDelta, screenW, screenH);
        _pan.X = MathHelper.Clamp(_pan.X, -840f, 840f);
        _pan.Y = MathHelper.Clamp(_pan.Y, -640f, 640f);

        if (_editMode)
        {
            UpdateEditMode(input, screenW, screenH);
            return;
        }

        if (input.MouseLeftPressed)
        {
            var node = HitTest(screenW, screenH);
            if (node != null)
                TryBuy(node);
        }
        if (input.MouseRightPressed)
        {
            var node = HitTest(screenW, screenH);
            if (node != null)
                TryRefund(node);
        }
    }

    private int MaxStageRows => 8;

    private int EffectCount => _selNode?.Effects?.Count ?? 0;

    // Panel rows: max level, size, one per effect value, then cost rows.
    // Rows: max level, size, currency, gate, effects..., then cost rows.
    private int EditRowCount => _selNode == null
        ? 0
        : 4 + EffectCount + (_selNode.Costs == null ? 2 : 0) + Math.Min(_selNode.MaxLevel, MaxStageRows);

    /// <summary>Arrow-key step per effect key: whole numbers for counts/hp,
    /// quarters for damage-like stats, single percents for multipliers.</summary>
    private static float EffectStep(string key) => key switch
    {
        "pierce" or "bulletCount" or "rerolls" or "choices" or "towerMachinegun" or
        "waveShards" or "luck" or "choose3" or "unlockRare" or "unlockEpic" or
        "unlockLegendary" or "thorns" or "shockwave" or "contactReduction" or
        "maxHp" or "baseHp" or "mgPierce" or "baseShock" or "teslaChain" or
        "towerTesla" or "towerStasis" or "towerRepulsor" or "towerSiphon" or
        "towerCannon" or "towerWall" or "towerPylon" or "towerDepot" or "towerFlamer" or
        "towerMortar" or "towerReflector" or "beamBounce" or
        "unlockTowerCards" or "flameDuration" or "cannonPierce" or
        "loadout" or "extraLife" or "controlledburn" or "awakenedCore" or
        "overseer" or "bloodMoney" or "banSlots" or "echoDraft" or "waveSkip" or
        "blueprints" or "openingGambit" or "minimap" or "mgPiercing" or
        "cannonExplode" or "cannonShrapnel" or "flameTwin" or "teslaDisrupt" or
        "beamBurst" or "mortarShrapnel" => 1f,
        "cannonBlastRadius" => 5f,
        "mgDouble" or "pylonFreeze" or "mortarCascade" or "cannonBlastDmg" => 0.05f,
        "essenceRate" => 5f,
        "cannonDamage" or "coreDamage" or "mortarDamage" => 0.5f,
        "mortarRadius" => 5f,
        "beamDamage" => 0.25f,
        "mgArc" or "cannonArc" or "flameArc" => 5f,
        "flameDamage" => 0.25f,
        "flameSpeed" or "slowVuln" or "burnVuln" => 0.05f,
        "critDamage" => 0.25f,
        "runStipend" => 5f,
        "legacy" or "executioner" or "scavenger" or "doubleShardChance" or "shinyChance" => 0.05f,
        "shinyLoot" => 0.5f,
        "splinterCount" or "chainJudge" or "shotBurn" or "shotChill" or "critBoom" => 1f,
        "splinterDamage" => 0.5f,
        "baseSlowRadius" or "critBoomRadius" => 10f,
        "bloodtide" => 0.005f,
        "damage" or "mgDamage" or "teslaDamage" or "regen" or "baseRepair" => 0.25f,
        "magnetRadius" => 10f,
        _ => 0.01f,
    };

    private static string FormatSkillEffect(string key, float v) => key switch
    {
        "damage" => $"+{v:0.##} damage",
        "fireRateMult" => $"+{v * 100:0}% fire rate",
        "pierce" => $"+{v:0} pierce",
        "bulletCount" => $"+{v:0} bolt per shot",
        "bulletSpeedMult" => $"+{v * 100:0}% bullet speed",
        "accuracy" => $"-{v * 100:0}% bullet spread",
        "bulletSizeMult" => $"+{v * 100:0}% bullet size",
        "moveSpeedMult" => $"+{v * 100:0}% move speed",
        "maxHp" => $"+{v:0} max hp",
        "regen" => $"+{v:0.##} hp per sec",
        "contactReduction" => $"-{v:0} contact damage",
        "shockwave" => "hits blast nearby foes",
        "towerMachinegun" => $"+{v:0} machine gun turret",
        "mgDamage" => $"+{v:0.##} turret damage",
        "mgRateMult" => $"+{v * 100:0}% turret fire rate",
        "mgRangeMult" => $"+{v * 100:0}% turret range",
        "towerCannon" => $"+{v:0} cannon",
        "cannonDamage" => $"+{v:0.##} cannon damage",
        "cannonRateMult" => $"+{v * 100:0}% cannon fire rate",
        "cannonRangeMult" => $"+{v * 100:0}% cannon range",
        "cannonPierce" => $"+{v:0} shell pierce",
        "towerWall" => $"+{v:0} placeable barricade",
        "wallSizeMult" => $"+{v * 100:0}% barricade size",
        "loadout" => "choose a weapon at level start",
        "extraLife" => $"+{v:0} life per ascension cycle",
        "globalDamageMult" => $"+{v * 100:0}% ALL damage",
        "legacy" => $"keep {v * 100:0}% of shards on reset",
        "critDamage" => $"+{v:0.#}x crit damage",
        "runStipend" => $"+{v:0} shards once per ascension cycle",
        "kindling" => $"+{v * 100:0.#}% ALL damage per wave cleared, forever",
        "controlledburn" => "ascend anytime from level select",
        "waveSkip" => "skip waves already beaten this ascension cycle",
        "blueprints" => "your last tower layout auto-builds at run start",
        "openingGambit" => $"+{v:0} free draft pick at run start",
        "essenceRate" => $"-{v:0} shards per essence point",
        "threatAnalysis" => $"+{v * 100:0}% damage per 100 lifetime kills of each type",
        "minimap" => "minimap of the whole arena, top right",
        "momentum" => $"kills grant +{v * 100:0}% speed for 5s (20 stacks)",
        "executioner" => $"your hits kill enemies below {v * 100:0}% hp",
        "awakenedCore" => "the base fires at nearby enemies",
        "coreDamage" => $"+{v:0.#} core damage",
        "coreRateMult" => $"+{v * 100:0}% core fire rate",
        "coreRangeMult" => $"+{v * 100:0}% core range",
        "towerDepot" => $"+{v:0} ammo depot (nearby turrets +25% rate)",
        "overseer" => "turrets crit with your crit stats",
        "scavenger" => $"expired shards bank at {v * 100:0}%",
        "bloodMoney" => "bosses 2x bounty, elites +50%",
        "banSlots" => $"+{v:0} draft ban slot",
        "echoDraft" => "your first card each run applies twice",
        "doubleShardChance" => $"+{v * 100:0}% double-shard chance",
        "shinyChance" => $"+{v * 100:0}% shining spawn chance",
        "shinyLoot" => $"+{v:0.#}x shining loot",
        "guardPost" => $"+{v * 100:0}% fire rate near the base",
        "baseSlowRadius" => $"+{v:0}px base slow aura",
        "sprintBonus" => $"+{v * 100:0}% move speed while not shooting",
        "splinterChance" => $"+{v * 100:0}% splinter chance on hit",
        "splinterCount" => $"+{v:0} splinter per proc",
        "splinterDamage" => $"+{v:0.#} splinter damage",
        "chainJudge" => $"afflicted kills spread to {v:0} nearby",
        "bloodtide" => $"+{v * 100:0.#}% damage per 25 kills this run",
        "shotBurn" => "your shots ignite (full flamer strength)",
        "shotChill" => "your shots chill (full pylon strength)",
        "critHaste" => $"crits grant +{v * 100:0}% fire rate for 4s",
        "critBoom" => "crit shots explode",
        "critBoomRadius" => $"+{v:0}px crit blast radius",
        "critBoomDmg" => $"+{v * 100:0}% crit blast damage",
        "towerPylon" => $"+{v:0} cryo pylon",
        "pylonSlow" => $"+{v * 100:0}% pylon slow",
        "pylonRangeMult" => $"+{v * 100:0}% pylon range",
        "towerTesla" => $"+{v:0} tesla coil",
        "teslaDamage" => $"+{v:0.##} tesla damage",
        "teslaChain" => $"+{v:0} chain jump",
        "teslaRateMult" => $"+{v * 100:0}% tesla fire rate",
        "teslaRangeMult" => $"+{v * 100:0}% tesla range",
        "towerStasis" => $"+{v:0} stasis field",
        "stasisSlow" => $"+{v * 100:0}% stasis slow",
        "stasisRangeMult" => $"+{v * 100:0}% stasis range",
        "towerRepulsor" => $"+{v:0} repulsor",
        "repulsorForce" => $"+{v * 100:0}% repulse force",
        "repulsorRateMult" => $"+{v * 100:0}% repulse recharge",
        "repulsorRangeMult" => $"+{v * 100:0}% repulse range",
        "towerSiphon" => $"+{v:0} shard siphon",
        "siphonBonus" => $"+{v * 100:0}% siphoned shard value",
        "siphonRangeMult" => $"+{v * 100:0}% siphon range",
        "baseHp" => $"+{v:0} base hp",
        "baseRepair" => $"+{v:0.##} base hp per wave",
        "thorns" => $"base attackers take {v:0.#} dmg",
        "baseShock" => "base hits shove attackers back",
        "shardValueMult" => $"+{v * 100:0}% shard value",
        "waveShards" => $"+{v:0} shards per wave",
        "waveInterest" => $"+{v * 100:0}% banked shards per wave",
        "magnetRadius" => $"+{v:0}px shard grab range",
        "critChance" => $"+{v * 100:0}% crit chance",
        "bulletRangeMult" => $"+{v * 100:0}% bullet range",
        "dashCooldown" => $"-{v * 100:0}% dash cooldown",
        "mgPierce" => $"+{v:0} turret pierce",
        "mgArc" => $"+{v:0} deg turret aim arc",
        "cannonArc" => $"+{v:0} deg cannon aim arc",
        "towerFlamer" => $"+{v:0} flamethrower",
        "flameDamage" => $"+{v:0.##} burn damage per tick",
        "flameDuration" => $"+{v:0.#}s burn duration",
        "flameArc" => $"+{v:0} deg flame arc",
        "flameRangeMult" => $"+{v * 100:0}% flame range",
        "flameSpeed" => $"+{v * 100:0}% jet pan speed",
        "slowVuln" => $"slowed enemies take +{v * 100:0}% damage",
        "burnVuln" => $"burning enemies take +{v * 100:0}% damage",
        "mgDouble" => $"{v * 100:0}% chance to fire a second bullet",
        "mgPiercing" => "turret bullets pierce everything",
        "cannonExplode" => "shells explode on final impact",
        "cannonBlastRadius" => $"+{v:0}px shell blast radius",
        "cannonBlastDmg" => $"+{v * 100:0}% shell blast damage",
        "cannonShrapnel" => "each shot sprays close-range shrapnel",
        "flameTwin" => "second jet, and jets deal direct damage",
        "teslaDisrupt" => "arcs hunt utility enemies and disable them",
        "pylonFreeze" => $"{v * 100:0}%/s chance to freeze enemies solid",
        "beamBurst" => "charges up, then a strobing 5x burst",
        "mortarShrapnel" => "blasts spray radial shrapnel",
        "mortarCascade" => $"{v * 100:0}% chance blasts cascade",
        "unlockTowerCards" => "tower cards can appear in the draft",
        "towerMortar" => $"+{v:0} mortar",
        "mortarDamage" => $"+{v:0.#} shell damage",
        "mortarRadius" => $"+{v:0}px blast radius",
        "mortarRateMult" => $"+{v * 100:0}% mortar fire rate",
        "mortarRangeMult" => $"+{v * 100:0}% mortar range",
        "towerReflector" => $"+{v:0} reflector beam",
        "beamDamage" => $"+{v:0.##} beam damage per second",
        "beamBounce" => $"+{v:0} wall bounce",
        "beamRangeMult" => $"+{v * 100:0}% beam length",
        "choose3" => "unlock the draft",
        "rerolls" => $"+{v:0} draft reroll",
        "choices" => $"+{v:0} draft option",
        "luck" => "better draft odds",
        "unlockRare" => "rare cards can appear",
        "unlockEpic" => "epic cards can appear",
        "unlockLegendary" => "legendary cards can appear",
        _ => $"+{v:0.##} {key}",
    };

    /// <summary>Regenerate the node's description after an effect value edit.</summary>
    private static void RefreshDesc(SkillNode node)
    {
        if (node.Effects == null || node.Effects.Count == 0)
            return;
        string desc = string.Join(", ", node.Effects.Select(e => FormatSkillEffect(e.Key, e.Value)));
        if (node.MaxLevel > 1)
            desc += " /lv";
        node.Desc = desc;
    }

    private static void ResizeNode(SkillNode node, int delta) =>
        node.Size = Math.Clamp(NodeSizeOf(node) + delta, 20, 120);

    private void EnsureExplicitCosts(SkillNode node)
    {
        if (node.Costs != null)
            return;
        node.Costs = new List<float>();
        for (int i = 0; i < node.MaxLevel; i++)
            node.Costs.Add(Skills.Cost(node, i));
    }

    private void SetMaxLevel(SkillNode node, int value)
    {
        value = Math.Clamp(value, 0, 99);   // 0 = infinite upgradability
        if (value == 0)
            node.Costs = null;   // infinite nodes scale by base x growth
        else if (node.Costs != null)
        {
            while (node.Costs.Count < value)
                node.Costs.Add(MathF.Ceiling(node.Costs[^1] * node.CostGrowth));
            while (node.Costs.Count > value)
                node.Costs.RemoveAt(node.Costs.Count - 1);
        }
        node.MaxLevel = value;
    }

    private static readonly string[] CurrencyCycle = { null, "shards", "cores", "essence" };

    private void CycleCurrency(SkillNode node, int dir)
    {
        int idx = Array.IndexOf(CurrencyCycle, node.Currency);
        idx = (idx + dir + CurrencyCycle.Length) % CurrencyCycle.Length;
        node.Currency = CurrencyCycle[idx];
    }

    private void AddFromTemplate(Template t)
    {
        string id = t.IdBase;
        int n = 2;
        while (Tree.ById(id) != null)
            id = t.IdBase + n++;
        var node = new SkillNode
        {
            Id = id,
            Name = t.Name,
            Desc = t.Desc,
            Icon = t.Icon,
            X = MathF.Round(_pan.X / Snap) * Snap,
            Y = MathF.Round(_pan.Y / Snap) * Snap,
            MaxLevel = t.MaxLevel,
            BaseCost = t.BaseCost,
            Currency = t.Currency,
            CostGrowth = t.Growth,
            Effects = t.Effects.ToDictionary(e => e.Key, e => e.Val),
        };
        Tree.AddNode(node);
        _selNode = node;
        _editRow = 0;
        Flash($"added {t.Name} ({id}) - drag to place");
    }

    private static bool WouldCycle(SkillNode child, SkillNode parent)
    {
        var cur = parent;
        int guard = 200;
        while (cur != null && guard-- > 0)
        {
            if (cur == child)
                return true;
            cur = cur.Requires == null ? null : Skills.Main.ById(cur.Requires) ?? Skills.Asc.ById(cur.Requires);
        }
        return false;
    }

    private void UpdateEditMode(InputHelper input, int screenW, int screenH)
    {
        // Parent-link mode: the next node clicked becomes the parent.
        if (_linkParentMode)
        {
            if (input.MouseRightPressed || input.Pressed(Keys.P))
            {
                _linkParentMode = false;
                return;
            }
            if (input.MouseLeftPressed)
            {
                var target = HitTest(screenW, screenH);
                if (target != null && target != _selNode)
                {
                    if (WouldCycle(_selNode, target))
                        Flash("that would create a requirement loop");
                    else
                    {
                        _selNode.Requires = target.Id;
                        Flash($"{_selNode.Name} now requires {target.Name}");
                    }
                }
                _linkParentMode = false;
            }
            return;
        }

        // Palette: wheel scrolls, clicks stamp a new node instance into the tree
        // (category header rows are labels, not buttons).
        if (PaletteArea(screenH).Contains(_mouse))
        {
            if (input.ScrollDelta != 0)
                _paletteScroll = Math.Clamp(_paletteScroll - input.ScrollDelta / 120 * 3,
                    0, Math.Max(0, _paletteEntries.Count - PaletteVisible(screenH)));
            if (input.MouseLeftPressed)
            {
                for (int i = 0; i < PaletteVisible(screenH); i++)
                {
                    int idx = _paletteScroll + i;
                    if (idx < _paletteEntries.Count && _paletteEntries[idx].T != null &&
                        PaletteRowRect(i).Contains(_mouse))
                        AddFromTemplate(_paletteEntries[idx].T);
                }
                return;
            }
        }
        else if (input.ScrollDelta != 0)
        {
            // Wheel over a node resizes it; over empty space it zooms.
            var over = HitTest(screenW, screenH);
            if (over != null)
            {
                _selNode = over;
                ResizeNode(over, Math.Sign(input.ScrollDelta) * 2);
                Flash($"{over.Name} size {NodeSizeOf(over)}px");
            }
            else
            {
                ZoomBy(input.ScrollDelta, screenW, screenH);
            }
        }

        if (input.MouseLeftPressed)
        {
            var hit = HitTest(screenW, screenH);
            if (hit != null)
            {
                // Dragging a box-selected node moves the whole selection;
                // grabbing anything else collapses back to a single node.
                if (!_multiSel.Contains(hit))
                    _multiSel.Clear();
                _dragGroup.Clear();
                if (_multiSel.Count > 0)
                    foreach (var n in _multiSel)
                        _dragGroup.Add((n, new Vector2(n.X, n.Y)));
                else
                    _dragGroup.Add((hit, new Vector2(hit.X, hit.Y)));
                _dragNode = hit;
                _selNode = hit;
                _nodeDragMouse = _mouse;
            }
            else if (!PaletteArea(screenH).Contains(_mouse))
            {
                // Empty space: start a rubber-band selection box.
                _boxSelecting = true;
                _boxStart = _mouse;
                _multiSel.Clear();
            }
        }
        if (_boxSelecting && !input.MouseLeftDown)
        {
            _boxSelecting = false;
            var box = RectBetween(_boxStart, _mouse);
            foreach (var n in Tree.All)
            {
                Vector2 p = NodeScreen(n, screenW, screenH);
                if (p.X >= box.Left && p.X <= box.Right && p.Y >= box.Top && p.Y <= box.Bottom)
                    _multiSel.Add(n);
            }
            if (_multiSel.Count > 0)
                Flash($"{_multiSel.Count} nodes selected - drag any of them to move the group");
        }
        if (_dragNode != null)
        {
            if (input.MouseLeftDown)
            {
                Vector2 d = (_mouse - _nodeDragMouse) / _zoom;
                foreach (var (n, start) in _dragGroup)
                {
                    n.X = MathF.Round((start.X + d.X) / Snap) * Snap;
                    n.Y = MathF.Round((start.Y + d.Y) / Snap) * Snap;
                }
            }
            else
            {
                _dragNode = null;
            }
        }

        // [ and ] step the drag-snap grid down/up.
        if (input.Pressed(Keys.OemOpenBrackets) && _snapIndex > 0)
        {
            _snapIndex--;
            Flash($"snap grid: {Snap:0}px");
        }
        if (input.Pressed(Keys.OemCloseBrackets) && _snapIndex < SnapSizes.Length - 1)
        {
            _snapIndex++;
            Flash($"snap grid: {Snap:0}px");
        }

        if (_selNode == null)
            return;

        if (input.Pressed(Keys.N))
        {
            _renaming = true;
            _renameBuffer = _selNode.Names is { Count: > 0 }
                ? string.Join("/", _selNode.Names)
                : _selNode.Name;
            return;
        }
        if (input.Pressed(Keys.P))
        {
            _linkParentMode = true;
            return;
        }
        if (input.Pressed(Keys.O))
        {
            _selNode.Requires = null;
            Flash($"{_selNode.Name} no longer requires anything");
        }
        if (input.Pressed(Keys.R))
        {
            _selNode.Costs = null;
            _editRow = 0;
            Flash("costs reset to base cost x growth");
        }
        if (input.Pressed(Keys.Delete))
        {
            Flash($"deleted {_selNode.Name} ({_selNode.Id})");
            _multiSel.Remove(_selNode);
            Tree.RemoveNode(_selNode);
            _selNode = null;
            _editRow = 0;
            return;
        }

        int rows = EditRowCount;
        if (input.Pressed(Keys.Up)) _editRow = (_editRow + rows - 1) % rows;
        if (input.Pressed(Keys.Down)) _editRow = (_editRow + 1) % rows;
        _editRow = Math.Clamp(_editRow, 0, rows - 1);

        int dir = (input.Pressed(Keys.Right) ? 1 : 0) - (input.Pressed(Keys.Left) ? 1 : 0);
        if (dir == 0)
            return;
        bool big = input.Down(Keys.LeftShift) || input.Down(Keys.RightShift) ||
            input.Down(Keys.LeftControl) || input.Down(Keys.RightControl);

        int effects = EffectCount;
        if (_editRow == 0)
        {
            SetMaxLevel(_selNode, _selNode.MaxLevel + dir);
        }
        else if (_editRow == 1)
        {
            ResizeNode(_selNode, dir * (big ? 10 : 2));
        }
        else if (_editRow == 2)
        {
            CycleCurrency(_selNode, dir);
        }
        else if (_editRow == 3)
        {
            _selNode.GateFull = !_selNode.GateFull;   // any nudge flips it
        }
        else if (_editRow < 4 + effects)
        {
            // Effect value per level, e.g. damage 0.5 -> 2 or fire rate 12% -> 20%.
            string key = _selNode.Effects.Keys.ElementAt(_editRow - 4);
            float step = EffectStep(key) * (big ? 5f : 1f);
            _selNode.Effects[key] = MathF.Round(
                MathHelper.Clamp(_selNode.Effects[key] + dir * step, 0f, 10000f), 3);
            RefreshDesc(_selNode);
        }
        else if (_selNode.Costs == null && _editRow == 4 + effects)
        {
            _selNode.BaseCost = MathHelper.Clamp(_selNode.BaseCost + dir * (big ? 10 : 1), 0f, 100000f);
        }
        else if (_selNode.Costs == null && _editRow == 5 + effects)
        {
            _selNode.CostGrowth = MathF.Round(
                MathHelper.Clamp(_selNode.CostGrowth + dir * (big ? 0.25f : 0.05f), 1f, 5f), 2);
        }
        else if (_selNode.MaxLevel > 0)
        {
            // Individual stage cost: editing one switches to explicit costs
            // (infinite nodes stay on the base x growth formula).
            int stage = _editRow - effects - (_selNode.Costs == null ? 6 : 4);
            EnsureExplicitCosts(_selNode);
            if (stage >= 0 && stage < _selNode.Costs.Count)
            {
                _selNode.Costs[stage] = MathHelper.Clamp(
                    _selNode.Costs[stage] + dir * (big ? 10 : 1), 0f, 100000f);
                _editRow = 4 + effects + stage;   // base/growth rows just disappeared
            }
        }
    }

    private Vector2 NodeScreen(SkillNode node, int screenW, int screenH) =>
        new(screenW / 2f + (node.Position.X - _pan.X) * _zoom,
            screenH / 2f + (node.Position.Y - _pan.Y) * _zoom);

    private static int NodeSizeOf(SkillNode node) =>
        node.Size > 0 ? node.Size : string.IsNullOrEmpty(node.Requires) ? RootSize : NodeSize;

    private SkillNode HitTest(int screenW, int screenH)
    {
        foreach (var node in Tree.All)
        {
            float half = NodeSizeOf(node) / 2f * _zoom + 4f;
            Vector2 p = NodeScreen(node, screenW, screenH);
            if (MathF.Abs(_mouse.X - p.X) <= half && MathF.Abs(_mouse.Y - p.Y) <= half)
                return node;
        }
        return null;
    }

    private void TryBuy(SkillNode node)
    {
        int level = Level(node.Id);
        if (!NodeUnlocked(node))
        {
            Flash($"requires {Tree.ById(node.Requires)?.Name ?? node.Requires}");
            return;
        }
        if (IsMaxed(node, level))
        {
            Flash($"{node.Name} is maxed");
            return;
        }
        long cost = Skills.Cost(node, level);
        if (NodeBalance(node) < cost)
        {
            Flash($"not enough {NodeCurrency(node)}");
            return;
        }
        NodeSpend(node, cost);
        SetLevel(node.Id, level + 1);
        _save.Save();
        Flash($"{DisplayName(node)} -> lv{level + 1}");

        // The (possibly new) name bursts out of the button.
        Vector2 origin = NodeScreen(node, _screenW, _screenH);
        for (int i = 0; i < 3; i++)
            _floaters.Add(new FloatText
            {
                Text = DisplayName(node),
                Pos = origin,
                Vel = new Vector2((float)(FloatRng.NextDouble() - 0.5) * 120f,
                    -70f - (float)FloatRng.NextDouble() * 60f),
                Life = 0.9f + i * 0.15f,
                Scale = i == 0 ? 1.3f : 0.8f,
            });
    }

    /// <summary>RMB: sell the node's last level back for its full cost.</summary>
    private void TryRefund(SkillNode node)
    {
        int level = Level(node.Id);
        if (level <= 0)
        {
            Flash($"{node.Name} has no levels to refund");
            return;
        }
        long refund = Skills.Cost(node, level - 1);
        NodeRefund(node, refund);
        SetLevel(node.Id, level - 1);
        _save.Save();
        Flash($"{node.Name} -> lv{level - 1}   +{refund} {NodeCurrency(node)}");
    }

    private void Flash(string message)
    {
        _flash = message;
        _flashTime = 1.6f;
    }

    /// <summary>Rename typing: letters/digits/space/dash, '/' splits per-level
    /// names, backspace deletes, enter commits, esc cancels.</summary>
    private void HandleRename(InputHelper input)
    {
        if (input.Pressed(Keys.Escape))
        {
            _renaming = false;
            return;
        }
        if (input.Pressed(Keys.Enter))
        {
            _renaming = false;
            string text = _renameBuffer.Trim();
            if (text.Length == 0)
                return;
            if (text.Contains('/'))
            {
                var names = text.Split('/').Select(s => s.Trim())
                    .Where(s => s.Length > 0).ToList();
                if (names.Count > 0)
                {
                    _selNode.Names = names;
                    _selNode.Name = names[0];
                    Flash($"named: {string.Join(" -> ", names)}");
                }
            }
            else
            {
                _selNode.Name = text;
                _selNode.Names = null;
                Flash($"renamed to {text}");
            }
            return;
        }
        if (input.Pressed(Keys.Back) && _renameBuffer.Length > 0)
            _renameBuffer = _renameBuffer[..^1];

        bool shift = input.Down(Keys.LeftShift) || input.Down(Keys.RightShift);
        for (Keys k = Keys.A; k <= Keys.Z; k++)
            if (input.Pressed(k))
            {
                char c = (char)('a' + (k - Keys.A));
                _renameBuffer += shift ? char.ToUpperInvariant(c) : c;
            }
        for (Keys k = Keys.D0; k <= Keys.D9; k++)
            if (input.Pressed(k))
                _renameBuffer += (char)('0' + (k - Keys.D0));
        if (input.Pressed(Keys.Space)) _renameBuffer += ' ';
        if (input.Pressed(Keys.OemMinus)) _renameBuffer += '-';
        if (input.Pressed(Keys.OemQuestion)) _renameBuffer += '/';
    }

    public void Draw(SpriteBatch sb, SpriteFont font, Texture2D pixel, int screenW, int screenH)
    {
        if (!IsOpen)
            return;

        int lh = font.LineSpacing;
        sb.Draw(pixel, new Rectangle(0, 0, screenW, screenH), Color.FromNonPremultiplied(2, 1, 8, 215));

        // Connections first, then nodes on top.
        foreach (var node in Tree.All)
        {
            if (string.IsNullOrEmpty(node.Requires))
                continue;
            var parent = Tree.ById(node.Requires);
            if (parent == null)
                continue;
            bool lit = NodeUnlocked(node);
            DrawLine(sb, pixel,
                NodeScreen(parent, screenW, screenH), NodeScreen(node, screenW, screenH),
                lit ? Color.FromNonPremultiplied(0, 240, 255, 120) : Color.FromNonPremultiplied(70, 75, 105, 120),
                lit ? 2f : 1f);
        }

        SkillNode hovered = HitTest(screenW, screenH);
        foreach (var node in Tree.All)
            DrawNode(sb, font, pixel, node, screenW, screenH, node == hovered);

        // Header / footer.
        sb.DrawString(font, _asc ? "ASCENSION" : "SKILL TREE", new Vector2(18, 12),
            _asc ? new Color(255, 200, 40) : Magenta);
        sb.DrawString(font, $"{CurrencyName}: {Currency}", new Vector2(18, 12 + lh),
            _asc ? new Color(255, 200, 40) : Lime);
        sb.DrawString(font, _asc
                ? $"next ascension mints +{_save.PendingEssence} essence " +
                  $"({_save.TotalShardsEarned - _save.ShardsConverted} shards gathered, {Skills.EssenceDivisor(_save)} = 1)"
                : $"cores: {_save.Cores}",
            new Vector2(18, 12 + lh * 2), _asc ? Faint : Magenta);
        string switchHint = _asc ? "A: skill tree   "
            : _save.Ascensions > 0 ? "A: ascension   " : "";
        var hintFont = NeonUI.SmallFont ?? font;
        sb.DrawString(hintFont, _editMode
                ? $"drag: move (box-select empty space)   [ ]: snap {Snap:0}px   wheel: resize   MMB: link   ctrl+S: save   F2: done"
                : $"LMB: buy   RMB: refund   MMB drag: pan   {switchHint}F2: upgrade editor   U/esc: close",
            new Vector2(18, screenH - hintFont.LineSpacing - 12), Faint);
        if (_flashTime > 0f)
            sb.DrawString(font, _flash, new Vector2(18, screenH - lh * 2 - 16),
                _flash.StartsWith("not") || _flash.StartsWith("requires") ? Red : Lime);

        if (_editMode)
        {
            string banner = _linkParentMode
                ? $"click the new parent for {_selNode?.Name}   (RMB: cancel)"
                : "UPGRADE EDITOR";
            sb.DrawString(font, banner,
                new Vector2(screenW - font.MeasureString(banner).X - 18, 12),
                _linkParentMode ? Lime : Magenta);
            // Link line being drawn from a node to the cursor.
            if (_linkDragFrom != null)
                DrawLine(sb, pixel, NodeScreen(_linkDragFrom, screenW, screenH), _mouse, Lime, 2f);

            // Tree-origin crosshair: where 0,0 sits, so layouts stay anchored.
            Vector2 origin = new(screenW / 2f - _pan.X * _zoom, screenH / 2f - _pan.Y * _zoom);
            var oc = Color.FromNonPremultiplied(255, 40, 200, 130);
            sb.Draw(pixel, new Rectangle((int)origin.X - 24, (int)origin.Y, 48, 1), oc);
            sb.Draw(pixel, new Rectangle((int)origin.X, (int)origin.Y - 24, 1, 48), oc);
            sb.DrawString(font, "0,0", new Vector2(origin.X + 6, origin.Y + 4), oc);

            // Rubber-band selection box.
            if (_boxSelecting)
            {
                var box = RectBetween(_boxStart, _mouse);
                var bc = Color.FromNonPremultiplied(0, 240, 255, 160);
                sb.Draw(pixel, new Rectangle(box.X, box.Y, box.Width, 1), bc);
                sb.Draw(pixel, new Rectangle(box.X, box.Bottom, box.Width, 1), bc);
                sb.Draw(pixel, new Rectangle(box.X, box.Y, 1, box.Height), bc);
                sb.Draw(pixel, new Rectangle(box.Right, box.Y, 1, box.Height), bc);
                sb.Draw(pixel, box, Color.FromNonPremultiplied(0, 240, 255, 16));
            }

            // Gold halo on every box-selected node.
            var gold = new Color(255, 200, 40);
            foreach (var n in _multiSel)
            {
                Vector2 p = NodeScreen(n, screenW, screenH);
                int half = NodeSizeOf(n) / 2 + 5;
                var r = new Rectangle((int)p.X - half, (int)p.Y - half, half * 2, half * 2);
                sb.Draw(pixel, new Rectangle(r.X, r.Y, r.Width, 1), gold);
                sb.Draw(pixel, new Rectangle(r.X, r.Bottom - 1, r.Width, 1), gold);
                sb.Draw(pixel, new Rectangle(r.X, r.Y, 1, r.Height), gold);
                sb.Draw(pixel, new Rectangle(r.Right - 1, r.Y, 1, r.Height), gold);
            }
            DrawPalette(sb, font, pixel, screenH);
            if (_selNode != null)
                DrawEditPanel(sb, font, pixel, screenW, screenH);
        }

        if (hovered != null && (!_editMode || _dragNode == null))
            DrawTooltip(sb, font, pixel, hovered, screenW, screenH);

        // Purchase fly-outs: the node's name drifting up and fading.
        foreach (var ft in _floaters)
        {
            float alpha = 1f - ft.Age / ft.Life;
            Vector2 size = font.MeasureString(ft.Text) * ft.Scale;
            sb.DrawString(font, ft.Text, ft.Pos - size / 2f, Lime * alpha,
                0f, Vector2.Zero, ft.Scale, SpriteEffects.None, 0f);
        }
    }

    private void DrawPalette(SpriteBatch sb, SpriteFont font, Texture2D pixel, int screenH)
    {
        int visible = PaletteVisible(screenH);
        var area = PaletteArea(screenH);
        font = NeonUI.SmallFont ?? font;
        NeonUI.Frame(sb, pixel, area, Magenta, 0.7f, 6);
        sb.DrawString(font, "ADD UPGRADE (click)", new Vector2(PaletteX + 12, PaletteY + 5), Magenta);

        Template hovered = null;
        for (int i = 0; i < visible; i++)
        {
            int idx = _paletteScroll + i;
            if (idx >= _paletteEntries.Count)
                break;
            var entry = _paletteEntries[idx];
            var rect = PaletteRowRect(i);

            if (entry.Header != null)
            {
                // Category divider.
                sb.Draw(pixel, new Rectangle(rect.X, rect.Bottom - 3, rect.Width, 1),
                    Color.FromNonPremultiplied(255, 40, 200, 90));
                sb.DrawString(font, entry.Header, new Vector2(rect.X + 6, rect.Y + 2), Magenta);
                continue;
            }

            var t = entry.T;
            bool hover = rect.Contains(_mouse);
            if (hover)
            {
                hovered = t;
                sb.Draw(pixel, rect, Color.FromNonPremultiplied(0, 240, 255, 26));
            }
            sb.DrawString(font, $"{(string.IsNullOrEmpty(t.Icon) ? "O" : t.Icon)}  {t.Name}",
                new Vector2(rect.X + 14, rect.Y + 2), hover ? Cyan : Dim);
        }

        if (_paletteEntries.Count > visible)
            sb.DrawString(font,
                $"wheel: scroll ({_paletteScroll + 1}-{Math.Min(_paletteScroll + visible, _paletteEntries.Count)}/{_paletteEntries.Count})",
                new Vector2(PaletteX + 8, area.Bottom + 4), Faint);

        // Hover tooltip: the effect plus the default shape of the upgrade.
        if (hovered != null)
        {
            int lh = font.LineSpacing;
            string line2 = $"max lv {hovered.MaxLevel}   cost {hovered.BaseCost:0} x{hovered.Growth:0.00}";
            int w = 24 + (int)MathF.Max(font.MeasureString(hovered.Desc).X, font.MeasureString(line2).X);
            var tip = new Rectangle((int)_mouse.X + 18, (int)_mouse.Y + 12, w, lh * 2 + 12);
            NeonUI.Frame(sb, pixel, tip, Cyan, 0.7f, 6);
            sb.DrawString(font, hovered.Desc, new Vector2(tip.X + 12, tip.Y + 5), Dim);
            sb.DrawString(font, line2, new Vector2(tip.X + 12, tip.Y + 5 + lh), Faint);
        }
    }

    private void DrawEditPanel(SpriteBatch sb, SpriteFont font, Texture2D pixel, int screenW, int screenH)
    {
        // Dense two-column data: the compact face, with room for long values.
        font = NeonUI.SmallFont ?? font;
        int lh = font.LineSpacing;
        int rows = EditRowCount;
        bool explicitCosts = _selNode.Costs != null;
        int extraStageNote = _selNode.MaxLevel > MaxStageRows ? 1 : 0;
        int w = 440, h = lh * (rows + 5 + extraStageNote) + 24;
        int x = screenW - w - 18, y = screenH - h - 40;
        NeonUI.Frame(sb, pixel, new Rectangle(x, y, w, h), Magenta, 0.8f, 6);

        string header = _renaming
            ? $"name: {_renameBuffer}_"
            : _selNode.Names is { Count: > 0 }
                ? $"{string.Join(" -> ", _selNode.Names)}  ({_selNode.Id})"
                : $"{_selNode.Name}  ({_selNode.Id})";
        // Long evolving-name chains would run past the frame: clip to fit.
        while (header.Length > 8 && font.MeasureString(header).X > w - 24)
            header = header[..^1];
        sb.DrawString(font, header, new Vector2(x + 12, y + 8), _renaming ? Lime : Cyan);
        string parent = _selNode.Requires == null
            ? "requires: nothing"
            : $"requires: {Tree.ById(_selNode.Requires)?.Name ?? _selNode.Requires}";
        sb.DrawString(font, parent, new Vector2(x + 12, y + 8 + lh), Faint);

        void Row(int i, string label, string value)
        {
            bool sel = i == _editRow;
            string shown = (sel ? "> " : "  ") + label;
            while (shown.Length > 4 && font.MeasureString(shown).X > 222)
                shown = shown[..^1];
            sb.DrawString(font, shown, new Vector2(x + 12, y + 8 + lh * (i + 2)),
                sel ? Cyan : Dim);
            sb.DrawString(font, value, new Vector2(x + 240, y + 8 + lh * (i + 2)), sel ? Cyan : Dim);
        }

        Row(0, "max level", _selNode.MaxLevel == 0 ? "infinite" : $"{_selNode.MaxLevel}");
        Row(1, "size", _selNode.Size > 0 ? $"{_selNode.Size}px" : $"{NodeSizeOf(_selNode)}px (default)");
        Row(2, "currency", _selNode.Currency ?? $"{(_asc ? "essence" : "shards")} (default)");
        Row(3, "child gate", _selNode.GateFull ? "when FULLY leveled" : "level 1 (default)");
        int effects = EffectCount;
        for (int fi = 0; fi < effects; fi++)
        {
            var kv = _selNode.Effects.ElementAt(fi);
            Row(4 + fi, kv.Key, $"{kv.Value:0.###} /lv");
        }
        int stageStart;
        if (!explicitCosts)
        {
            Row(4 + effects, "base cost", $"{_selNode.BaseCost:0}");
            Row(5 + effects, "cost growth", $"x{_selNode.CostGrowth:0.00}");
            stageStart = 6 + effects;
        }
        else
        {
            stageStart = 4 + effects;
        }
        int stages = Math.Min(_selNode.MaxLevel, MaxStageRows);
        for (int s = 0; s < stages; s++)
            Row(stageStart + s, $"stage {s + 1} cost", $"{Skills.Cost(_selNode, s)}");

        int fy = y + 8 + lh * (rows + 2);
        if (extraStageNote > 0)
        {
            sb.DrawString(font, $"(+{_selNode.MaxLevel - MaxStageRows} more stages)", new Vector2(x + 12, fy), Faint);
            fy += lh;
        }
        sb.DrawString(font, "N: rename (a/b/c per lv)   P: parent",
            new Vector2(x + 12, fy), Faint);
        sb.DrawString(font, "O: unparent   del: delete   R: reset costs",
            new Vector2(x + 12, fy + lh), Faint);
        sb.DrawString(font, $"pos {_selNode.X:0},{_selNode.Y:0}   drag node to move",
            new Vector2(x + 12, fy + lh * 2), Faint);
    }

    private void DrawNode(SpriteBatch sb, SpriteFont font, Texture2D pixel, SkillNode node,
        int screenW, int screenH, bool hovered)
    {
        int size = (int)(NodeSizeOf(node) * _zoom);
        Vector2 c = NodeScreen(node, screenW, screenH);
        var rect = new Rectangle((int)(c.X - size / 2f), (int)(c.Y - size / 2f), size, size);

        int level = Level(node.Id);
        bool unlocked = NodeUnlocked(node);
        bool maxed = IsMaxed(node, level);

        Color border = !unlocked ? LockedColor
            : maxed ? Lime
            : level > 0 ? Cyan
            : new Color(120, 130, 180);
        if (hovered)
            border = Color.White;

        int bt = hovered || level > 0 ? 2 : 1;
        float nodeGlow = hovered ? 1.6f : level > 0 ? 1f : 0.5f;

        // Buyable right now? The border shines and glimmers in its currency's
        // color — cyan shards, gold essence, magenta cores — each node
        // twinkling on its own beat.
        bool affordable = !_editMode && unlocked && !maxed &&
            NodeBalance(node) >= Skills.Cost(node, level);
        if (affordable && !hovered)
        {
            float shimmer = 0.5f + 0.5f * MathF.Sin(_time * 3.2f + node.X * 0.021f + node.Y * 0.017f);
            var glimmer = NodeCurrency(node) switch
            {
                "essence" => new Color(255, 200, 40),
                "cores" => new Color(255, 40, 200),
                _ => new Color(0, 240, 255),
            };
            border = Color.Lerp(glimmer, Color.White, shimmer * 0.65f);
            bt = 2;
            nodeGlow = 1.4f + shimmer * 1.2f;   // the halo breathes on its own beat
        }
        // Chamfered neon tile, cut scaled to the node's size.
        NeonUI.Frame(sb, pixel, rect, border, nodeGlow,
            Math.Clamp(size / 6, 3, 10), true, bt);

        // Icon (fallback "O"), dimmed while locked.
        string icon = string.IsNullOrEmpty(node.Icon) ? "O" : node.Icon;
        Vector2 isz = font.MeasureString(icon) * _zoom;
        Color iconColor = !unlocked ? LockedColor : maxed ? Lime : level > 0 ? Cyan : Dim;
        sb.DrawString(font, icon, new Vector2(c.X - isz.X / 2f, c.Y - isz.Y / 2f), iconColor,
            0f, Vector2.Zero, _zoom, SpriteEffects.None, 0f);

        // Level counter under multi-level (or infinite) nodes.
        if ((node.MaxLevel > 1 || node.MaxLevel == 0) && unlocked)
        {
            string lv = node.MaxLevel == 0 ? $"lv {level}" : $"{level}/{node.MaxLevel}";
            Vector2 ls = font.MeasureString(lv);
            sb.DrawString(font, lv, new Vector2(c.X - ls.X / 2f, rect.Bottom + 2), maxed ? Lime : Faint);
        }
    }

    private void DrawTooltip(SpriteBatch sb, SpriteFont font, Texture2D pixel, SkillNode node,
        int screenW, int screenH)
    {
        int lh = font.LineSpacing;
        int level = Level(node.Id);
        bool unlocked = NodeUnlocked(node);
        bool maxed = IsMaxed(node, level);

        string status;
        Color statusColor;
        if (!unlocked)
        {
            var parent = Tree.ById(node.Requires);
            status = parent is { GateFull: true }
                ? $"requires {parent.Name} FULLY leveled"
                : $"requires {parent?.Name ?? node.Requires}";
            statusColor = Red;
        }
        else if (maxed)
        {
            status = node.MaxLevel > 1 ? "MAX" : "unlocked";
            statusColor = Lime;
        }
        else
        {
            long cost = Skills.Cost(node, level);
            status = $"cost {cost} {NodeCurrency(node)}";
            statusColor = NodeBalance(node) >= cost ? Lime : Red;
        }

        string levelLine = node.MaxLevel == 0
            ? $"level {level} (infinite)"
            : node.MaxLevel > 1 ? $"level {level}/{node.MaxLevel}" : "single unlock";
        int w = 40 + (int)MathF.Max(MathF.Max(font.MeasureString(node.Name).X, font.MeasureString(node.Desc).X),
            font.MeasureString(status).X);
        int h = lh * 4 + 14;
        int x = (int)MathHelper.Clamp(_mouse.X + 20, 8, screenW - w - 8);
        int y = (int)MathHelper.Clamp(_mouse.Y + 20, 8, screenH - h - 8);

        NeonUI.Frame(sb, pixel, new Rectangle(x, y, w, h), Cyan, 0.8f, 6);
        sb.DrawString(font, DisplayName(node), new Vector2(x + 12, y + 6), Cyan);
        sb.DrawString(font, node.Desc, new Vector2(x + 12, y + 6 + lh), Dim);
        sb.DrawString(font, levelLine, new Vector2(x + 12, y + 6 + lh * 2), Faint);
        sb.DrawString(font, status, new Vector2(x + 12, y + 6 + lh * 3), statusColor);
    }

    private static void DrawLine(SpriteBatch sb, Texture2D pixel, Vector2 a, Vector2 b, Color color, float width)
    {
        Vector2 d = b - a;
        sb.Draw(pixel, a, null, color, MathF.Atan2(d.Y, d.X), new Vector2(0f, 0.5f),
            new Vector2(d.Length(), width), SpriteEffects.None, 0f);
    }
}
