using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Il2CppInterop.Runtime;
using Unity.Entities;

namespace SwordShield;

/// <summary>
/// (0.5.0) Weapons described by a FILE, not by code: the first piece of his mod editor (2026-12-11, «сделать
/// полноценный редактор для модов … для текущих целей для начала»). The editor will write such files; the mod builds
/// the copies from them. The file is flat: every copy says which game prefab it starts from and which checked fields
/// it changes (inheritance from one of OUR weapons is the editor's business: it writes the result out in full).
///
/// Where packs come from (both parts of the mod, the same rules, so server and client hold the same copies):
///   1. built in: Shared/Packs/swordshield.json inside the DLL; always there;
///   2. BepInEx\SwordShield\packs\*.json: a file with the built-in id replaces it, any other id adds weapons;
///   3. BepInEx\SwordShield\packs\.kept\&lt;id&gt;.json: the last good version of every file pack ever loaded.
/// Copy names are part of the GUIDs, and GUIDs are saved with the world (SpellForge: a world with copies nobody knows
/// does not load). So a pack that drops or renames a copy its last good version had is REFUSED (the last good
/// version is used, loudly), and a pack whose file was removed is still loaded from .kept. To take a pack away for
/// good, both its file and its .kept file have to be removed, on purpose, with a world that never had it.
/// </summary>
internal static class Pack
{
    // ------------------------------------------------------------------ the format

    internal sealed class File1
    {
        public int Format;
        public string Id, Title;
        public List<CopyEntry> Copies = new();
        public List<WeaponEntry> Weapons = new();
        public List<MoveEntry> Moves = new();
        public List<GroupEntry> Groups = new();
        /// <summary>(0.10.3) Texts of effects shown on the effect bar: "buffs" [{buff, name, description, icon, iconFrom}].</summary>
        public List<GroupEntry> Buffs = new();
        public List<SpellModEntry> SpellMods = new();
        public string Source;      // where it was read from (for the log)
        public string Text;        // as read (kept, hashed)
    }

    internal sealed class CopyEntry
    {
        public string Name, FromName;
        public int From;
        public int? Guid;
        public List<RefEntry> Refs = new();
        public Dictionary<string, double> Set = new();
        public List<string> Remove = new();
        public SlotsEntry Slots;
        public List<string> Starts = new();
        public List<SpawnEntry> SpawnOnCast = new();
        // (0.7.0) a cast shows the swing trail (and plays the swing sound) of ANOTHER game cast: the client's
        // AbilityCastSequenceData list is taken from that prefab (a server has no such list: nothing changes there)
        public int CastSequenceFrom;
        public string CastSequenceFromName;
        /// <summary>(0.12.1, his «убрать эффект атаки от оригинальных топоров») The cast shows no swing trail and plays no swing sound: the client's list is emptied.</summary>
        public bool NoCastSequence;
        /// <summary>(0.8.0) A legendary item's roll template (LegendaryItemGeneratorTemplate) taken from another game item.</summary>
        public int RollsFrom;
        /// <summary>(0.9.0) The properties of ours this legendary item always has: the first for the ability on Q, the second for E.</summary>
        public List<string> AbilityMods = new();
        public string RollsFromName;
        // (0.8.0) an item's own stat list: game entries multiplied (by stat name), entries of ours added
        public Dictionary<string, double> StatScale = new();
        public List<StatEntry> StatAdd = new();
        // (0.8.0) a block effect stops only these kinds of hits ("projectile", "melee", "dash", "aoe"); empty = as the game has it
        public List<string> Consume = new();
        /// <summary>(0.9.0) A block effect whose wearer sends a stopped projectile back at the shooter (server code: Server/Reflect.cs).</summary>
        public bool Reflect;
        // (0.8.0) one more effect next to the game's own in the copy's effect entry number Entry (a free Buff1..Buff3 place)
        public List<AlsoEntry> AlsoApply = new();
        // (0.8.0) a block effect gives its owner an effect for every hit of this kind it stops
        public List<OnConsumeEntry> OnConsume = new();
        /// <summary>(0.10.0) Effect entries (ApplyBuffOnGameplayEvent) of the copy that apply nothing any more.</summary>
        public List<int> ClearApply = new();
        /// <summary>(0.10.0) An effect's stat list is exactly these entries (the game's first entry is the template).</summary>
        public List<StatEntry> StatReplace = new();
        /// <summary>(0.10.0) A projectile that comes back: after it wounds a creature the thrown weapon flies up and comes down near the thrower (server code: Server/Returns.cs).</summary>
        public ReturnEntry Returns;
        /// <summary>(0.12.0) A recipe copy: what it needs, what it gives, the game stations that list it (Shared/Recipes.cs).</summary>
        public RecipeEntry Recipe;
    }

    internal sealed class RecipeEntry { public string Gives; public List<NeedEntry> Needs = new(); public List<int> Stations = new(); }
    /// <summary>A material: a game item (Game, with GameName for the reader) or an item of this mod (Ours).</summary>
    internal sealed class NeedEntry { public int Game, Amount = 1; public string GameName, Ours; }

