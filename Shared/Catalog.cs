using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime;
using Unity.Entities;

namespace SwordShield;

/// <summary>One of the weapon's moves: its cast copy, the animation the client plays for it, and its timing.</summary>
internal sealed class Move
{
    public string Cast;        // name of our cast copy
    public string Clip;        // his animation (OwnAnimData) the client plays from the cast's start
    // (0.1.1, his test 2026-12-11: the second strike was hardly seen) the cast ends in the MIDDLE of the animation's hit
    // at x1.5, not at its start: the damage lands mid-swing and, should the game start the next strike right at the
    // cast's end, half the swing has been shown. (0.5.0) Both numbers are the cast copy's own in the weapon file.
    public float CastTime;     // seconds from the press to the middle of the hit (the animation's, at x1.5)
    public float PostTime;     // seconds after the hit until the next move can start
    public bool FitToCast;     // the client stretches the animation so that its hit meets the cast's end (attack speed)
    public float FadeIn;       // seconds the client blends into the animation (0 = 0.1 s)
    // (0.5.0, his web page) the hit inside the animation, in clip seconds; -1 = the clip's own marks (OwnAnimData)
    public float HitStart = -1, HitEnd = -1;
    public float Rate;         // the animation's speed when not fitted to its cast (0 = x1.5)
    public string Title;
    // (0.6.0, his web page) the shield's corrections in this move (PackShield), sorted by time; empty = none
    public System.Collections.Generic.List<PackShield.Key> ShieldKeys = new();
}

/// <summary>
/// Everything the mod adds, as copies of the game's prefabs (Copies.Defs); the same list on the server and the client.
///
///   SS_Item_Weapon_SwordShield_T08   the weapon: a copy of the Sanguine sword (kind Sword, so the game holds it as a
///                                    sword and Bloodcraft counts it as one), with its own equip effect
///   SS_EquipBuff_SwordShield         the equip effect: puts our three moves on the bar (LMB, Q, E)
///   SS_Item_Weapon_SwordShield_T03   (0.2.0, his order 2026-12-11 «обычный медный меч, вот этот щит, предмет оружия и
///                                    его одна способность с иконкой новой») the copper weapon: a copy of the copper
///                                    sword (its stats and look), his generated shield, LMB + Q only, as the game's
///                                    copper sword has (EquipBuff_Weapon_Sword_Ability02: one ability; Ability03 = Q + E)
///   SS_EquipBuff_SwordShield_T03     its equip effect: our LMB and Q (parry) on the bar
///   SS_Primary_Group / _Cast01..03   LMB: the sword's own three-hit combo, timed to his animations A, B, C
///   SS_Parry_Group / _Cast / _Buff   Q: parry. The militia guard's block (blocks hits from the front, stuns a melee
///                                    attacker) with a short window
///   SS_Bash_Group / _Cast            E: shield strike. The militia heavy's shield bash (hit in front, knockback, snare)
///                                    that also puts the barrier on the striker
///   SS_Barrier_Buff                  the barrier: a damage-absorbing shield (the Blood Rage shield) that grows with max health
///
/// Q and E groups are copies of the sword's own Q group (a player's group: bar icon, tooltip, weapon-cooldown rules)
/// that start the creature casts instead of the sword's (the SpellForge "hybrid" route).
/// Names are part of the GUID and GUIDs are saved with the world: never rename what has been played with.
/// </summary>
internal static class Catalog
{
    // the game's prefabs the weapon is made of
    public const int SwordItem = -774462329;          // Item_Weapon_Sword_T08_Sanguine
    public const int SwordEquipBuff = 1232942168;     // EquipBuff_Weapon_Sword_Ability03 (LMB, Q, E)
    public const int SwordPrimaryGroup = -2097352908; // AB_Vampire_Sword_Primary_MeleeAttack_AbilityGroup
    public static readonly int[] SwordPrimaryCasts = { -2110227527, 1894476748, -371304967 }; // ..._Cast01..03
    public const int SwordQGroup = -2029046970;       // AB_Vampire_Sword_Whirlwind_Spin_AbilityGroup
    public const int SwordEGroup = 1335008684;        // AB_Vampire_Sword_Shockwave_Main_AbilityGroup
    public const int GuardBlockCast = 1593328493;     // AB_Militia_Guard_Block_Cast
    public const int GuardBlockBuff = -1127662277;    // AB_Militia_Guard_Block_Buff
    public const int ShieldBashCast = 2095640768;     // AB_Militia_Heavy_ShieldBash_Cast (its hit: AB_Militia_Heavy_ShieldBash_Hit)
    public const int ShieldBashHit = 734492476;       // AB_Militia_Heavy_ShieldBash_Hit
    public const int BloodShield = -1605515615;       // AB_Blood_BloodRage_SpellMod_Buff_Shield

    // icons for the bar (client): the parry shows Chaos Barrier's, the shield strike Phantom Aegis's
    public const int ParryIconFrom = -1016145613;     // AB_Chaos_Barrier_AbilityGroup
    public const int BashIconFrom = -2053450457;      // AB_Illusion_PhantomAegis_AbilityGroup

    public const int CopperSwordItem = -2037272000;   // Item_Weapon_Sword_T03_Copper
    public const int SwordEquipBuffQ = 239719656;     // EquipBuff_Weapon_Sword_Ability02 (LMB, Q: the copper sword's)

    public const string ItemName = "SS_Item_Weapon_SwordShield_T08";
    /// <summary>
    /// The weapon's GUID is chosen, not hashed: above every item of the game (the highest, Item_Cloak_T02_MilitiaMonk,
    /// is 2147390246; analysis/spells/prefabs.tsv) and taken by no prefab. The game numbers items in rising order of
    /// GUID (ItemKeys.cs), so ours is always LAST: no number of the game's own items (or of Blightworks') moves. A
    /// client with our client part then reads every item right also on a server WITHOUT this mod, and a client without
    /// it reads the game's items right on a server with it (only our weapon itself would be unknown to it).
    /// </summary>
    public const int ItemGuid = 2147466923;
    /// <summary>The copper weapon's GUID, chosen the same way: one above the Sanguine one, so it is the very last item
    /// and the Sanguine one keeps the number it had (free in analysis/spells/prefabs.tsv, 2026-12-11).</summary>
    public const int CopperItemGuid = 2147466924;
    public const string CopperItemName = "SS_Item_Weapon_SwordShield_T03";
    public const string CopperEquipBuffName = "SS_EquipBuff_SwordShield_T03";
    public const string EquipBuffName = "SS_EquipBuff_SwordShield";
    public const string PrimaryGroupName = "SS_Primary_Group";
    public const string ParryGroupName = "SS_Parry_Group", ParryCastName = "SS_Parry_Cast", ParryBuffName = "SS_Parry_Buff";
    public const string BashGroupName = "SS_Bash_Group", BashCastName = "SS_Bash_Cast", BarrierName = "SS_Barrier_Buff";
    public static string PrimaryCastName(int i) => "SS_Primary_Cast0" + (i + 1);