    /// <summary>
    /// (0.10.0, his «метательные топоры») What a returning projectile does after a hit. Throw = our copy of a lobbed
    /// throw (the flight back), Buff = what the thrower gets for catching it; the landing point is Min..Max metres from
    /// the thrower, caught when the thrower is within Catch metres of it during the last Window seconds of the flight.
    /// </summary>
    internal sealed class ReturnEntry { public string Throw, Buff; public float Min = 2f, Max = 4f, Catch = 1.5f, Window = 0.35f, Height = 1.2f; /// <summary>(0.10.3) A game sequence played on the thrower at a catch (0 = none).</summary>
        public int CatchSequence;
        /// <summary>(0.11.1) A game sequence played on the creature an axe sits in, once a second (0 = none): the bleed seen.</summary>
        public int StickSequence;
        /// <summary>(0.11.0) With "stick": the axe does not come back at once, it stays in the wounded creature for as long as this effect of ours (put on by the projectile itself) lasts, then comes back. "burst": the throw of ours that lands on the creature when the axe is torn out; "mark": the effect of ours a cast puts on its caster to tear the axes out.</summary>
        public string Stick, Burst, Mark;
        /// <summary>(0.11.0, the unique axes) Areas of ours made for the thrower: "igniteArea" where an axe sticks, "blastArea" where it leaves (its time is over, or torn out), "hotArea" on a creature wounded while the thrower holds the effect "useHot" (the effect is spent). "giveHot": the effect the thrower gets for catching this axe (a sticking one: for tearing it out). "trailMark" + "trailArea": while a caster holds the mark, a row of areas is left on the path of its roll.</summary>
        public string IgniteArea, BlastArea, HotArea, GiveHot, UseHot, TrailMark, TrailArea;
        /// <summary>(0.11.0) The burst's damage factor grows by this share for a bleed torn out at its very start (0 at its end).</summary>
        public float BurstBonus = 1f; }

    internal sealed class StatEntry { public string Stat, Kind; public double Value, PerStack; }   // PerStack (0.10.1): more for every stack of the effect
    /// <summary>Buff: a copy of this pack (Ours) or a game prefab (Game, with GameName for the reader).</summary>
    internal sealed class AlsoEntry { public int Entry, Game; public string Ours, GameName; }
    internal sealed class OnConsumeEntry { public string Kind, Ours; }

    public static readonly Dictionary<string, int> ConsumeKinds = new(StringComparer.Ordinal) { ["projectile"] = 1, ["aoe"] = 2, ["melee"] = 4, ["dash"] = 8 };

    internal sealed class RefEntry { public int Game; public string GameName, Ours; }
    internal sealed class SlotsEntry { public bool KeepGame; public List<SlotEntry> Set = new(); }
    internal sealed class SlotEntry { public int Slot; public string Group; }
    internal sealed class SpawnEntry { public string Prefab, Target; }
    internal sealed class WeaponEntry { public string Item, EquipBuff, Shield, Icon, Name, Description, Key; public int Tier; public PackShield.Place ShieldPlace; public PackShield.Stance Stance; }
    internal sealed class MoveEntry { public string Cast, Clip, Title; public bool FitToCast; public float FadeIn, HitStart = -1, HitEnd = -1, Rate; public List<PackShield.Key> ShieldKeys = new(); }
    /// <summary>
    /// (0.9.0) A property of our own for a legendary weapon's ability, shown in the item's tooltip under «Модификация
    /// способности» as the game's unique weapons show theirs: a new id entered into the game's list of such properties
    /// with the record of a game one ('from'); on the client its text is ours.
    /// </summary>
    internal sealed class SpellModEntry { public string Name, FromName, Text; public int Guid, From; }

    internal sealed class GroupEntry { public string Group, Name, Description, Icon, IconFromName; public int IconFrom; }

    // ------------------------------------------------------------------ the checked fields

    /// <summary>
    /// A field a pack may set: a number at an offset of one of the game's components, checked in the lab. Nothing else
    /// can be changed from a file: a wrong offset in a component whose C# struct is shorter than the game's breaks the
    /// world (interop-struct-sizes), so every new field is added here by hand and checked.
    /// </summary>
    internal sealed class Field
    {
        public string Key, Component, About;
        public int Offset, MinSize;
        public bool IsInt, Optional;
        public bool IsByte;              // (0.10.0) one byte (a flag): 0 or 1
        public bool AnyByte;             // (0.10.1) with IsByte: a small number 0..255, not a flag
        public bool TagOnly;             // (0.10.1) the field only adds its component (a tag of the game), no value is written
        public bool ClientMayLack;       // (0.10.0) a client's prefab may not carry the component: there the field is skipped, a server must have it
        public Func<ComponentType> AddIfMissing;
        public Action<IntPtr> Also;      // more bytes the field needs written (a "use this" flag)
    }

    static unsafe Field[] MakeFields() => new[]
    {
        new Field { Key = "cast.time", Component = "AbilityCastTimeData", Offset = 0, About = "секунды от нажатия до удара (MaxCastTime)" },
        new Field { Key = "cast.post", Component = "AbilityCastTimeData", Offset = 4, About = "секунды после удара, пока нельзя следующий (PostCastTime)" },
        new Field { Key = "cooldown", Component = "AbilityCooldownData", Offset = 4, About = "перезарядка, с" },
        new Field { Key = "globalCooldown", Component = "GlobalCooldown", Offset = 0, Optional = true, About = "общая перезарядка, с (если она у способности есть)" },
        new Field { Key = "lifetime", Component = "LifeTime", Offset = 0, About = "сколько живёт эффект, с" },
        new Field { Key = "slow.multiplier", Component = "ModifyMovementDuringCastData", Offset = 0, About = "скорость движения во время удара (1 = обычная)" },
        new Field { Key = "slow.in", Component = "ModifyMovementDuringCastData", Offset = 4, About = "за сколько секунд замедление наступает" },
        new Field { Key = "slow.duration", Component = "ModifyMovementDuringCastData", Offset = 8, About = "сколько секунд держится" },
        new Field { Key = "slow.out", Component = "ModifyMovementDuringCastData", Offset = 0xc, About = "за сколько секунд проходит" },
        new Field { Key = "dash.seconds", Component = "MoveDuringCastData", Offset = 0, MinSize = 0x43, About = "рывок: за сколько секунд (UseManualDuration включается)",
                    Also = p => ((byte*)p)[0x41] = 1 },
        new Field { Key = "apply.duration", Component = "ApplyBuffOnGameplayEvent", Offset = 0x10, MinSize = 0x1c, About = "сколько секунд держится эффект, который накладывает первая запись (OverrideDuration; включается)",
                    Also = p => *(int*)((byte*)p + 0x0c) = 1 },
        new Field { Key = "branch.chance", Component = "Script_BranchOnRandomGameplayEventData", Offset = 0, MinSize = 8, About = "случайная ветка эффекта (у взрыва хаоса — поджог): шанс 0..1" },
        new Field { Key = "branch.byStacks", Component = "Script_BranchOnRandomGameplayEventData", Offset = 4, MinSize = 8, IsByte = true, About = "случайная ветка: 1 — шанс умножается на число зарядов эффекта на цели (как в игре), 0 — нет" },
        new Field { Key = "dash.length", Component = "MoveDuringCastData", Offset = 4, MinSize = 0x43, About = "рывок: на сколько метров (меньше нуля — назад)" },
        new Field { Key = "dash.curve", Component = "MoveDuringCastData", Offset = 0x18, MinSize = 0x43, IsInt = true, About = "рывок: кривая (CurveReference игры)",
                    Also = p => *(int*)((byte*)p + 0x1c) = 0 },
        new Field { Key = "heal.percent", Component = "HealOnGameplayEvent", Offset = 4, Optional = true, About = "лечение: доля макс. здоровья (первая запись лечения эффекта)" },
        new Field { Key = "absorb.maxHealthShare", Component = "IncreaseAbsorbCapByMaxHealth", Offset = 0, About = "барьер: доля макс. здоровья, которую он поглощает",
                    AddIfMissing = () => new ComponentType(Il2CppType.Of<ProjectM.IncreaseAbsorbCapByMaxHealth>()) },
        // (0.10.0) throwing axes; offsets from the game's field tables (analysis: il2types Projectile / SpellMovement / TargetAoE / DealDamageParameters)
        new Field { Key = "projectile.range", Component = "Projectile", Offset = 0x18, MinSize = 0x34, ClientMayLack = true, About = "снаряд: дальность, м" },
        new Field { Key = "projectile.speed", Component = "Projectile", Offset = 0x1c, MinSize = 0x34, ClientMayLack = true, About = "снаряд: скорость, м/с" },
        new Field { Key = "projectile.toCursor", Component = "Projectile", Offset = 0x28, MinSize = 0x34, IsByte = true, ClientMayLack = true, About = "снаряд: 1 — летит до курсора, 0 — на всю дальность" },
        new Field { Key = "projectile.lifetime", Component = "Projectile", Offset = 0x2c, MinSize = 0x34, ClientMayLack = true, About = "снаряд: сколько секунд летит (OverrideLifeTime)" },
        new Field { Key = "curve.side", Component = "SpellMovement", Offset = 0x1c, MinSize = 0x44, ClientMayLack = true, About = "снаряд: размах дуги в сторону, м (XScale; 0 — по прямой)" },
        new Field { Key = "damage.factor", Component = "DealDamageOnGameplayEvent", Offset = 0x5c, MinSize = 0x78, ClientMayLack = true, About = "урон: доля силы атаки (первая запись урона)" },
        new Field { Key = "throw.time", Component = "TargetAoE", Offset = 0x28, MinSize = 0x4a, ClientMayLack = true, About = "бросок навесом: сколько секунд летит",
                    Also = p => *(float*)((byte*)p + 0x2c) = *(float*)((byte*)p + 0x28) },
        new Field { Key = "throw.impact", Component = "TargetAOESequence", Offset = 4, MinSize = 0x18, IsInt = true, ClientMayLack = true, About = "бросок навесом: эффект приземления (SequenceGUID игры; 0 — без эффекта)" },
        new Field { Key = "buff.type", Component = "Buff", Offset = 0x10, MinSize = 0x1c, IsByte = true, AnyByte = true, ClientMayLack = true, About = "эффект при повторной выдаче: 0 — рядом ещё один, 1 — заменяет, 2 — остаётся прежний и получает стак (BuffType)" },
        new Field { Key = "stats.byStacks", Component = "ModifyUnitStatBuff_IncreaseWithStacks", TagOnly = true, About = "эффект: его числа растут со стаками (метка игры; нужна вместе с buff.type 2)",
                    AddIfMissing = () => new ComponentType(Il2CppType.Of<ProjectM.ModifyUnitStatBuff_IncreaseWithStacks>()) },
        new Field { Key = "buff.stacks", Component = "Buff", Offset = 0x11, MinSize = 0x1c, IsByte = true, AnyByte = true, ClientMayLack = true, About = "эффект: сколько стаков сразу при выдаче (Stacks)" },
        new Field { Key = "buff.maxStacks", Component = "Buff", Offset = 0x12, MinSize = 0x1c, IsByte = true, AnyByte = true, ClientMayLack = true, About = "эффект: сколько раз копится (MaxStacks)" },
        new Field { Key = "throw.arc", Component = "TargetAoE", Offset = 0x38, MinSize = 0x4a, ClientMayLack = true, About = "бросок навесом: высота дуги, м" },
    };