    // ---- the numbers: (0.5.0) in the weapon file (Shared/Packs/swordshield.json), read through these names
    // (his animations at x1.5, his choice 2026-12-11: hit start / hit end / length
    //   A 0.28 / 0.39 / 1.25   B 0.11 / 0.19 / 0.33   C 0.39 / 0.47 / 1.11   parry 0.03 / 0.11 / 0.53   strike 0.03 / 0.13 / 0.72;
    // the next swing may start when the hit of this one is over (post = hit end - hit start), as with the game's sword)
    public static IEnumerable<Move> Moves { get { Define(); return _moves; } }
    public static float ParryWindow => Pack.F(ParryBuffName, "lifetime");          // seconds the block (and the stun of a melee attacker) lasts
    // (0.1.2, his test: «парирование не дает некоторое время двигаться») ours slows to half for 0.3 s, the window is free
    public static float[] ParryMovement => Slow(ParryCastName);                     // multiplier, in, duration, out
    // (0.1.2, «рывок используется с сильной задержкой») over 0.25 s along the vampires' Veil dash curve
    public static float BashDashSeconds => Pack.F(BashCastName, "dash.seconds");
    public static int BashDashCurve => (int)Pack.Num(BashCastName, "dash.curve");    // CurveReference of AB_Vampire_VeilOf*_DashCast (MoveDuringCastData.CurveZ)
    public static float[] BashMovement => Slow(BashCastName);
    public static float ParryCooldown => Pack.F(ParryCastName, "cooldown");
    public static float BashCooldown => Pack.F(BashCastName, "cooldown");
    public static float BarrierSeconds => Pack.F(BarrierName, "lifetime");
    public static float BarrierOfMaxHealth => Pack.F(BarrierName, "absorb.maxHealthShare");   // the barrier absorbs this share of max health (besides the shield's own spell-power part)

    static float[] Slow(string cast) => new[] { Pack.F(cast, "slow.multiplier"), Pack.F(cast, "slow.in"), Pack.F(cast, "slow.duration"), Pack.F(cast, "slow.out") };

    /// <summary>What a copy is, for the parts of the mod that find copies again.</summary>
    internal sealed class Tag { public string Kind; public Move Move; public Weapon Weapon; public Pack.CopyEntry Entry; }

    /// <summary>One of our weapons: its tier, the shield it shows (client), its texts.</summary>
    internal sealed class Weapon
    {
        public string Item, EquipBuff, Pack;
        public string Key;         // (0.8.0) T03 .. T08, A06, A08, U08: `.ss give`, the client's settings section
        public int Guid, Tier;
        public bool HasShield => Shield != null;   // (0.10.0) the throwing axes have none: the client leaves their model and stance to the game
        public string Shield;      // our shield (Client/Assets/shield_<x>.* or a models folder), a part of the weapon's model on the client (WeaponModel)
        public PackShield.Place ShieldPlace;   // (0.6.0, his web page) where it hangs; null = the mod's own place from the hand
        public PackShield.Stance Stance;       // (0.7.0) the left arm while no move plays; null = the game's own arm
        public string Name, Description, Icon;
        public (int Slot, string Group)[] Slots;
    }

    /// <summary>Texts and icon of one of our ability groups (client: the bar and its tooltip).</summary>
    internal sealed class GroupText { public string Group, Name, Description, Icon; public int IconFrom; }

    /// <summary>(0.9.0) A property of ours for a legendary weapon's ability (Pack.SpellModEntry).</summary>
    internal sealed class SpellModDef { public string Name, Text; public int Guid, From; }
    static readonly List<SpellModDef> _spellMods = new();
    public static IEnumerable<SpellModDef> SpellMods { get { Define(); return _spellMods; } }

    static readonly Dictionary<string, List<string>> _fixedMods = new();
    /// <summary>(0.9.1) Copy name of an item -> the names of the properties it always has (Q, E).</summary>
    public static Dictionary<string, List<string>> FixedAbilityMods { get { Define(); return _fixedMods; } }
    static readonly List<string> _reflect = new();
    /// <summary>(0.9.0) The names of the copies marked "reflect" in the weapon file.</summary>
    public static IEnumerable<string> ReflectEffects { get { Define(); return _reflect; } }

    static readonly Dictionary<string, Pack.ReturnEntry> _returns = new();
    /// <summary>(0.10.0) Copy name of a projectile that comes back -> what it does after a hit.</summary>
    public static Dictionary<string, Pack.ReturnEntry> Returning { get { Define(); return _returns; } }

    static Weapon[] _weapons = Array.Empty<Weapon>();
    static readonly List<Move> _moves = new();
    static readonly List<GroupText> _groups = new();