    static Field[] _fields;
    public static Field[] Fields => _fields ??= MakeFields();
    public static Field FieldOf(string key) => Array.Find(Fields, f => f.Key == key);

    // ------------------------------------------------------------------ loading

    public const string BuiltInId = "swordshield";
    /// <summary>(0.10.0) Every weapon file inside the DLL, in loading order; the first is «Меч и щит» itself.</summary>
    public static readonly string[] BuiltInIds = { BuiltInId, "throwingaxes" };
    public static readonly List<File1> Loaded = new();
    public static readonly List<string> Report = new();
    public static string Hash { get; private set; } = "";
    static bool _loaded;

    public static string Folder => Path.Combine(BepInEx.Paths.BepInExRootPath, "SwordShield", "packs");
    static string KeptFolder => Path.Combine(Folder, ".kept");

    public static void Load()
    {
        if (_loaded) return;
        _loaded = true;
        Report.Clear();
        string why;
        var builtIns = new Dictionary<string, File1>(StringComparer.Ordinal);
        foreach (string id in BuiltInIds)
        {
            File1 b = Parse(BuiltInText(id), "built in", out why);
            if (b == null) throw new InvalidOperationException($"the built-in weapon file '{id}' is broken: " + why);
            if (b.Id != id) throw new InvalidOperationException($"the built-in weapon file '{id}' says its id is '{b.Id}'");
            builtIns[id] = b;
        }
        File1 builtIn = builtIns[BuiltInId];

        var chosen = new Dictionary<string, File1>(builtIns, StringComparer.Ordinal);
        var files = new SortedDictionary<string, File1>(StringComparer.Ordinal);
        try
        {
            if (Directory.Exists(Folder))
                foreach (string path in Directory.GetFiles(Folder, "*.json"))
                {
                    File1 p = Parse(ReadText(path), path, out why);
                    if (p == null) { Report.Add($"REFUSED {path}: {why}"); continue; }
                    if (files.ContainsKey(p.Id)) { Report.Add($"REFUSED {path}: the id '{p.Id}' is in another file too"); continue; }
                    files[p.Id] = p;
                }
        }
        catch (Exception ex) { Report.Add("the packs folder could not be read: " + ex.Message); }

        var kept = new SortedDictionary<string, File1>(StringComparer.Ordinal);
        try
        {
            if (Directory.Exists(KeptFolder))
                foreach (string path in Directory.GetFiles(KeptFolder, "*.json"))
                {
                    File1 p = Parse(ReadText(path), path, out why);
                    if (p != null) kept[p.Id] = p;
                    else Report.Add($"a kept pack is broken ({path}): {why}");
                }
        }
        catch (Exception ex) { Report.Add("the kept packs could not be read: " + ex.Message); }

        foreach (File1 p in files.Values)
        {
            File1 last = kept.TryGetValue(p.Id, out File1 k) ? k : builtIns.TryGetValue(p.Id, out File1 inside) ? inside : null;
            string lost = last != null ? Lost(last, p) : null;
            if (lost != null)
            {
                Report.Add($"REFUSED {p.Source}: it drops or renames {lost}, which the world may hold; its last good version is used");
                if (!builtIns.ContainsValue(last)) chosen[p.Id] = last;
                continue;
            }
            chosen[p.Id] = p;
        }
        foreach (File1 k in kept.Values)
            if (!chosen.ContainsKey(k.Id)) { chosen[k.Id] = k; Report.Add($"the pack '{k.Id}' has no file any more: loaded from {k.Source} (the world may hold its things)"); }

        // the same copy name or item GUID in two packs: the later pack (by id, the built-in first) is not loaded
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var guids = new Dictionary<int, string>();
        var order = new List<File1>();
        foreach (string id in BuiltInIds) order.Add(chosen[id]);
        foreach (var kv in chosen) if (!builtIns.ContainsKey(kv.Key)) order.Add(kv.Value);
        foreach (File1 p in order)
        {
            string clash = null;
            foreach (CopyEntry c in p.Copies)
            {
                if (names.TryGetValue(c.Name, out string other)) clash ??= $"copy {c.Name} is in pack '{other}' too";
                if (c.Guid is int g && guids.TryGetValue(g, out other)) clash ??= $"GUID {g} is in pack '{other}' too";
            }
            if (clash != null) { Report.Add($"NOT LOADED '{p.Id}' ({p.Source}): {clash}"); continue; }
            foreach (CopyEntry c in p.Copies) { names[c.Name] = p.Id; if (c.Guid is int g) guids[g] = p.Id; }
            Loaded.Add(p);
        }

        // the last good version of every file pack, for the next start
        foreach (File1 p in Loaded)
        {
            if (builtIns.ContainsValue(p) || p.Source.StartsWith(KeptFolder, StringComparison.OrdinalIgnoreCase)) continue;
            try { Directory.CreateDirectory(KeptFolder); File.WriteAllText(Path.Combine(KeptFolder, p.Id + ".json"), p.Text, new UTF8Encoding(false)); }
            catch (Exception ex) { Report.Add($"the pack '{p.Id}' could not be kept: {ex.Message}"); }
        }

        ulong h = 1469598103934665603UL;
        foreach (File1 p in Loaded) foreach (char ch in p.Id + "\n" + p.Text) { h ^= ch; h *= 1099511628211UL; }
        Hash = h.ToString("X16");
        var what = new List<string>();
        foreach (File1 p in Loaded) what.Add($"'{p.Id}' ({(builtIns.ContainsValue(p) ? "built in" : p.Source)}: {p.Copies.Count} copies, {p.Weapons.Count} weapons, {p.Moves.Count} moves)");
        Report.Insert(0, $"weapon files: {string.Join("; ", what)}; together {Hash} (the same on the server and every client, or they differ)");
    }