    public static Weapon[] Weapons { get { Define(); return _weapons; } }
    public static IEnumerable<GroupText> Groups { get { Define(); return _groups; } }
    static readonly List<GroupText> _buffs = new();
    /// <summary>(0.10.3) Texts and icon of our effects on the effect bar (client).</summary>
    public static IEnumerable<GroupText> Buffs { get { Define(); return _buffs; } }
    public static Weapon Sanguine => WeaponByItem(ItemName);
    public static Weapon Copper => WeaponByItem(CopperItemName);
    static Weapon WeaponByItem(string item) => Array.Find(Weapons, w => w.Item == item);
    /// <summary>(0.8.0) The weapon with this key (T03, A06, U08 ...; also 3, a6, u), null when there is none.</summary>
    public static Weapon WeaponByKey(string key)
    {
        key = (key ?? "").Trim();
        if (key.Length == 0) return null;
        if (int.TryParse(key, out int tier)) key = "T" + tier.ToString("00");
        else if (key.Length == 1) key += "08";                                   // u -> U08
        else if (char.IsDigit(key[key.Length - 1]) && !char.IsDigit(key[key.Length - 2])) key = key.Substring(0, key.Length - 1) + "0" + key.Substring(key.Length - 1);   // a6 -> A06, ax3 -> AX03
        return Array.Find(Weapons, w => string.Equals(w.Key, key, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Our weapon with this item GUID (null for any other).</summary>
    public static Weapon WeaponOf(int itemGuid)
    {
        foreach (Weapon w in Weapons) if (w.Guid == itemGuid) return w;
        return null;
    }

    /// <summary>The copy of a weapon's item (null while not made).</summary>
    public static Copy ItemOf(Weapon w) => Copies.Get(w.Item);

    static bool _defined;

    /// <summary>(0.5.0) The copies, weapons, moves and texts of every weapon file (Pack.cs), in the files' order.</summary>
    public static void Define()
    {
        if (_defined) return;
        _defined = true;
        Pack.Load();
        foreach (string line in Pack.Report) Game.Log.LogInfo($"{ModInfo.NAME}: {line}");

        var weapons = new List<Weapon>();
        foreach (Pack.File1 p in Pack.Loaded)
        {
            var moves = new Dictionary<string, Move>(StringComparer.Ordinal);
            foreach (Pack.MoveEntry m in p.Moves)
            {
                Pack.CopyEntry cast = p.Copies.Find(c => c.Name == m.Cast);
                var move = new Move { Cast = m.Cast, Clip = m.Clip, CastTime = (float)cast.Set["cast.time"], PostTime = (float)cast.Set["cast.post"], FitToCast = m.FitToCast, FadeIn = m.FadeIn, Title = m.Title, HitStart = m.HitStart, HitEnd = m.HitEnd, Rate = m.Rate, ShieldKeys = m.ShieldKeys };
                moves[m.Cast] = move;
                _moves.Add(move);
            }
            var byItem = new Dictionary<string, Weapon>(StringComparer.Ordinal);
            foreach (Pack.WeaponEntry e in p.Weapons)
            {
                Pack.CopyEntry item = p.Copies.Find(c => c.Name == e.Item), buff = p.Copies.Find(c => c.Name == e.EquipBuff);
                var slots = new List<(int, string)>();
                if (buff.Slots != null) foreach (Pack.SlotEntry s in buff.Slots.Set) slots.Add((s.Slot, s.Group));
                var w = new Weapon { Item = e.Item, EquipBuff = e.EquipBuff, Pack = p.Id, Guid = item.Guid.Value, Tier = e.Tier, Key = e.Key, Shield = e.Shield, ShieldPlace = e.ShieldPlace, Stance = e.Stance, Name = e.Name, Description = e.Description, Icon = e.Icon, Slots = slots.ToArray() };
                weapons.Add(w);
                byItem[e.Item] = w;
                byItem[e.EquipBuff] = w;
            }
            foreach (Pack.SpellModEntry m in p.SpellMods) _spellMods.Add(new SpellModDef { Name = m.Name, Text = m.Text, Guid = m.Guid, From = m.From });
            foreach (Pack.GroupEntry g in p.Buffs)
            {
                Pack.Fill(g.Description, p, out string text);
                _buffs.Add(new GroupText { Group = g.Group, Name = g.Name, Description = text, Icon = g.Icon, IconFrom = g.IconFrom });
            }
            foreach (Pack.GroupEntry g in p.Groups)
            {
                Pack.Fill(g.Description, p, out string text);
                _groups.Add(new GroupText { Group = g.Group, Name = g.Name, Description = text, Icon = g.Icon, IconFrom = g.IconFrom });
            }
            foreach (Pack.CopyEntry c in p.Copies)
            {
                Pack.CopyEntry entry = c;
                if (c.Reflect) _reflect.Add(c.Name);
                if (c.Returns != null) _returns[c.Name] = c.Returns;
                if (c.AbilityMods.Count > 0) _fixedMods[c.Name] = c.AbilityMods;
                var def = new CopyDef { Name = c.Name, Source = c.From };
                foreach (Pack.RefEntry r in c.Refs) def.Refs[r.Game] = r.Ours;
                moves.TryGetValue(c.Name, out Move move);
                byItem.TryGetValue(c.Name, out Weapon weapon);
                string kind = c.Recipe != null ? "recipe" : weapon != null ? (weapon.Item == c.Name ? "item" : "equipbuff") : move != null ? "cast" : c.Starts.Count > 0 || c.Refs.Count > 0 && c.Set.Count == 0 ? "group" : "effect";
                def.Tag = new Tag { Kind = kind, Move = move, Weapon = weapon, Entry = c };
                if (c.Set.Count > 0 || c.Remove.Count > 0 || c.Slots != null || c.Starts.Count > 0 || c.SpawnOnCast.Count > 0 || c.CastSequenceFrom != 0 || c.NoCastSequence || c.RollsFrom != 0 || c.AbilityMods.Count > 0
                    || c.StatScale.Count > 0 || c.StatAdd.Count > 0 || c.Consume.Count > 0 || c.AlsoApply.Count > 0 || c.OnConsume.Count > 0
                    || c.StatReplace.Count > 0 || c.ClearApply.Count > 0 || c.Recipe != null)
                    def.Edit = copy => Apply(copy, entry);
                Copies.Defs.Add(def);
            }
        }
        _weapons = weapons.ToArray();
    }

    /// <summary>The explicit GUID a pack gives a copy (our weapons' items), or null: the GUID is then a hash of the name.</summary>
    public static int? ChosenGuid(string name)
    {
        Define();
        foreach (Pack.File1 p in Pack.Loaded)
            foreach (Pack.CopyEntry c in p.Copies)
                if (c.Name == name) return c.Guid;
        return null;
    }

    public static Tag TagOf(Copy copy) => copy?.Def.Tag as Tag;
    public static Copy Item => Copies.Get(ItemName);

    /// <summary>The move whose cast copy has this GUID (null for any other).</summary>
    public static Move MoveOfCast(int guid) => TagOf(Copies.Get(guid))?.Move;

    // ------------------------------------------------------------------ edits

    /// <summary>
    /// Everything a pack entry changes in its copy, in a fixed order: the checked fields (in the order of Pack.Fields),
    /// the components it removes, the slot list of an equip effect, the start list of a group, what a cast spawns.
    /// </summary>
    static unsafe void Apply(Copy copy, Pack.CopyEntry e)
    {
        if (e.Recipe != null) { Recipes.Write(copy, e.Recipe); if (copy.Problem != null) return; }
        foreach (Pack.Field f in Pack.Fields)
        {
            if (!e.Set.TryGetValue(f.Key, out double value)) continue;
            if (f.AddIfMissing != null && Raw.Find(copy.Entity, f.Component).Name == null)
            {
                try { Game.EM.AddComponent(copy.Entity, f.AddIfMissing()); }
                catch (Exception ex) { copy.Problem = $"{f.Key}: {f.Component} could not be added: {ex.Message}"; return; }
            }
            if (f.TagOnly) continue;       // (0.10.1) the field IS the component: nothing to write
            Raw.Comp c = Raw.Find(copy.Entity, f.Component, true);
            if (c.Data == null)
            {
                if (f.Optional) continue;
                // (0.10.0) a client keeps fewer components of a prefab: what it lacks is the server's business alone
                if (f.ClientMayLack && !Game.IsServer) { SequenceNotes.Add($"{copy.Name}: no {f.Component} on this side, '{f.Key}' is the server's only"); continue; }
                copy.Problem = $"{f.Key}: the copy has no {f.Component}"; return;
            }
            if (c.Size < Math.Max(f.MinSize, f.Offset + (f.IsByte ? 1 : 4))) { copy.Problem = $"{f.Key}: {f.Component} is {c.Size} bytes, shorter than the field needs"; return; }
            if (f.IsByte) c.Data[f.Offset] = f.AnyByte ? (byte)Math.Clamp((int)value, 0, 255) : (byte)(value != 0 ? 1 : 0);
            else if (f.IsInt) *(int*)(c.Data + f.Offset) = (int)value;
            else *(float*)(c.Data + f.Offset) = (float)value;
            f.Also?.Invoke((IntPtr)c.Data);
        }
        foreach (string r in e.Remove) { Remove(copy, r); if (copy.Problem != null) return; }
        if (e.Slots != null)
        {
            var slots = new List<(int, string)>();
            foreach (Pack.SlotEntry s in e.Slots.Set) slots.Add((s.Slot, s.Group));
            EditEquipBuff(copy, slots.ToArray(), e.Slots.KeepGame);
            if (copy.Problem != null) return;
        }
        if (e.Starts.Count > 0) { StartWith(copy, e.Starts); if (copy.Problem != null) return; }
        foreach (Pack.SpawnEntry s in e.SpawnOnCast) { SpawnOnCast(copy, s.Prefab); if (copy.Problem != null) return; }
        if (e.CastSequenceFrom != 0) { CastSequenceFrom(copy, e.CastSequenceFrom); if (copy.Problem != null) return; }
        if (e.NoCastSequence) { NoCastSequence(copy); if (copy.Problem != null) return; }
        if (e.RollsFrom != 0) { RollsFrom(copy, e.RollsFrom); if (copy.Problem != null) return; }
        if (e.AbilityMods.Count > 0) { AbilityMods(copy, e.AbilityMods); if (copy.Problem != null) return; }
        if (e.StatScale.Count > 0 || e.StatAdd.Count > 0) { Stats(copy, e); if (copy.Problem != null) return; }
        if (e.StatReplace.Count > 0) { StatReplace(copy, e.StatReplace); if (copy.Problem != null) return; }
        // the effect lists below exist in full only on a server (a client keeps fewer components of a prefab) and
        // only the server acts on them
        if (!Game.IsServer) return;
        if (e.Consume.Count > 0) { ConsumeOnly(copy, e.Consume); if (copy.Problem != null) return; }
        foreach (int entry in e.ClearApply) { ClearApply(copy, entry); if (copy.Problem != null) return; }
        foreach (Pack.AlsoEntry a in e.AlsoApply) { AlsoApply(copy, a); if (copy.Problem != null) return; }
        foreach (Pack.OnConsumeEntry a in e.OnConsume) { OnConsume(copy, a); if (copy.Problem != null) return; }
    }

    /// <summary>
    /// (0.8.0, his «характеристики чуть более защитные») An item's own stat list (ModifyUnitStatBuff_DOTS: StatType @4,
    /// ModificationType @5, Value @8): the game's entries multiplied by stat name, then entries of ours. Both parts do
    /// it: the holder's numbers come from the server's list, the tooltip from the client's prefab.
    /// </summary>
    static unsafe void Stats(Copy copy, Pack.CopyEntry e)
    {
        Raw.Comp s = Raw.Find(copy.Entity, "ModifyUnitStatBuff_DOTS", true);
        if (s.Data == null || s.Size < 0x24)
        {
            // (a client's prefab without the list: its tooltip then has nothing of ours to show, the game goes on)
            if (Game.IsServer) copy.Problem = "the item has no stat list"; else SequenceNotes.Add($"{copy.Name}: no stat list on this side, the numbers are the server's only");
            return;
        }
        foreach (var kv in e.StatScale)
        {
            if (!Enum.TryParse(kv.Key, out ProjectM.UnitStatType stat)) { copy.Problem = $"stats: no stat named {kv.Key}"; return; }
            bool found = false;
            for (int i = 0; i < s.Length; i++)
            {
                byte* at = s.Data + (long)i * s.Size;
                if (at[4] != (byte)stat) continue;
                *(float*)(at + 8) = (float)Math.Round(*(float*)(at + 8) * kv.Value, 3);
                found = true;
            }
            if (!found) { copy.Problem = $"stats: the item has no {kv.Key} to scale"; return; }
        }
        foreach (Pack.StatEntry a in e.StatAdd)
        {
            if (!Enum.TryParse(a.Stat, out ProjectM.UnitStatType stat) || !Enum.TryParse(a.Kind, out ProjectM.ModificationType kind)) { copy.Problem = $"stats: {a.Stat} / {a.Kind} is not a stat / a kind of the game"; return; }
            if (!Copies.AddStat(copy.Entity, (byte)stat, (byte)kind, (float)a.Value)) { copy.Problem = $"stats: {a.Stat} could not be added"; return; }
        }
    }

    /// <summary>
    /// (0.10.0) An effect's stat list (ModifyUnitStatBuff_DOTS, as in Stats above) is exactly the given entries: the
    /// catch effect of the throwing axes is the axes' Frenzy effect with "physical power" in place of attack speed.
    /// The game's first entry is the template for what is not set (Copies.AddStat). Both parts do it (a client shows
    /// an effect's numbers from its own prefab); a client's prefab without the list is left alone.
    /// </summary>
    static unsafe void StatReplace(Copy copy, List<Pack.StatEntry> entries)
    {
        Raw.Comp s = Raw.Find(copy.Entity, "ModifyUnitStatBuff_DOTS", true);
        if (s.Data == null || s.Size < 0x24)
        {
            if (Game.IsServer) copy.Problem = "the effect has no stat list"; else SequenceNotes.Add($"{copy.Name}: no stat list on this side, the numbers are the server's only");
            return;
        }
        int had = s.Length;
        foreach (Pack.StatEntry a in entries)
        {
            if (!Enum.TryParse(a.Stat, out ProjectM.UnitStatType stat) || !Enum.TryParse(a.Kind, out ProjectM.ModificationType kind)) { copy.Problem = $"stats: {a.Stat} / {a.Kind} is not a stat / a kind of the game"; return; }
            if (!Copies.AddStat(copy.Entity, (byte)stat, (byte)kind, (float)a.Value, (float)a.PerStack)) { copy.Problem = $"stats: {a.Stat} could not be added"; return; }
        }
        // the game's own entries go: the new ones move to the front
        Raw.Comp now = Raw.Find(copy.Entity, "ModifyUnitStatBuff_DOTS", true);
        if (now.Data == null || now.Length != had + entries.Count) { copy.Problem = "stats: the list did not grow as asked"; return; }
        var bytes = new byte[(long)entries.Count * now.Size];
        for (int i = 0; i < bytes.Length; i++) bytes[i] = now.Data[(long)had * now.Size + i];
        byte* data = Tools.Resize(copy.Entity, "ModifyUnitStatBuff_DOTS", entries.Count, out int size);
        if (data == null || size != now.Size) { copy.Problem = "stats: the list could not be resized"; return; }
        for (int i = 0; i < bytes.Length; i++) data[i] = bytes[i];
    }

    /// <summary>
    /// (0.10.0) An entry of ApplyBuffOnGameplayEvent applies nothing any more (Buff0..Buff3 = 0). The game's own data
    /// has such entries (the X-Strike projectile's second: filled only by a jewel), so an empty one is a known case.
    /// </summary>
    static unsafe void ClearApply(Copy copy, int entry)
    {
        Raw.Comp c = Raw.Find(copy.Entity, "ApplyBuffOnGameplayEvent", true);
        if (c.Data == null || c.Size < 0x28 || entry >= c.Length) { copy.Problem = $"clear apply: the copy has no effect entry {entry}"; return; }
        byte* at = c.Data + (long)entry * c.Size;
        for (int o = 0x18; o <= 0x24; o += 4) *(int*)(at + o) = 0;
    }

    /// <summary>
    /// (0.8.0) A block effect stops only the named kinds of hits. CreateGameplayEventsOnHitConsume, 24 bytes:
    /// EventId @0 (type, id), TeamFilter @8, SpellFilter @0xc (1 projectile, 2 area, 4 melee, 8 dash), DestroySpell
    /// @0x10, MaxAngleDiff @0x14. The other entries are taken out; their listeners stay and never hear anything.
    /// </summary>
    static unsafe void ConsumeOnly(Copy copy, List<string> kinds)
    {
        const string List = "CreateGameplayEventsOnHitConsume";
        Raw.Comp c = Raw.Find(copy.Entity, List);
        if (c.Data == null || c.Size < 0x18) { copy.Problem = "the effect stops no hits (no " + List + ")"; return; }
        int mask = 0;
        foreach (string k in kinds) mask |= Pack.ConsumeKinds[k];
        var keep = new List<byte[]>();
        for (int i = 0; i < c.Length; i++)
        {
            byte* at = c.Data + (long)i * c.Size;
            if ((*(int*)(at + 0xc) & mask) == 0) continue;
            var b = new byte[c.Size];
            for (int k = 0; k < b.Length; k++) b[k] = at[k];
            keep.Add(b);
        }
        if (keep.Count == 0) { copy.Problem = $"the effect stops none of: {string.Join(", ", kinds)}"; return; }
        byte* data = Tools.Resize(copy.Entity, List, keep.Count, out int size);
        if (data == null || size != keep[0].Length) { copy.Problem = List + " could not be resized"; return; }
        for (int i = 0; i < keep.Count; i++) for (int k = 0; k < size; k++) data[(long)i * size + k] = keep[i][k];
    }

    static int BuffOf(Copy copy, string ours, int game)
    {
        if (ours == null) return Game.TryPrefab(game, out _) ? game : 0;
        Copy c = Copies.Get(ours);
        return c != null && c.Ok ? c.Guid.GuidHash : 0;
    }

    /// <summary>
    /// (0.8.0) One more effect in an entry of ApplyBuffOnGameplayEvent (72 bytes; Buff0..Buff3 @0x18, 0x1c, 0x20, 0x24:
    /// the game applies all of them; SpellForge's hybrids do the same).
    /// </summary>
    static unsafe void AlsoApply(Copy copy, Pack.AlsoEntry a)
    {
        int guid = BuffOf(copy, a.Ours, a.Game);
        if (guid == 0) { copy.Problem = $"also apply: {a.Ours ?? a.Game.ToString()} is not there"; return; }
        Raw.Comp c = Raw.Find(copy.Entity, "ApplyBuffOnGameplayEvent", true);
        if (c.Data == null || c.Size < 0x28 || a.Entry >= c.Length) { copy.Problem = $"also apply: the copy has no effect entry {a.Entry}"; return; }
        byte* at = c.Data + (long)a.Entry * c.Size;
        for (int o = 0x18; o <= 0x24; o += 4)
        {
            if (*(int*)(at + o) == guid) return;
            if (*(int*)(at + o) != 0) continue;
            *(int*)(at + o) = guid;
            return;
        }
        copy.Problem = $"also apply: effect entry {a.Entry} has no free place";
    }

    /// <summary>
    /// (0.8.0, his «каждый отражённый снаряд лечит персонажа») A block effect gives its OWNER an effect for every hit of
    /// one kind it stops. The game's wiring (ability-system-map): the stop entry of that kind names an event; a
    /// listener { EventIdIndex @0 -> GameplayEventIdMapping, EventIndexOfType @4 -> the entry in the list of its
    /// type, ConditionBlob @8, type @0x10 (1 = ApplyBuff), event @0x14 } ties the event to what happens. One entry
    /// is added to each of the three lists.
    /// </summary>
    static unsafe void OnConsume(Copy copy, Pack.OnConsumeEntry a)
    {
        int guid = BuffOf(copy, a.Ours, 0);
        if (guid == 0) { copy.Problem = $"on consume: {a.Ours} is not there"; return; }
        int kind = Pack.ConsumeKinds[a.Kind];
        Raw.Comp stops = Raw.Find(copy.Entity, "CreateGameplayEventsOnHitConsume");
        long ev = 0;
        bool found = false;
        for (int i = 0; stops.Data != null && stops.Size >= 0x18 && i < stops.Length && !found; i++)
        {
            byte* at = stops.Data + (long)i * stops.Size;
            if (*(int*)(at + 0xc) == kind) { ev = *(long*)at; found = true; }
        }
        if (!found) { copy.Problem = $"on consume: the effect stops no {a.Kind} hits"; return; }

        Raw.Comp map = Raw.Find(copy.Entity, "GameplayEventIdMapping");
        if (map.Data == null || map.Size != 0x20) { copy.Problem = "on consume: no event table of 32-byte entries"; return; }
        byte[] mapEntry = null;
        for (int i = 0; i < map.Length && mapEntry == null; i++)
        {
            byte* at = map.Data + (long)i * map.Size;
            if (*(long*)(at + 0xc) != ev) continue;
            mapEntry = new byte[map.Size];
            for (int k = 0; k < mapEntry.Length; k++) mapEntry[k] = at[k];
        }
        if (mapEntry == null) { copy.Problem = "on consume: the event is not in the event table"; return; }
        int mapIndex = map.Length;
        Raw.Comp apply = Raw.Find(copy.Entity, "ApplyBuffOnGameplayEvent");
        Raw.Comp listen = Raw.Find(copy.Entity, "GameplayEventListeners");
        if (apply.Name == null || apply.Size != 0x48 || listen.Name == null || listen.Size != 0x20) { copy.Problem = "on consume: effect / listener lists of another size than known"; return; }
        int applyIndex = apply.Data == null ? 0 : apply.Length;

        byte* m = Tools.Append(copy.Entity, "GameplayEventIdMapping", out int ms, out _);
        if (m == null || ms != mapEntry.Length) { copy.Problem = "on consume: the event table could not grow"; return; }
        for (int k = 0; k < ms; k++) m[k] = mapEntry[k];
        *(double*)m = 0;                // NextTriggerTime
        *(int*)(m + 0x18) = 0;          // CurrentTriggers

        byte* b = Tools.Append(copy.Entity, "ApplyBuffOnGameplayEvent", out int bs, out _);
        if (b == null || bs != 0x48) { copy.Problem = "on consume: the effect list could not grow"; return; }
        *(int*)b = 1;                   // ApplyBuffTarget.Owner
        b[0x14] = 1;                    // Stacks
        *(int*)(b + 0x18) = guid;

        byte* l = Tools.Append(copy.Entity, "GameplayEventListeners", out int ls, out _);
        if (l == null || ls != 0x20) { copy.Problem = "on consume: the listener list could not grow"; return; }
        *(int*)l = mapIndex;
        *(int*)(l + 4) = applyIndex;
        *(int*)(l + 0x10) = 1;          // GameplayEventTypeEnum.ApplyBuff
        *(long*)(l + 0x14) = ev;
    }

    /// <summary>
    /// (0.8.0) A legendary item rolls its properties from its LegendaryItemGeneratorTemplate (three blob pointers: the
    /// first is the same for the game's ancestral and unique swords, the other two are the pools of ability
    /// properties). The unique sword's pools are properties of the SWORD's own Q and E (whirlwind, shockwave), which
    /// our weapon does not have, so the copy takes the template of another item (the ancestral sword: stat properties
    /// and an infusion). The three legendary components themselves must stay: a copy of the unique sword WITHOUT them
    /// ended the server (a null read in a Burst job, right after SetupServerSettings went over the prefabs; found by
    /// the client part's lab run on the test server, 2026-12-12). The pointers are those of the game's own prefab,
    /// as in any copy of it.
    /// </summary>
    static unsafe void RollsFrom(Copy copy, int game)
    {
        const string Template = "LegendaryItemGeneratorTemplate";
        if (!Game.TryPrefab(game, out Entity from)) { copy.Problem = $"rolls: the game prefab {game} is not there"; return; }
        Raw.Comp src = Raw.Find(from, Template);
        Raw.Comp mine = Raw.Find(copy.Entity, Template, true);
        if (src.Name == null && mine.Name == null) { SequenceNotes.Add($"{copy.Name}: no {Template} on this side, the rolls are the server's only"); return; }
        if (src.Data == null || mine.Data == null || src.Size != mine.Size || src.Size < 24) { copy.Problem = $"rolls: {Template} sizes {src.Size} / {mine.Size}"; return; }
        for (int i = 0; i < src.Size; i++) mine.Data[i] = src.Data[i];
    }

    /// <summary>
    /// (0.9.0, his «нет отображения как у уникального») A unique weapon of the game always rolls ONE fixed property for
    /// its Q and one for its E: its two ability pools (LegendaryItemGeneratorTemplate @8 and @0x10, blobs of 288 bytes,
    /// read on the test server 2026-12-12) hold four tiers with one SpawnBlobSpellMod { Id, Flags } each, all the same
    /// id. Our copy gets copies of those two blobs with OUR property ids in place of the sword's, so the game itself
    /// gives every new item our two properties and the tooltip lists them under «Модификация способности».
    /// </summary>
    static unsafe void AbilityMods(Copy copy, List<string> names)
    {
        const string Template = "LegendaryItemGeneratorTemplate";
        Raw.Comp mine = Raw.Find(copy.Entity, Template, true);
        if (mine.Name == null) { SequenceNotes.Add($"{copy.Name}: no {Template} on this side, the rolls are the server's only"); return; }
        if (mine.Data == null || mine.Size < 24) { copy.Problem = $"ability properties: {Template} of {mine.Size} bytes"; return; }
        for (int i = 0; i < names.Count; i++)
        {
            SpellModDef def = _spellMods.Find(m => m.Name == names[i]);
            byte** slot = (byte**)(mine.Data + 8 + 8 * i);
            if (def == null || *slot == null) { copy.Problem = $"ability properties: '{names[i]}' is not known, or the item has no pool {i}"; return; }
            byte* blob = CloneBlob(*slot, out int length);
            int swapped = 0;
            for (int at = 0; at + 4 <= length; at += 4)
                if (*(int*)(blob + at) == def.From) { *(int*)(blob + at) = def.Guid; swapped++; }
            if (swapped == 0) { copy.Problem = $"ability properties: pool {i} does not hold {def.From} (the property '{def.Name}' starts from)"; return; }
            *slot = blob;
        }
    }

    /// <summary>
    /// A copy of a blob asset in memory of our own, never freed (a few hundred bytes per start). A blob is its data
    /// with a header of 32 bytes in front: the data's own address (ValidationPtr), the length @8, allocator, hash.
    /// Offsets inside a blob are relative, so the bytes can be copied as they are.
    /// </summary>
    internal static unsafe byte* CloneBlob(byte* data, out int length)
    {
        length = *(int*)(data - 32 + 8);
        if (length <= 0 || length > 1 << 20) throw new InvalidOperationException($"a blob of {length} bytes");
        byte* mem = (byte*)System.Runtime.InteropServices.Marshal.AllocHGlobal(length + 32);
        Buffer.MemoryCopy(data - 32, mem, length + 32, length + 32);
        *(byte**)mem = mem + 32;
        return mem + 32;
    }

    /// <summary>
    /// (0.9.0) Server: our properties entered into the game's list of properties (SpellModCollectionSystem) with the
    /// record of the game property each starts from. No ability of ours reads a property, so the record changes
    /// nothing in play: it is there so that every place of the game that looks a property up finds ours.
    /// </summary>
    public static string RegisterSpellMods()
    {
        if (_spellMods.Count == 0) return null;
        var system = Game.World.GetExistingSystemManaged<ProjectM.Shared.SpellModCollectionSystem>();
        if (system == null) return "properties: no SpellModCollectionSystem";
        var list = system.SpellModCollection;
        int entered = 0, known = 0;
        foreach (SpellModDef m in _spellMods)
        {
            if (list.TryGetSpellMod(new Stunlock.Core.PrefabGUID(m.Guid), out _)) { known++; continue; }
            if (!list.TryGetSpellMod(new Stunlock.Core.PrefabGUID(m.From), out var record)) return $"properties: the game's list has no {m.From} yet ({m.Name} starts from it)";
            list.Register(new Stunlock.Core.PrefabGUID(m.Guid), record);
            entered++;
        }
        return $"properties: {entered} entered now, {known} were known";
    }

    /// <summary>What the last CastSequenceFrom did, for the client's log.</summary>
    public static readonly List<string> SequenceNotes = new();

    /// <summary>
    /// (0.7.0, his «VFX третьей атаки имеет направление слева направо, а нужно наоборот») The swing's trail and sound
    /// are not in the animation and not in the hit: the CLIENT's cast prefab carries a list AbilityCastSequenceData
    /// { SequenceGUID @0, Target @4, GetAITargetAimDistanceFactor @8 } (analysis/client/index/fields.tsv), one per cast
    /// of the combo. Our third strike plays animation A, so it takes the list of the game's FIRST cast. A server's
    /// prefabs have no such list (analysis/spells/catalog.tsv): there this does nothing.
    /// </summary>
    /// <summary>
    /// (0.12.1) A throw is no swing: the copy of a melee cast loses the client's list of swing sequences (trail and
    /// sound). A server's prefab has no such list: nothing to do there.
    /// </summary>
    static unsafe void NoCastSequence(Copy copy)
    {
        const string List = "AbilityCastSequenceData";
        Raw.Comp mine = Raw.Find(copy.Entity, List);
        if (mine.Name == null) { SequenceNotes.Add($"{copy.Name}: no {List} here: a server, nothing to do"); return; }
        int before = mine.Data == null ? 0 : mine.Length;
        Tools.Resize(copy.Entity, List, 0, out _);
        Raw.Comp now = Raw.Find(copy.Entity, List);
        int left = now.Data == null ? 0 : now.Length;
        if (left != 0) { SequenceNotes.Add($"{copy.Name}: swing trail NOT removed: {left} of {before} sequences stayed"); return; }   // a look only: the weapon works either way
        SequenceNotes.Add($"{copy.Name}: swing trail and sound removed: {before} -> 0 sequences");
    }

    static unsafe void CastSequenceFrom(Copy copy, int game)
    {
        const string List = "AbilityCastSequenceData";
        if (!Game.TryPrefab(game, out Entity from)) { copy.Problem = $"cast sequence: the game prefab {game} is not there"; return; }
        Raw.Comp src = Raw.Find(from, List);
        Raw.Comp mine = Raw.Find(copy.Entity, List);
        if (src.Name == null || mine.Name == null)
        {
            SequenceNotes.Add($"{copy.Name}: no {List} here ({(src.Name == null ? "the source has none" : "the copy has none")}): a server, nothing to do");
            return;
        }
        if (src.Size != mine.Size || src.Size < 4) { copy.Problem = $"cast sequence: element sizes {src.Size} / {mine.Size}"; return; }
        string Guids(Raw.Comp c)
        {
            var parts = new List<string>();
            for (int i = 0; c.Data != null && i < c.Length; i++) parts.Add((*(int*)(c.Data + (long)i * c.Size)).ToString());
            return parts.Count == 0 ? "none" : string.Join(", ", parts);
        }
        string before = Guids(mine);
        int n = src.Data == null ? 0 : src.Length, size0 = src.Size;
        var bytes = new byte[(long)n * size0];
        for (int i = 0; i < bytes.Length; i++) bytes[i] = src.Data[i];
        byte* data = Tools.Resize(copy.Entity, List, n, out int size);
        if (n > 0 && (data == null || size != size0)) { copy.Problem = "cast sequence: the list could not be resized"; return; }
        for (int i = 0; i < bytes.Length; i++) data[i] = bytes[i];
        SequenceNotes.Add($"{copy.Name}: swing trail and sound of {Game.PrefabName(game)}: sequences {before} -> {Guids(Raw.Find(copy.Entity, List))}{(before == Guids(src) ? " (they were the same: nothing changed to the eye)" : "")}");
    }

    /// <summary>
    /// The equip effect puts our groups on the bar (Sanguine: slot 0 LMB, 1 Q, 4 E; copper: 0 and 1).
    /// ReplaceAbilityOnSlotBuff (40 bytes): Target @0, Slot @4, ReplaceGroupId @8, NewGroupId @0xc, Priority @0x10,
    /// Condition @0x18 (blob), CastBlockType @0x20, CopyCooldown @0x24. The game's first entry is the template.
    /// keepOthers: the game's entries for other slots stay as they are (and an entry of ours keeps the rest of the game's
    /// entry for its slot); otherwise the list is exactly ours (0.1.x).
    /// </summary>
    static unsafe void EditEquipBuff(Copy copy, (int Slot, string Group)[] slots, bool keepOthers)
    {
        Raw.Comp b = Raw.Find(copy.Entity, "ReplaceAbilityOnSlotBuff");
        if (b.Data == null || b.Size < 0x28) { copy.Problem = "the equip effect has no slot list"; return; }
        int size0 = b.Size;
        var entries = new List<byte[]>();
        var bySlot = new Dictionary<int, int>();
        for (int i = 0; i < b.Length; i++)
        {
            var e = new byte[size0];
            for (int k = 0; k < size0; k++) e[k] = b.Data[(long)i * size0 + k];
            if (keepOthers) { bySlot[BitConverter.ToInt32(e, 4)] = entries.Count; entries.Add(e); }
            else if (i == 0) entries.Add(e);
        }
        byte[] template = entries[0];
        if (!keepOthers) entries.Clear();
        foreach ((int slot, string name) in slots)
        {
            Copy group = Copies.Get(name);
            if (group == null || !group.Ok) { copy.Problem = $"group {name} is missing"; return; }
            byte[] e;
            if (keepOthers && bySlot.TryGetValue(slot, out int at)) e = entries[at];
            else { e = (byte[])template.Clone(); entries.Add(e); }
            BitConverter.GetBytes(slot).CopyTo(e, 4);
            BitConverter.GetBytes(0).CopyTo(e, 8);
            BitConverter.GetBytes(group.Guid.GuidHash).CopyTo(e, 0xc);
        }
        byte* data = Tools.Resize(copy.Entity, "ReplaceAbilityOnSlotBuff", entries.Count, out int size);
        if (data == null || size != size0) { copy.Problem = "the equip effect's slot list could not be resized"; return; }
        for (int i = 0; i < entries.Count; i++)
            for (int k = 0; k < size; k++) data[(long)i * size + k] = entries[i][k];
    }

    /// <summary>A group starts exactly these casts (AbilityGroupStartAbilitiesBuffer, a list of GUIDs).</summary>
    static void StartWith(Copy copy, List<string> casts)
    {
        var guids = new int[casts.Count];
        for (int i = 0; i < casts.Count; i++)
        {
            Copy c = Copies.Get(casts[i]);
            if (c == null || !c.Ok) { copy.Problem = $"cast {casts[i]} is missing"; return; }
            guids[i] = c.Guid.GuidHash;
        }
        if (!Copies.SetGuids(copy.Entity, "AbilityGroupStartAbilitiesBuffer", guids)) copy.Problem = "the group has no start list";
    }

    static void Remove(Copy copy, string typeName)
    {
        Raw.Comp c = Raw.Find(copy.Entity, typeName);
        if (c.Name == null) return;   // not there
        if (!Game.EM.RemoveComponent(copy.Entity, new ComponentType { TypeIndex = c.Type })) copy.Problem = typeName + " could not be removed";
    }

    /// <summary>
    /// One more thing a cast spawns on its caster (the shield strike: the barrier). AbilitySpawnPrefabOnCast, 48 bytes:
    /// SpawnPrefab @0, Target @4 (0 = Owner); the game's first entry is the template.
    /// </summary>
    static unsafe void SpawnOnCast(Copy copy, string prefab)
    {
        Copy what = Copies.Get(prefab);
        if (what == null || !what.Ok) { copy.Problem = $"{prefab} is missing"; return; }
        Raw.Comp spawn = Raw.Find(copy.Entity, "AbilitySpawnPrefabOnCast");
        if (spawn.Data == null || spawn.Size < 8) { copy.Problem = "the cast spawns nothing"; return; }
        for (int i = 0; i < spawn.Length; i++)
            if (*(int*)(spawn.Data + (long)i * spawn.Size) == what.Guid.GuidHash) return;  // already there
        var template = new byte[spawn.Size];
        for (int i = 0; i < spawn.Size; i++) template[i] = spawn.Data[i];
        byte* e = Tools.Append(copy.Entity, "AbilitySpawnPrefabOnCast", out int size, out _);
        if (e == null || size != template.Length) { copy.Problem = $"{prefab} could not be added to what the cast spawns"; return; }
        for (int i = 0; i < size; i++) e[i] = template[i];
        *(int*)e = what.Guid.GuidHash;
        e[4] = 0;   // AbilitySpawnTarget.Owner
    }
}