    /// <summary>Copy names the old version had and the new one has not (null: none).</summary>
    static string Lost(File1 old, File1 now)
    {
        var have = new HashSet<string>(StringComparer.Ordinal);
        foreach (CopyEntry c in now.Copies) have.Add(c.Name);
        var lost = new List<string>();
        foreach (CopyEntry c in old.Copies) if (!have.Contains(c.Name)) lost.Add(c.Name);
        foreach (CopyEntry c in old.Copies)
        {
            CopyEntry n = now.Copies.Find(x => x.Name == c.Name);
            if (n != null && (n.Guid ?? 0) != (c.Guid ?? 0)) lost.Add(c.Name + " (its GUID)");
        }
        return lost.Count == 0 ? null : string.Join(", ", lost);
    }

    static string BuiltInText(string id)
    {
        using Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("SwordShield.Packs." + id + ".json");
        if (s == null) return null;
        using var r = new StreamReader(s, Encoding.UTF8);
        return r.ReadToEnd();
    }

    static string ReadText(string path) => File.ReadAllText(path, Encoding.UTF8);

    // ------------------------------------------------------------------ reading one file

    public static File1 Parse(string text, string source, out string why)
    {
        why = null;
        if (text == null) { why = "no text"; return null; }
        try
        {
            using JsonDocument doc = JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            JsonElement root = doc.RootElement;
            var p = new File1 { Source = source, Text = text, Format = Int(root, "format", 0), Id = Str(root, "id"), Title = Str(root, "title") };
            foreach (JsonElement e in Arr(root, "copies"))
            {
                var c = new CopyEntry { Name = Str(e, "name"), From = Int(e, "from", 0), FromName = Str(e, "fromName") };
                if (e.TryGetProperty("guid", out JsonElement g) && g.ValueKind == JsonValueKind.Number) c.Guid = g.GetInt32();
                foreach (JsonElement r in Arr(e, "refs")) c.Refs.Add(new RefEntry { Game = Int(r, "game", 0), GameName = Str(r, "gameName"), Ours = Str(r, "ours") });
                if (e.TryGetProperty("set", out JsonElement set))
                {
                    if (set.ValueKind != JsonValueKind.Object) throw new FormatException($"{c.Name}: 'set' is not an object");
                    foreach (JsonProperty f in set.EnumerateObject())
                    {
                        if (f.Value.ValueKind != JsonValueKind.Number) throw new FormatException($"{c.Name}: '{f.Name}' is not a number");
                        c.Set[f.Name] = f.Value.GetDouble();
                    }
                }
                foreach (JsonElement r in Arr(e, "remove")) c.Remove.Add(r.GetString());
                if (e.TryGetProperty("slots", out JsonElement slots))
                {
                    c.Slots = new SlotsEntry { KeepGame = Bool(slots, "keepGame") };
                    foreach (JsonElement s in Arr(slots, "set")) c.Slots.Set.Add(new SlotEntry { Slot = Int(s, "slot", -1), Group = Str(s, "group") });
                }
                foreach (JsonElement s in Arr(e, "starts")) c.Starts.Add(s.GetString());
                c.CastSequenceFrom = Int(e, "castSequenceFrom", 0);
                c.CastSequenceFromName = Str(e, "castSequenceFromName");
                c.NoCastSequence = Bool(e, "noCastSequence");
                c.RollsFrom = Int(e, "rollsFrom", 0);
                c.RollsFromName = Str(e, "rollsFromName");
                foreach (JsonElement m in Arr(e, "abilityMods")) c.AbilityMods.Add(m.GetString());
                if (e.TryGetProperty("stats", out JsonElement stats))
                {
                    if (stats.TryGetProperty("scale", out JsonElement scale))
                        foreach (JsonProperty f in scale.EnumerateObject()) c.StatScale[f.Name] = f.Value.GetDouble();
                    foreach (JsonElement a in Arr(stats, "add")) c.StatAdd.Add(new StatEntry { Stat = Str(a, "stat"), Kind = Str(a, "kind") ?? "Add", Value = a.GetProperty("value").GetDouble() });
                    foreach (JsonElement a in Arr(stats, "replace")) c.StatReplace.Add(new StatEntry { Stat = Str(a, "stat"), Kind = Str(a, "kind") ?? "Add", Value = a.GetProperty("value").GetDouble(), PerStack = a.TryGetProperty("perStack", out JsonElement ps) ? ps.GetDouble() : 0 });
                }
                foreach (JsonElement a in Arr(e, "clearApply")) c.ClearApply.Add(a.GetInt32());
                if (e.TryGetProperty("returns", out JsonElement back))
                {
                    c.Returns = new ReturnEntry { Throw = Str(back, "throw"), Buff = Str(back, "buff") };
                    if (back.TryGetProperty("min", out _)) c.Returns.Min = Flt(back, "min");
                    if (back.TryGetProperty("max", out _)) c.Returns.Max = Flt(back, "max");
                    if (back.TryGetProperty("catch", out _)) c.Returns.Catch = Flt(back, "catch");
                    if (back.TryGetProperty("window", out _)) c.Returns.Window = Flt(back, "window");
                    if (back.TryGetProperty("height", out _)) c.Returns.Height = Flt(back, "height");
                    c.Returns.CatchSequence = Int(back, "catchSequence", 0);
                    c.Returns.StickSequence = Int(back, "stickSequence", 0);
                    c.Returns.IgniteArea = Str(back, "igniteArea"); c.Returns.BlastArea = Str(back, "blastArea"); c.Returns.HotArea = Str(back, "hotArea");
                    c.Returns.GiveHot = Str(back, "giveHot"); c.Returns.UseHot = Str(back, "useHot"); c.Returns.TrailMark = Str(back, "trailMark"); c.Returns.TrailArea = Str(back, "trailArea");
                    c.Returns.Stick = Str(back, "stick"); c.Returns.Burst = Str(back, "burst"); c.Returns.Mark = Str(back, "mark");
                    if (back.TryGetProperty("burstBonus", out _)) c.Returns.BurstBonus = Flt(back, "burstBonus");
                }
                if (e.TryGetProperty("recipe", out JsonElement recipe))
                {
                    c.Recipe = new RecipeEntry { Gives = Str(recipe, "gives") };
                    foreach (JsonElement n in Arr(recipe, "needs")) c.Recipe.Needs.Add(new NeedEntry { Game = Int(n, "game", 0), GameName = Str(n, "gameName"), Ours = Str(n, "ours"), Amount = Int(n, "amount", 1) });
                    foreach (JsonElement s in Arr(recipe, "stations")) c.Recipe.Stations.Add(s.GetProperty("game").GetInt32());
                }
                foreach (JsonElement k in Arr(e, "consume")) c.Consume.Add(k.GetString());
                c.Reflect = Bool(e, "reflect");
                foreach (JsonElement a in Arr(e, "alsoApply")) c.AlsoApply.Add(new AlsoEntry { Entry = Int(a, "entry", 0), Game = Int(a, "game", 0), GameName = Str(a, "gameName"), Ours = Str(a, "ours") });
                foreach (JsonElement a in Arr(e, "onConsume")) c.OnConsume.Add(new OnConsumeEntry { Kind = Str(a, "kind"), Ours = Str(a, "ours") });
                foreach (JsonElement s in Arr(e, "spawnOnCast")) c.SpawnOnCast.Add(new SpawnEntry { Prefab = Str(s, "prefab"), Target = Str(s, "target") ?? "owner" });
                p.Copies.Add(c);
            }
            foreach (JsonElement e in Arr(root, "weapons"))
                p.Weapons.Add(new WeaponEntry { Item = Str(e, "item"), EquipBuff = Str(e, "equipBuff"), Tier = Int(e, "tier", 0), Key = Str(e, "key"), Shield = Str(e, "shield"), Icon = Str(e, "icon"), Name = Str(e, "name"), Description = Str(e, "description"), ShieldPlace = PackShield.ReadPlace(e), Stance = PackShield.ReadStance(e) });
            foreach (JsonElement e in Arr(root, "moves"))
                p.Moves.Add(new MoveEntry { Cast = Str(e, "cast"), Clip = Str(e, "clip"), Title = Str(e, "title"), FitToCast = Bool(e, "fitToCast"), FadeIn = Flt(e, "fadeIn"),
                    HitStart = e.TryGetProperty("hitStart", out _) ? Flt(e, "hitStart") : -1, HitEnd = e.TryGetProperty("hitEnd", out _) ? Flt(e, "hitEnd") : -1, Rate = Flt(e, "rate"), ShieldKeys = PackShield.ReadKeys(e) });
            foreach (JsonElement e in Arr(root, "groups"))
                p.Groups.Add(new GroupEntry { Group = Str(e, "group"), Name = Str(e, "name"), Description = Str(e, "description"), Icon = Str(e, "icon"), IconFrom = Int(e, "iconFrom", 0), IconFromName = Str(e, "iconFromName") });
            foreach (JsonElement e in Arr(root, "buffs"))
                p.Buffs.Add(new GroupEntry { Group = Str(e, "buff"), Name = Str(e, "name"), Description = Str(e, "description"), Icon = Str(e, "icon"), IconFrom = Int(e, "iconFrom", 0), IconFromName = Str(e, "iconFromName") });
            foreach (JsonElement e in Arr(root, "spellMods"))
                p.SpellMods.Add(new SpellModEntry { Name = Str(e, "name"), Guid = Int(e, "guid", 0), From = Int(e, "from", 0), FromName = Str(e, "fromName"), Text = Str(e, "text") });
            why = Check(p);
            return why == null ? p : null;
        }
        catch (Exception ex) { why = ex.GetType().Name + ": " + ex.Message; return null; }
    }

    static IEnumerable<JsonElement> Arr(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out JsonElement a)) yield break;
        if (a.ValueKind != JsonValueKind.Array) throw new FormatException($"'{name}' is not a list");
        foreach (JsonElement x in a.EnumerateArray()) yield return x;
    }

    static string Str(JsonElement e, string name) => e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static int Int(JsonElement e, string name, int none) => e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : none;
    static float Flt(JsonElement e, string name) => e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Number ? v.GetSingle() : 0f;
    static bool Bool(JsonElement e, string name) => e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.True;

    /// <summary>Everything a pack names must be there; null when it is fine.</summary>
    static string Check(File1 p)
    {
        if (p.Format != 1) return $"format {p.Format} (this mod reads format 1)";
        if (string.IsNullOrEmpty(p.Id) || !Regex.IsMatch(p.Id, "^[a-z0-9_-]+$")) return $"the id '{p.Id}': small latin letters, digits, _ and - only";
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (CopyEntry c in p.Copies)
        {
            if (string.IsNullOrWhiteSpace(c.Name)) return "a copy without a name";
            if (!names.Add(c.Name)) return $"the copy {c.Name} twice";
            if (c.From == 0) return $"{c.Name}: no 'from' (the game prefab's GUID)";
        }
        var mods = new HashSet<string>(StringComparer.Ordinal);
        var modGuids = new HashSet<int>();
        foreach (SpellModEntry m in p.SpellMods)
        {
            if (string.IsNullOrWhiteSpace(m.Name) || !mods.Add(m.Name)) return $"the property '{m.Name}': no name, or twice";
            if (m.Guid == 0 || m.From == 0 || !modGuids.Add(m.Guid)) return $"{m.Name}: needs 'guid' (its own) and 'from' (the game property it starts from)";
            if (string.IsNullOrWhiteSpace(m.Text)) return $"{m.Name}: no 'text'";
        }
        foreach (CopyEntry c in p.Copies)
        {
            if (c.AbilityMods.Count > 2) return $"{c.Name}: abilityMods holds two at most (Q, E)";
            if (c.Recipe != null)
            {
                if (string.IsNullOrEmpty(c.Recipe.Gives)) return $"{c.Name}: the recipe gives nothing ('gives')";
                if (c.Recipe.Needs.Count == 0 || c.Recipe.Stations.Count == 0) return $"{c.Name}: a recipe needs 'needs' and 'stations'";
                foreach (NeedEntry n in c.Recipe.Needs)
                    if ((n.Game == 0) == (n.Ours == null) || n.Amount < 1) return $"{c.Name}: a material is one of 'game' / 'ours' with an amount of 1 or more";
            }
            foreach (string m in c.AbilityMods) if (!mods.Contains(m ?? "")) return $"{c.Name}: abilityMods '{m}', not a property of this pack";
            foreach (RefEntry r in c.Refs) if (r.Game == 0 || !names.Contains(r.Ours ?? "")) return $"{c.Name}: a ref to '{r.Ours}' (not a copy of this pack) or without 'game'";
            foreach (var kv in c.Set) if (FieldOf(kv.Key) == null) return $"{c.Name}: '{kv.Key}' is not a checked field (the fields: {string.Join(", ", Array.ConvertAll(Fields, f => f.Key))})";
            foreach (string r in c.Remove) if (string.IsNullOrWhiteSpace(r)) return $"{c.Name}: an empty 'remove'";
            if (c.Slots != null)
                foreach (SlotEntry s in c.Slots.Set)
                    if (s.Slot < 0 || s.Slot > 7 || !names.Contains(s.Group ?? "")) return $"{c.Name}: slot {s.Slot} -> '{s.Group}' (slot 0-7, a group of this pack)";
            foreach (string s in c.Starts) if (!names.Contains(s ?? "")) return $"{c.Name}: starts '{s}', not a copy of this pack";
            foreach (string k in c.Consume) if (!ConsumeKinds.ContainsKey(k ?? "")) return $"{c.Name}: consume '{k}' (projectile, melee, dash, aoe)";
            foreach (AlsoEntry a in c.AlsoApply) if (a.Entry < 0 || (a.Game == 0) == (a.Ours == null) || a.Ours != null && !names.Contains(a.Ours)) return $"{c.Name}: alsoApply needs 'entry' and either 'game' or 'ours' (a copy of this pack)";
            foreach (OnConsumeEntry a in c.OnConsume) if (!ConsumeKinds.ContainsKey(a.Kind ?? "") || !names.Contains(a.Ours ?? "")) return $"{c.Name}: onConsume '{a.Kind}' -> '{a.Ours}' (a kind of hit, a copy of this pack)";
            foreach (var kv in c.StatScale) if (!(kv.Value > 0 && kv.Value <= 3)) return $"{c.Name}: stat scale {kv.Key} x{kv.Value} (above 0, at most 3)";
            foreach (StatEntry a in c.StatAdd) if (string.IsNullOrWhiteSpace(a.Stat) || double.IsNaN(a.Value)) return $"{c.Name}: a stat to add needs 'stat' and 'value'";
            foreach (StatEntry a in c.StatReplace) if (string.IsNullOrWhiteSpace(a.Stat) || double.IsNaN(a.Value)) return $"{c.Name}: a stat of 'replace' needs 'stat' and 'value'";
            foreach (int i in c.ClearApply) if (i < 0 || i > 15) return $"{c.Name}: clearApply {i} (an effect entry, 0-15)";
            if (c.Returns != null)
            {
                ReturnEntry r = c.Returns;
                if (!names.Contains(r.Throw ?? "") || !names.Contains(r.Buff ?? "")) return $"{c.Name}: returns needs 'throw' and 'buff', both copies of this pack";
                if (r.Stick != null && (!names.Contains(r.Stick) || !names.Contains(r.Burst ?? "") || !names.Contains(r.Mark ?? ""))) return $"{c.Name}: returns with 'stick' needs 'stick', 'burst' and 'mark', all copies of this pack";
                foreach (string more in new[] { r.IgniteArea, r.BlastArea, r.HotArea, r.GiveHot, r.UseHot, r.TrailMark, r.TrailArea })
                    if (more != null && !names.Contains(more)) return $"{c.Name}: returns names {more}, which is not a copy of this pack";
                if ((r.UseHot == null) != (r.HotArea == null) || (r.TrailMark == null) != (r.TrailArea == null)) return $"{c.Name}: 'useHot' goes with 'hotArea', 'trailMark' with 'trailArea'";
                if (!(r.BurstBonus >= 0f && r.BurstBonus <= 5f)) return $"{c.Name}: burstBonus {r.BurstBonus} (0-5)";
                if (!(r.Min >= 0.5f && r.Max >= r.Min && r.Max <= 12f)) return $"{c.Name}: returns lands {r.Min}..{r.Max} m from the thrower (0.5 at least, 12 at most)";
                if (!(r.Catch >= 0.3f && r.Catch <= 5f) || !(r.Window >= 0.05f && r.Window <= 3f)) return $"{c.Name}: returns catch {r.Catch} m / window {r.Window} s";
            }
            foreach (SpawnEntry s in c.SpawnOnCast)
            {
                if (!names.Contains(s.Prefab ?? "")) return $"{c.Name}: spawns '{s.Prefab}', not a copy of this pack";
                if (s.Target != "owner") return $"{c.Name}: spawn target '{s.Target}' (only 'owner' is checked)";
            }
        }
        var weaponKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (WeaponEntry w in p.Weapons)
        {
            w.Key ??= "T" + w.Tier.ToString("00", CultureInfo.InvariantCulture);
            if (!Regex.IsMatch(w.Key, "^[A-Za-z][A-Za-z0-9]*$") || !weaponKeys.Add(w.Key)) return $"weapon '{w.Name}': its key '{w.Key}' (a letter, then letters and digits; one weapon per key)";
            if (!names.Contains(w.Item ?? "") || !names.Contains(w.EquipBuff ?? "")) return $"weapon '{w.Name}': item '{w.Item}' / equip effect '{w.EquipBuff}' not copies of this pack";
            if (string.IsNullOrWhiteSpace(w.Name)) return $"weapon {w.Item}: no name";
            CopyEntry item = p.Copies.Find(c => c.Name == w.Item);
            if (item.Guid == null) return $"weapon {w.Item}: an item needs its own 'guid' (above every item of the game)";
            string shield = PackShield.CheckPlace(w.ShieldPlace, w.Name);
            if (shield != null) return shield;
            string stance = PackShield.CheckStance(w.Stance, w.Name);
            if (stance != null) return stance;
        }
        foreach (MoveEntry m in p.Moves)
        {
            CopyEntry cast = p.Copies.Find(c => c.Name == m.Cast);
            if (cast == null) return $"move '{m.Title}': the cast '{m.Cast}' is not a copy of this pack";
            if (!cast.Set.ContainsKey("cast.time") || !cast.Set.ContainsKey("cast.post")) return $"move '{m.Title}': its cast {m.Cast} sets no cast.time / cast.post";
            if (string.IsNullOrWhiteSpace(m.Clip)) return $"move '{m.Title}': no animation";
            if ((m.HitStart >= 0) != (m.HitEnd >= 0)) return $"move '{m.Title}': hitStart and hitEnd go together";
            if (m.HitStart >= 0 && !(m.HitStart < m.HitEnd)) return $"move '{m.Title}': hitStart {m.HitStart} is not before hitEnd {m.HitEnd}";
            if (m.Rate < 0 || m.Rate > 5) return $"move '{m.Title}': rate {m.Rate} (0 = the usual x1.5, at most 5)";
            string keys = PackShield.CheckKeys(m.ShieldKeys, m.Title);
            if (keys != null) return keys;
        }
        foreach (GroupEntry g in p.Groups)
        {
            if (!names.Contains(g.Group ?? "")) return $"texts for '{g.Group}', not a copy of this pack";
            string bad = Fill(g.Description, p, out _);
            if (bad != null) return $"{g.Group}: {bad}";
        }
        foreach (GroupEntry g in p.Buffs)
        {
            if (!names.Contains(g.Group ?? "")) return $"effect texts for '{g.Group}', not a copy of this pack";
            if (string.IsNullOrWhiteSpace(g.Name)) return $"effect texts for '{g.Group}' need a name";
            string bad = Fill(g.Description, p, out _);
            if (bad != null) return $"{g.Group}: {bad}";
        }
        return null;
    }

    // ------------------------------------------------------------------ numbers and texts

    /// <summary>A number a copy sets (NaN when it sets none).</summary>
    public static double Num(string copy, string field)
    {
        foreach (File1 p in Loaded)
            foreach (CopyEntry c in p.Copies)
                if (c.Name == copy) return c.Set.TryGetValue(field, out double v) ? v : double.NaN;
        return double.NaN;
    }

    public static float F(string copy, string field) => (float)Num(copy, field);

    static readonly Regex Slot = new(@"\{([A-Za-z0-9_]+)\.([A-Za-z.]+?)(\*([0-9.]+))?(:([^}]+))?\}");

    /// <summary>A text with {Copy.field[*k][:format]} filled from the pack's numbers; returns what could not be filled.</summary>
    public static string Fill(string text, File1 p, out string result)
    {
        string bad = null;
        result = text == null ? null : Slot.Replace(text, m =>
        {
            CopyEntry c = p.Copies.Find(x => x.Name == m.Groups[1].Value);
            if (c == null || !c.Set.TryGetValue(m.Groups[2].Value, out double v)) { bad ??= $"'{m.Value}' names no number of this pack"; return m.Value; }
            if (m.Groups[4].Success) v *= double.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture);
            return m.Groups[6].Success ? v.ToString(m.Groups[6].Value, CultureInfo.CurrentCulture) : v.ToString(CultureInfo.CurrentCulture);
        });
        return bad;
    }

    public static File1 PackOf(string copyName) => Loaded.Find(p => p.Copies.Exists(c => c.Name == copyName));
}
