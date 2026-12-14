using System;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using Il2CppInterop.Runtime;
using ProjectM;
using ProjectM.Network;
using ProjectM.Shared;
using Stunlock.Core;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace SwordShield;

/// <summary>
/// Lab self-test (SWORDSHIELD_SELFTEST=1, tools/run-modtest.ps1 on a copy of his world): the copies and their numbers,
/// then on the world's (offline) player character: our equip effect puts our three groups on slots 0, 1 and 4; the
/// barrier absorbs what it should; the parry window closes after ParryWindow. Lines start with SSTEST.
/// </summary>
internal static unsafe partial class SelfTest
{
    static EntityManager EM => Game.EM;
    static int _ok, _bad;

    static void Line(string text) => Game.Log.LogInfo("SSTEST " + text);
    static void Check(bool ok, string what) { if (ok) _ok++; else _bad++; Line((ok ? "ok   " : "FAIL ") + what); }
    static string F(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>
    /// (0.5.0) Every copy as data: its components in order and the bytes of those the mod edits (blob pointers masked),
    /// so that a build from the weapon file can be compared with the build from code byte for byte.
    /// </summary>
    static unsafe void DumpCopies()
    {
        var edited = new HashSet<string> { "AbilityCastTimeData", "AbilityCooldownData", "GlobalCooldown", "LifeTime", "ModifyMovementDuringCastData",
            "MoveDuringCastData", "IncreaseAbsorbCapByMaxHealth", "ReplaceAbilityOnSlotBuff", "AbilityGroupStartAbilitiesBuffer", "AbilitySpawnPrefabOnCast", "EquippableData", "PrefabGUID" };
        foreach (Copy c in Copies.All)
        {
            var names = new List<string>();
            foreach (Raw.Comp k in Raw.Components(c.Entity))
            {
                string n = k.Name ?? "?";
                names.Add(n);
                if (!edited.Contains(ShortName(n)) || k.Data == null) continue;
                var bytes = new byte[k.Bytes];
                for (int i = 0; i < bytes.Length; i++) bytes[i] = k.Data[i];
                if (ShortName(n) == "ReplaceAbilityOnSlotBuff")
                    for (int e = 0; e + 0x20 <= bytes.Length; e += k.Size) for (int i = 0x18; i < 0x20; i++) bytes[e + i] = 0;
                Game.Log.LogInfo($"SSTEST DUMP {c.Name} {ShortName(n)} x{k.Length}: {BitConverter.ToString(bytes).Replace("-", "")}");
            }
            Game.Log.LogInfo($"SSTEST DUMP {c.Name} = {c.Guid.GuidHash} from {c.SourceGuid.GuidHash}: {string.Join(",", names)}");
        }
    }

    static string ShortName(string n) { int i = n.LastIndexOf('.'); return i >= 0 ? n.Substring(i + 1) : n; }


    /// <summary>(0.8.0) SWORDSHIELD_SELFTEST=probe: game prefabs as data (components, bytes), nothing else.</summary>
    static unsafe void Probe()
    {
        int[] guids = { -2085919458, -796306296, -2037272000, -1219959051, -903587404, -435501075, -1455388114, -774462329, -1215982687,
            2106567892, 220001518, 195858450, 1637216050, 436833018, 239719656, 1232942168, -1534520401, -1246704569, 636617116, 0x4c123979, -1127662277,
            -1020791769, 224337721 };
        foreach (int g in guids)
        {
            if (!Game.TryPrefab(g, out Entity e)) { Line($"PROBE {g}: no such prefab"); continue; }
            Line($"PROBE E {g} {Game.PrefabName(g)}  stats: {Copies.Stats(e)}");
            foreach (Raw.Comp k in Raw.Components(e))
            {
                string n = ShortName(k.Name ?? "?");
                if (n is "LocalToWorld" or "LocalTransform" or "Translation" or "Rotation" or "NetSnapshot" or "SnapshotFrameChangedBuffer" or "UpToDateUserBitMask") continue;
                var sb = new System.Text.StringBuilder();
                for (int i = 0; k.Data != null && i < k.Bytes && i < 400; i++) sb.Append(k.Data[i].ToString("x2"));
                Line($"PROBE   {n} {(k.IsBuffer ? "buffer" : "data")} {k.Size} x{k.Length} {sb}");
                // blob pointers: the header (32 bytes before the data: ValidationPtr, Length @8) and the data itself
                if (n is "LegendaryItemGeneratorTemplate" or "SpellModBlobReference" or "SpellModBlobReference_UI" && k.Data != null)
                    for (int b = 0; b + 8 <= k.Size; b += 8)
                    {
                        byte* blob = *(byte**)(k.Data + b);
                        if (blob == null) { Line($"PROBE     blob @{b}: null"); continue; }
                        int len = *(int*)(blob - 32 + 8);
                        var hb = new System.Text.StringBuilder();
                        for (int i = -32; i < len && i < 1200; i++) { if (i == 0) hb.Append(" | "); hb.Append(blob[i].ToString("x2")); }
                        Line($"PROBE     blob @{b}: {(long)blob:x} length {len}: {hb}");
                    }
            }
        }
    }

    public static IEnumerator Run(string mode)
    {
        if (mode == "probe") { yield return new WaitForSeconds(2f); Probe(); Line("=== result: probe"); yield break; }
        Line($"=== start ({ModInfo.NAME} {ModInfo.VERSION}, mode '{mode}')");
        yield return new WaitForSeconds(2f);
        // (0.10.0) mode 'axes': the throwing axes only (minutes shorter than the whole run)
        if (mode == "player")
        {
            IEnumerator only = AxePlayer();
            while (only.MoveNext()) yield return only.Current;
            Line($"=== result: {_ok} ok, {_bad} failed");
            yield break;
        }
        if (mode == "recipes")
        {
            IEnumerator only = RecipesStep();
            while (only.MoveNext()) yield return only.Current;
            Line($"=== result: {_ok} ok, {_bad} failed");
            yield break;
        }
        if (mode == "axes")
        {
            IEnumerator only = Axes();
            while (only.MoveNext()) yield return only.Current;
            Line($"=== result: {_ok} ok, {_bad} failed");
            yield break;
        }
        DumpCopies();
        foreach (int chest in new[] { 1809631067, -2102875089, 750788905 })
            if (Game.TryPrefab(chest, out Entity ce)) Line($"for scale, {Game.PrefabName(chest)}: {Copies.Stats(ce)}");

        // ---- the copies
        foreach (Copy c in Copies.All)
            Check(c.Ok, $"copy {c.Name} = {c.Guid.GuidHash} from {Game.PrefabName(c.SourceGuid)}{(c.Problem != null ? ": " + c.Problem : "")} ({c.Announced})");
        foreach (string note in Catalog.SequenceNotes) Line("note: " + note);

        // ---- (0.8.0) the set: every weapon is a sword with its equip effect, a little less power and more health,
        // and our items are the LAST items of the game's list in the order of their GUIDs (no game item's number moves)
        ItemKeys.Ensure();
        Line("item list: " + ItemKeys.Last);
        // (0.10.0) the checks of this block are those of «Меч и щит» itself; the throwing axes have their own (Axes)
        var byGuid = new List<Catalog.Weapon>(Catalog.Weapons);
        byGuid.Sort((x, y) => x.Guid.CompareTo(y.Guid));
        int swords = Catalog.Weapons.Count(w => w.Pack == Pack.BuiltInId);
        Check(swords == 9, $"{swords} weapons of «Меч и щит»: {string.Join(", ", Catalog.Weapons.Where(w => w.Pack == Pack.BuiltInId).Select(w => w.Key))}");
        for (int i = 0; i < byGuid.Count; i++)
        {
            Catalog.Weapon w = byGuid[i];
            if (w.Pack != Pack.BuiltInId) continue;
            Copy it = Catalog.ItemOf(w), eq = Copies.Get(w.EquipBuff);
            if (it == null || !it.Ok || eq == null || !eq.Ok) { Check(false, $"{w.Key}: the weapon and its equip effect are made"); continue; }
            bool buffOk = Raw.TryReadInt(it.Entity, "EquippableData", 0, out int buffGuid) && buffGuid == eq.Guid.GuidHash;
            bool sword = Raw.TryReadInt(it.Entity, "EquippableData", 8, out int kind) && kind == 2;
            bool numbered = ItemKeys.TryNumber(w.Guid, out int number, out int back, out int count);
            bool last = numbered && back == w.Guid && number == count - byGuid.Count + i && count > 1000;
            float gamePower = Stat(it.Source, 0, out _), power = Stat(it.Entity, 0, out _), health = Stat(it.Entity, 4, out int healthKind);
            bool stats = gamePower > 1f && Math.Abs(power - gamePower * 0.9f) < 0.01f && health >= 20f && healthKind == 3;
            bool legendary = Raw.Find(it.Entity, "LegendaryItemGeneratorTemplate").Name != null;
            Check(buffOk && sword && last && stats && legendary == (w.Key[0] == 'A' || w.Key[0] == 'U'),
                $"{w.Key} «{w.Name}» ({w.Guid}) from {Game.PrefabName(it.SourceGuid)}: equip effect {Game.PrefabName(buffGuid)}, kind {kind}, item number {number} of {count}; "
                + $"power {F(gamePower)} -> {F(power)}, max health +{F(health)}; {(legendary ? "rolls its properties like the game's ancestral weapons" : "no rolled properties")}; stats: {Copies.Stats(it.Entity)}");
        }

        Copy equip = Copies.Get(Catalog.EquipBuffName), copperEquip = Copies.Get(Catalog.CopperEquipBuffName), uniqueEquip = Copies.Get("SS_EquipBuff_SwordShield_Unique");
        if (equip == null || !equip.Ok || copperEquip == null || !copperEquip.Ok || uniqueEquip == null || !uniqueEquip.Ok) { Line("the equip effects were not made, nothing more to test"); Line($"=== result: {_ok} ok, {_bad + 1} failed"); yield break; }
        Dictionary<int, int> bySlot = EquipSlots(equip.Entity), cSlots = EquipSlots(copperEquip.Entity), uSlots = EquipSlots(uniqueEquip.Entity);
        Line("equip effect slots (iron and up): " + string.Join(", ", Describe(bySlot)));
        Line("equip effect slots (copper): " + string.Join(", ", Describe(cSlots)));
        Line("equip effect slots (unique): " + string.Join(", ", Describe(uSlots)));
        Check(bySlot.Count == 3 && Is(bySlot, 0, Catalog.PrimaryGroupName) && Is(bySlot, 1, Catalog.ParryGroupName) && Is(bySlot, 4, Catalog.BashGroupName), "equip effect: LMB, Q, E are ours and nothing else");
        Check(Is(cSlots, 0, Catalog.PrimaryGroupName) && Is(cSlots, 1, Catalog.ParryGroupName) && !cSlots.Values.Any(g => Copies.Get(Catalog.BashGroupName).Guid.GuidHash == g), "copper equip effect: LMB and Q are ours, no shield strike");
        Check(uSlots.Count == 3 && Is(uSlots, 0, Catalog.PrimaryGroupName) && Is(uSlots, 1, "SS_ParryU_Group") && Is(uSlots, 4, "SS_BashU_Group"), "unique equip effect: LMB, its own parry and its own shield strike");

        foreach (string g in new[] { Catalog.PrimaryGroupName, Catalog.ParryGroupName, Catalog.BashGroupName, "SS_ParryU_Group", "SS_BashU_Group" })
        {
            List<string> names = StartList(Copies.Get(g).Entity, out bool allOurs);
            Check(allOurs, $"{g} starts {string.Join(", ", names)}");
        }
        foreach (Move m in Catalog.Moves)
        {
            Copy cast = Copies.Get(m.Cast);
            Raw.TryReadFloat(cast.Entity, "AbilityCastTimeData", 0, out float ct);
            Raw.TryReadFloat(cast.Entity, "AbilityCastTimeData", 4, out float pt);
            Raw.TryReadFloat(cast.Entity, "AbilityCooldownData", 4, out float cd);
            List<string> spawns = Spawns(cast.Entity);
            Check(Math.Abs(ct - m.CastTime) < 1e-4 && Math.Abs(pt - m.PostTime) < 1e-4, $"{m.Title}: {m.Cast} cast {F(ct)} post {F(pt)} cooldown {F(cd)}; spawns {string.Join(", ", spawns)}");
        }
        Copy barrierCopy = Copies.Get(Catalog.BarrierName), parryCopy = Copies.Get(Catalog.ParryBuffName);
        Copy parryU = Copies.Get("SS_ParryU_Buff"), healU = Copies.Get("SS_ParryU_Heal"), guardU = Copies.Get("SS_BashU_Guard"), hitU = Copies.Get("SS_BashU_Hit");
        Raw.TryReadFloat(barrierCopy.Entity, "LifeTime", 0, out float bl);
        Raw.TryReadFloat(barrierCopy.Entity, "IncreaseAbsorbCapByMaxHealth", 0, out float bm);
        Raw.TryReadFloat(parryCopy.Entity, "LifeTime", 0, out float pl);
        Raw.TryReadFloat(parryU.Entity, "LifeTime", 0, out float plu);
        Check(Math.Abs(bl - Catalog.BarrierSeconds) < 1e-4 && Math.Abs(bm - Catalog.BarrierOfMaxHealth) < 1e-4, $"barrier prefab: {F(bl)} s, max-health part {F(bm)}");
        Check(Math.Abs(pl - 1f) < 1e-4 && Math.Abs(plu - 1f) < 1e-4, $"parry prefabs: window {F(pl)} s, the unique one's {F(plu)} s (his «окно парирования 1 секунду»)");
        // (0.8.0) the unique one's two bonuses, as data
        Line("parry stops: " + Stops(parryCopy.Entity) + "; unique parry stops: " + Stops(parryU.Entity) + "; dash guard stops: " + Stops(guardU.Entity));
        Line("unique parry listeners: " + Listeners(parryU.Entity) + "; effects: " + Applies(parryU.Entity));
        Line("game block listeners: " + Listeners(parryCopy.Entity) + "; effects: " + Applies(parryCopy.Entity));
        Check(Stops(guardU.Entity) == "Projectile", "the dash guard stops projectiles and nothing else");
        Check(Applies(parryU.Entity).Contains("Owner<-SS_ParryU_Heal") && !Applies(parryCopy.Entity).Contains("SS_ParryU_Heal"), "the unique parry gives its owner the heal for a stopped projectile; the plain parry does not");
        Raw.TryReadFloat(healU.Entity, "HealOnGameplayEvent", 4, out float healShare);
        Check(Math.Abs(healShare - 0.05f) < 1e-4, $"the heal: {F(healShare * 100)}% of max health");
        Check(Applies(hitU.Entity).Contains("Blood_Vampire_Buff_Leech"), "the unique shield strike's hit: " + Applies(hitU.Entity));
        if (Game.TryPrefab(Catalog.ShieldBashHit, out Entity gameHit)) Check(!Applies(gameHit).Contains("Leech"), "the game's own hit is untouched: " + Applies(gameHit));
        // (0.1.2) moving: the parry slows a little for a moment, its window leaves the legs alone; the strike's dash is quick
        Copy parryCast = Copies.Get(Catalog.ParryCastName), bashCast = Copies.Get(Catalog.BashCastName);
        string Mm(Entity e) { var v = new float[4]; for (int i = 0; i < 4; i++) Raw.TryReadFloat(e, "ModifyMovementDuringCastData", i * 4, out v[i]); return string.Join(" / ", v.Select(F)); }
        bool Same(Entity e, float[] want) { for (int i = 0; i < 4; i++) { Raw.TryReadFloat(e, "ModifyMovementDuringCastData", i * 4, out float v); if (Math.Abs(v - want[i]) > 1e-4) return false; } return true; }
        bool parrySlow = Raw.Find(parryCopy.Entity, "ModifyMovementSpeedBuff").Name != null || Raw.Find(parryU.Entity, "ModifyMovementSpeedBuff").Name != null || Raw.Find(guardU.Entity, "ModifyMovementSpeedBuff").Name != null;
        Check(Same(parryCast.Entity, Catalog.ParryMovement) && !parrySlow, $"parry moving: cast speed x / in / for / out = {Mm(parryCast.Entity)}; the block effects {(parrySlow ? "STILL slow" : "have no slow")}");
        Raw.TryReadFloat(bashCast.Entity, "MoveDuringCastData", 0, out float dashFor);
        Raw.TryReadFloat(bashCast.Entity, "MoveDuringCastData", 4, out float dashLen);
        Raw.TryReadInt(bashCast.Entity, "MoveDuringCastData", 0x18, out int dashCurve);
        Check(Same(bashCast.Entity, Catalog.BashMovement) && Math.Abs(dashFor - Catalog.BashDashSeconds) < 1e-4 && dashCurve == Catalog.BashDashCurve && dashLen > 1f,
            $"shield strike dash: {F(dashLen)} m over {F(dashFor)} s on curve {dashCurve:X8}; cast speed x / in / for / out = {Mm(bashCast.Entity)}");

        // ---- on a character
        Entity character = FindPlayer(out Entity user);
        if (character == Entity.Null) { Line("no player character in this world: the tests on a character are skipped"); Line($"=== result: {_ok} ok, {_bad} failed"); yield break; }
        Line($"test character {character.Index}:{character.Version}, user {user.Index}:{user.Version}");
        yield return new WaitForSeconds(1f);
        Dictionary<int, int> before = SlotGroups(character);
        Line("slots before: " + string.Join(", ", Describe(before)));

        foreach ((Copy buff, string q, string e, string what) in new[] { (equip, Catalog.ParryGroupName, Catalog.BashGroupName, "iron and up"), (copperEquip, Catalog.ParryGroupName, null, "copper"), (uniqueEquip, "SS_ParryU_Group", "SS_BashU_Group", "unique") })
        {
            Apply(character, user, buff.Guid);
            yield return new WaitForSeconds(1.5f);
            Dictionary<int, int> on = SlotGroups(character);
            Check(Is(on, 0, Catalog.PrimaryGroupName) && Is(on, 1, q) && (e == null ? !Is(on, 4, Catalog.BashGroupName) && !Is(on, 4, "SS_BashU_Group") : Is(on, 4, e)), $"the equip effect ({what}) puts its moves on the bar: " + string.Join(", ", Describe(on)));
            Remove(character, buff.Guid);
            yield return new WaitForSeconds(1.5f);
            Dictionary<int, int> off = SlotGroups(character);
            Check(!Is(off, 0, Catalog.PrimaryGroupName) && !Is(off, 1, q), $"taken off ({what}): our moves leave the bar");
        }

        // the barrier
        Raw.TryReadFloat(character, "Health", 0, out float maxHealth);
        Raw.TryReadFloat(character, "UnitStats", 4, out float spellPower);
        Apply(character, user, barrierCopy.Guid);
        yield return new WaitForSeconds(0.5f);
        Entity barrier = Find(character, barrierCopy.Guid.GuidHash);
        if (barrier == Entity.Null) Check(false, "the barrier is on the character");
        else
        {
            Raw.TryReadFloat(barrier, "AbsorbBuff", 4, out float cap);
            Check(cap >= maxHealth * Catalog.BarrierOfMaxHealth * 0.9f, $"the barrier's cap {F(cap)} includes the max-health part (max health {F(maxHealth)}, spell power {F(spellPower)})");
            float t0 = Time.realtimeSinceStartup;
            while (Find(character, barrierCopy.Guid.GuidHash) != Entity.Null && Time.realtimeSinceStartup - t0 < 8f) yield return null;
            float lasted = Time.realtimeSinceStartup - t0 + 0.5f;
            Check(Math.Abs(lasted - Catalog.BarrierSeconds) < 0.6f, $"the barrier lasted about {F(lasted)} s");
        }

        // the parry windows
        foreach (Copy block in new[] { parryCopy, parryU })
        {
            Apply(character, user, block.Guid);
            float p0 = Time.realtimeSinceStartup;
            yield return null;
            bool seen = Find(character, block.Guid.GuidHash) != Entity.Null;
            while (Find(character, block.Guid.GuidHash) != Entity.Null && Time.realtimeSinceStartup - p0 < 5f) yield return null;
            float window = Time.realtimeSinceStartup - p0;
            Check(seen && Math.Abs(window - 1f) < 0.25f, $"{block.Name} {(seen ? "appeared" : "did NOT appear")} on the character and lasted {F(window)} s");
        }

        // the heal itself, on the character at half health
        Raw.TryWriteFloat(character, "Health", 0x10, maxHealth * 0.5f);
        yield return null;
        Raw.TryReadFloat(character, "Health", 0x10, out float h0);
        Apply(character, user, healU.Guid);
        yield return new WaitForSeconds(0.6f);
        Raw.TryReadFloat(character, "Health", 0x10, out float h1);
        Check(Math.Abs((h1 - h0) - maxHealth * 0.05f) < Math.Max(2f, maxHealth * 0.01f), $"the heal on the character: {F(h0)} -> {F(h1)} of {F(maxHealth)} (+{F(h1 - h0)}, 5% = {F(maxHealth * 0.05f)})");
        Raw.TryWriteFloat(character, "Health", 0x10, maxHealth);

        // ---- the rolled weapons in a bag
        if (Tools.TryInventory(character, out Entity bag))
        {
            foreach (string key in new[] { "A06", "A08", "U08", "T05", "AXA06", "AXA08", "AXU08", "AX05" })
            {
                Catalog.Weapon w = Catalog.WeaponByKey(key);
                AddItemResponse added = default;
                string threw = null;
                try { added = Server.Manager.TryAddInventoryItem(bag, new PrefabGUID(w.Guid), 1); } catch (Exception ex) { threw = ex.Message; }
                yield return new WaitForSeconds(2.5f);
                Entity inst = Entity.Null;
                foreach (Tools.Slot sl in Tools.Slots(bag)) if (sl.Item == w.Guid) inst = sl.Instance;
                string mods = inst == Entity.Null ? "no item entity" : Mods(inst);
                bool rolled = mods.Contains("stat mods 0") == false && mods.StartsWith("stat mods");
                if (key == "U08" && inst != Entity.Null)
                {
                    Check(mods.Contains("ability mods A 1 (SS_SpellMod_ParryHeal)") && mods.Contains("ability mods B 1 (SS_SpellMod_BashGuard)"), "U08: the game gave it our two properties, one for Q and one for E");
                    Line("U08: the item in the bag " + SameTemplate(inst, Catalog.ItemOf(w).Entity));
                    // an item given before 0.9.0: an infusion for Q, nothing for E; the server puts ours back
                    string fresh = ModBytes(inst);
                    Spoil(inst);
                    string spoiled = Mods(inst);
                    int rewritten = ItemMods.Ensure();
                    if (ModBytes(inst) != fresh) Line($"U08: the game's roll {fresh.Substring(0, 32)} / {fresh.Substring(130, 32)}; ours {ModBytes(inst).Substring(0, 32)} / {ModBytes(inst).Substring(130, 32)}");
                    Check(rewritten == 1 && ModBytes(inst) == fresh && ItemMods.Ensure() == 0, $"U08: an item holding other properties ({spoiled}) gets ours back, byte for byte what the game rolls; {ItemMods.Last}");
                }
                if (key == "AXU08" && inst != Entity.Null)
                    Check(mods.Contains("ability mods A 1 (TA_SpellMod_BarbHeat)") && mods.Contains("ability mods B 1 (TA_SpellMod_RipTrail)"), "AXU08: the game gave it our two properties, one for Q and one for E");
                bool rolls = key.StartsWith("AXA") || key.StartsWith("AXU") || (!key.StartsWith("AX") && (key[0] == 'A' || key[0] == 'U'));
                Check(threw == null && inst != Entity.Null && rolled == rolls, $"{key} into the bag: {(threw ?? added.Result.ToString())}; {mods}; own stats: {(inst != Entity.Null ? Copies.Stats(inst) : "-")}");
            }
        }
        else Line("the test character has no bag: giving weapons is skipped");

        // ---- (0.8.0) the two bonuses in a fight between two creatures
        IEnumerator fight = Fight(user);
        while (fight.MoveNext()) yield return fight.Current;

        IEnumerator axes = Axes();
        while (axes.MoveNext()) yield return axes.Current;
        IEnumerator recipes = RecipesStep();
        while (recipes.MoveNext()) yield return recipes.Current;
        Line($"=== result: {_ok} ok, {_bad} failed");
    }

    static float Stat(Entity item, byte stat, out int kind)
    {
        kind = -1;
        Raw.Comp s = Raw.Find(item, "ModifyUnitStatBuff_DOTS");
        for (int i = 0; s.Data != null && i < s.Length; i++)
        {
            byte* e = s.Data + (long)i * s.Size;
            if (e[4] == stat) { kind = e[5]; return *(float*)(e + 8); }
        }
        return 0f;
    }

    static string Stops(Entity buff)
    {
        Raw.Comp c = Raw.Find(buff, "CreateGameplayEventsOnHitConsume");
        var parts = new List<string>();
        for (int i = 0; c.Data != null && i < c.Length; i++) parts.Add(((SpellFilterEnum)(*(int*)(c.Data + (long)i * c.Size + 0xc))).ToString());
        return parts.Count == 0 ? "nothing" : string.Join("+", parts);
    }

    static string Listeners(Entity e)
    {
        Raw.Comp c = Raw.Find(e, "GameplayEventListeners");
        var parts = new List<string>();
        for (int i = 0; c.Data != null && i < c.Length; i++)
        {
            byte* at = c.Data + (long)i * c.Size;
            parts.Add($"[map {*(int*)at}, {(GameplayEventTypeEnum)(*(int*)(at + 0x10))} #{*(int*)(at + 4)}, event {*(int*)(at + 0x18):X8}]");
        }
        return string.Join(" ", parts);
    }

    static string Applies(Entity e)
    {
        Raw.Comp c = Raw.Find(e, "ApplyBuffOnGameplayEvent");
        var parts = new List<string>();
        for (int i = 0; c.Data != null && i < c.Length; i++)
        {
            byte* at = c.Data + (long)i * c.Size;
            var buffs = new List<string>();
            for (int o = 0x18; o <= 0x24; o += 4) if (*(int*)(at + o) != 0) buffs.Add(Game.PrefabName(*(int*)(at + o)));
            parts.Add($"{(ApplyBuffTarget)(*(int*)at)}<-{string.Join("+", buffs)}");
        }
        return parts.Count == 0 ? "none" : string.Join("; ", parts);
    }

    /// <summary>The rolled properties of a legendary item instance (LegendaryItemSpellModSetComponent: three sets of 0x48 bytes, ids from @4, count @0x44).</summary>
    /// <summary>The two ability sets of a legendary item without their SyncId, as hex.</summary>
    static string ModBytes(Entity item)
    {
        Raw.Comp c = Raw.Find(item, "LegendaryItemSpellModSetComponent");
        if (c.Data == null || c.Size < 0xd8) return "?";
        var sb = new System.Text.StringBuilder();
        for (int s = 1; s < 3; s++) for (int b = 4; b < 0x45; b++) sb.Append(c.Data[s * 0x48 + b].ToString("x2"));
        return sb.ToString();
    }

    static void Spoil(Entity item)
    {
        Raw.Comp c = Raw.Find(item, "LegendaryItemSpellModSetComponent", true);
        if (c.Data == null || c.Size < 0xd8) return;
        *(int*)(c.Data + 0x48 + 4) = -1020791769; *(float*)(c.Data + 0x48 + 8) = 0.4f;
        c.Data[0x90 + 0x44] = 0; *(int*)(c.Data + 0x90 + 4) = 0;
    }

    static string SameTemplate(Entity inst, Entity prefab)
    {
        Raw.Comp ti = Raw.Find(inst, "LegendaryItemGeneratorTemplate"), tp = Raw.Find(prefab, "LegendaryItemGeneratorTemplate");
        if (ti.Name == null) return "has no roll template of its own";
        bool same = ti.Data != null && tp.Data != null;
        for (int i = 0; same && i < 24; i++) same = ti.Data[i] == tp.Data[i];
        return same ? "points at the same roll pools as our prefab" : "points at OTHER roll pools than our prefab";
    }

    static string Mods(Entity item)
    {
        Raw.Comp c = Raw.Find(item, "LegendaryItemSpellModSetComponent");
        if (c.Name == null) return "no rolled properties (a plain weapon)";
        if (c.Data == null || c.Size < 0xd8) return "rolled properties of an unknown size";
        var parts = new List<string>();
        string[] what = { "stat mods", "ability mods A", "ability mods B" };
        for (int s = 0; s < 3; s++)
        {
            byte* set = c.Data + s * 0x48;
            int n = set[0x44];
            var names = new List<string>();
            for (int i = 0; i < n && i < 8; i++)
            {
                int id = *(int*)(set + 4 + i * 8);
                Catalog.SpellModDef ours = null;
                foreach (Catalog.SpellModDef m in Catalog.SpellMods) if (m.Guid == id) ours = m;
                names.Add(ours != null ? ours.Name : Game.PrefabName(id));
            }
            parts.Add($"{what[s]} {n}{(n > 0 ? " (" + string.Join(", ", names) + ")" : "")}");
        }
        return string.Join("; ", parts);
    }

    // ------------------------------------------------------------------ the fight

    static readonly float3 Site = new float3(-900f, 5f, -1707f);   // open, flat ground (SpellForge's test site)

    static float Health(Entity e) => Raw.TryReadFloat(e, "Health", 0x10, out float v) ? v : -1f;
    static void Heal(Entity e) { if (Raw.TryReadFloat(e, "Health", 0, out float max)) Raw.TryWriteFloat(e, "Health", 0x10, max); }

    static string Buffs(Entity entity)
    {
        Raw.Comp c = Raw.Find(entity, "BuffBuffer");
        var names = new List<string>();
        for (int i = 0; c.Data != null && i < c.Length; i++) names.Add(Game.PrefabName(*(int*)(c.Data + (long)i * c.Size + 8)));
        return string.Join(", ", names);
    }

    static Entity SpawnUnit(int guid, float3 at)
    {
        Entity unit = Server.Manager.InstantiateEntityImmediate(Entity.Null, new PrefabGUID(guid));
        if (!Tools.Exists(unit)) return Entity.Null;
        if (EM.HasComponent<Unity.Transforms.Translation>(unit)) EM.SetComponentData(unit, new Unity.Transforms.Translation { Value = at });
        if (EM.HasComponent<LastTranslation>(unit)) EM.SetComponentData(unit, new LastTranslation { Value = at });
        Tools.Wake(unit);
        return unit;
    }

    static void Cast(Entity caster, Entity user, int userIndex, int group, float3 aim)
    {
        var ev = new CastAbilityServerDebugEvent { AbilityGroup = new PrefabGUID(group), Who = EM.GetComponentData<NetworkId>(caster) };
        Il2CppSystem.Nullable_Unboxed<float3> a = default;
        byte* raw = (byte*)&a;
        raw[0] = 1;
        *(float3*)(raw + sizeof(Il2CppSystem.Nullable_Unboxed<float3>) - sizeof(float3)) = aim;
        ev.AimPosition = a;
        var from = new FromCharacter { Character = caster, User = user };
        Game.World.GetExistingSystemManaged<DebugEventsSystem>().CastAbilityServerDebugEvent(userIndex, ref ev, ref from);
    }

    static int Consumed(Entity holder)
    {
        int n = 0;
        foreach (Entity e in Tools.Query(Il2CppType.Of<EntityHitConsumedEvent>()))
            if (Raw.TryReadInt(e, "EntityHitConsumedEvent", 0, out int index) && index == holder.Index) n++;
        return n;
    }

    /// <summary>
    /// A bandit thug (the holder of our effects) and a militia longbowman fight each other at SpellForge's test site;
    /// both are kept alive. Stage by stage the holder is given one of our effects again and again and the frames are
    /// counted in which the game reports a stopped hit and in which the heal is on the holder; then the holder strikes
    /// the archer with the shield strikes.
    /// </summary>
    static IEnumerator Fight(Entity user)
    {
        const int Thug = -301730941, Longbow = 203103783;
        Entity holder = SpawnUnit(Thug, Site), archer = SpawnUnit(Longbow, Site + new float3(9f, 0f, 0f));
        if (holder == Entity.Null || archer == Entity.Null) { Check(false, "the two creatures of the fight are made"); yield break; }
        float t = 0f;
        while (t < 8f) { Tools.Wake(holder); Tools.Wake(archer); t += Time.deltaTime; yield return null; }
        Line($"fight: holder {Tools.NameOf(holder)} {F(Health(holder))} hp [{Buffs(holder)}], archer {Tools.NameOf(archer)} {F(Health(archer))} hp [{Buffs(archer)}], {F(math.distance(Tools.Position(holder), Tools.Position(archer)))} m apart");

        int healGuid = Copies.Get("SS_ParryU_Heal").Guid.GuidHash;
        // the stages begin when the fight has begun (one run of four the two needed 20 s to notice each other, and
        // the first stages saw no shot at all): the archer's second cast, 45 s at most
        {
            int seen = 0, lastCount = -1; float waited = 0f;
            while (seen < 2 && waited < 45f)
            {
                if (!Tools.Exists(holder) || !Tools.Exists(archer)) break;
                Tools.Wake(holder); Tools.Wake(archer);
                if (Raw.TryReadInt(archer, "AbilityBar_Shared", 0x28, out int c)) { if (lastCount >= 0 && c != lastCount) seen++; lastCount = c; }
                if (Raw.TryReadFloat(holder, "Health", 0, out float m) && Health(holder) < m * 0.5f) Heal(holder);
                waited += Time.deltaTime;
                yield return null;
            }
            Line($"fight: the archer's second cast came {F(waited)} s after the 8 s of waking ({seen} casts seen)");
        }
        var stages = new (string Name, string Buff, bool Heals)[] { ("no effect", null, false), ("plain parry", Catalog.ParryBuffName, false), ("unique parry", "SS_ParryU_Buff", true), ("dash guard", "SS_BashU_Guard", false) };
        var seenLost = new Dictionary<string, float>();
        int again = 0;
        for (int si = 0; si < stages.Length; si++)
        {
            (string name, string buffName, bool heals) = stages[si];
            Copy buff = buffName != null ? Copies.Get(buffName) : null;
            int healFrames = 0, heals0 = 0, shots = 0, lastCasts = -1;
            // the stage starts clean: nothing of the stage before is left on the holder
            foreach (string old in new[] { Catalog.ParryBuffName, "SS_ParryU_Buff", "SS_BashU_Guard", "SS_ParryU_Heal" }) Remove(holder, Copies.Get(old).Guid);
            Heal(holder);
            yield return new WaitForSeconds(0.3f);
            float lost = 0f, lostGuarded = 0f, last = Health(holder), next = 0f, stage = 0f;
            bool healOn = false, guardedBefore = false;
            var abilities = new HashSet<string>();
            var through = new List<string>();
            float applied = -1f;
            int made0 = Reflect.Made, landed0 = Reflect.Landed, seen0 = Reflect.Seen;
            Reflect.Notes.Clear();
            while (stage < 14f)
            {
                if (!Tools.Exists(holder) || !Tools.Exists(archer)) break;
                Tools.Wake(holder); Tools.Wake(archer);
                if (buff != null && stage >= next && Find(holder, buff.Guid.GuidHash) == Entity.Null)
                {
                    try { Apply(holder, user, buff.Guid); } catch (Exception ex) { Line($"fight {name}: applying threw {ex.Message}"); }
                    next = stage;
                    applied = stage;
                }
                bool on = Find(holder, healGuid) != Entity.Null;
                if (on) healFrames++;
                if (on && !healOn) heals0++;
                healOn = on;
                float hp = Health(holder);
                // a hit "under the guard": the effect was at work on the holder in this frame and the one before, and the
                // loss is not a tick of the burning an arrow left that got through in the gap between two effects
                // (the effect counts from its second frame: in the frame it is made it does not stop anything yet, seen as
                // a 66 arrow landing on an effect of age 0 right after the lab put it on anew; a player's parry is one press)
                bool guarded = buff != null && Age(Find(holder, buff.Guid.GuidHash)) >= 0.05f;
                if (hp < last - 0.01f)
                {
                    lost += last - hp;
                    Raw.TryReadInt(archer, "AbilityBar_Shared", 0x58, out int abNow);
                    if (last - hp > 10f) Line($"fight, {name}: hit {F(last - hp)} at {stage:0.00} s; effect {(guarded ? "on" : "off")} (before: {(guardedBefore ? "on" : "off")}), applied {stage - applied:0.00} s ago, its age {(guarded ? F(Age(Find(holder, buff.Guid.GuidHash))) : "-")}; archer's ability {Game.PrefabName(abNow)}; holder [{Buffs(holder)}]");
                    if (guarded && guardedBefore && last - hp > 10f)   // the burning's ticks are 4.6
                    {
                        // where the archer stood against the holder's facing when the hit landed: the block of the game
                        // stops what comes from the front only (MaxAngleDiff 90)
                        float3 fwd = math.mul(EM.GetComponentData<Unity.Transforms.Rotation>(holder).Value, new float3(0f, 0f, 1f));
                        float3 to = Tools.Position(archer) - Tools.Position(holder);
                        fwd.y = 0f; to.y = 0f;
                        float angle = math.degrees(math.acos(math.clamp(math.dot(math.normalizesafe(fwd), math.normalizesafe(to)), -1f, 1f)));
                        through.Add($"{F(last - hp)} at {angle:0} deg, {F(math.length(to))} m");
                        if (angle < 85f) lostGuarded += last - hp;
                    }
                }
                guardedBefore = guarded;
                last = hp;
                if (Raw.TryReadInt(archer, "AbilityBar_Shared", 0x28, out int casts))
                {
                    if (lastCasts >= 0 && casts != lastCasts) { shots++; if (Raw.TryReadInt(archer, "AbilityBar_Shared", 0x58, out int ab)) abilities.Add(Game.PrefabName(ab)); }
                    lastCasts = casts;
                }
                // healed early: the thug has 119 health and an arrow takes 52 to 65; healed only under a half, it died in
                // the unguarded stage of one run (an arrow and a burn tick together), and every later stage saw no shot
                if (hp >= 0f && Raw.TryReadFloat(holder, "Health", 0, out float max) && hp < max * 0.8f) { Heal(holder); last = Health(holder); }
                if (Health(archer) >= 0f && Raw.TryReadFloat(archer, "Health", 0, out float amax) && Health(archer) < amax * 0.5f) Heal(archer);
                stage += Time.deltaTime;
                yield return null;
            }
            // a stage in which the archer never shot says nothing about our effects: seen once in a run, the holder had
            // gone "home" (Buff_Shared_Return_NoInvulernable, the game's leash) and the fight was over for 14 s. The
            // leash is taken off, the next shot is waited for and the stage is run again (twice at most).
            if (shots == 0 && Tools.Exists(holder) && Health(holder) <= 0f) { Check(false, $"fight, {name}: the holder is dead (the lab let it die), the rest of the fight is not run"); yield break; }
            if (shots == 0 && again < 2 && Tools.Exists(holder) && Tools.Exists(archer))
            {
                again++;
                Line($"fight, {name}: the archer did not shoot in this stage; holder [{Buffs(holder)}], archer [{Buffs(archer)}], {F(math.distance(Tools.Position(holder), Tools.Position(archer)))} m apart; the stage is run again");
                int count0 = -1; float w = 0f; bool shot = false;
                while (!shot && w < 30f && Tools.Exists(holder) && Tools.Exists(archer))
                {
                    Tools.Wake(holder); Tools.Wake(archer);
                    RemoveNamed(holder, "Buff_Shared_Return");
                    if (Raw.TryReadInt(archer, "AbilityBar_Shared", 0x28, out int c)) { if (count0 >= 0 && c != count0) shot = true; count0 = c; }
                    w += Time.deltaTime;
                    yield return null;
                }
                si--;
                continue;
            }
            seenLost[name] = lost;
            // the projectiles sent back in this stage (their flights end a few frames later)
            float tail = 0f;
            while (tail < 2.5f) { Tools.Wake(holder); Tools.Wake(archer); tail += Time.deltaTime; yield return null; }
            int made = Reflect.Made - made0, landed = Reflect.Landed - landed0;
            for (int i = 0; i < Reflect.Notes.Count && i < 10; i++) Line($"fight, {name}: {Reflect.Notes[i]}");
            if (buff == null) Check(made == 0, $"fight, {name}: nothing is sent back without an effect ({Reflect.Seen - seen0} stopped hits seen, {made} sent back)");
            else Check(made > 0 && landed > 0, $"fight, {name}: stopped projectiles are sent back and hit the archer ({Reflect.Seen - seen0} stopped hits seen, {made} sent back, {landed} hit the archer)");
            Line($"fight, {name}: the archer started {shots} casts ({string.Join(", ", abilities)}); the holder lost {F(lost)} health, {F(lostGuarded)} of it from the front with the effect on (hits with the effect on: {(through.Count > 0 ? string.Join("; ", through) : "none")}); heal seen {heals0} times ({healFrames} frames); holder [{Buffs(holder)}]");
            if (buff == null) Check(shots >= 2 && lost > 10f, $"fight, {name}: the archer's shots hurt the holder ({shots} casts, the holder lost {F(lost)})");
            else if (heals) Check(shots >= 2 && lostGuarded < 0.01f && heals0 > 0, $"fight, {name}: no shot from the front gets through the effect and each stop heals ({shots} casts; lost {F(lostGuarded)} from the front with the effect on, {F(lost)} in all against {F(seenLost["no effect"])} unguarded; {heals0} heals)");
            else Check(shots >= 2 && lostGuarded < 0.01f && heals0 == 0, $"fight, {name}: no shot from the front gets through the effect, no heal ({shots} casts; lost {F(lostGuarded)} from the front with the effect on, {F(lost)} in all against {F(seenLost["no effect"])} unguarded; {heals0} heals)");
        }
        // the strike's hit, made for the holder as its cast would make it (in front of the holder, who faces the archer
        // it fights): the game's own hit as a control, then the unique one's
        foreach ((int hit, bool leech, string what) in new[] { (Catalog.ShieldBashHit, false, "the game's hit"), (Copies.Get("SS_BashU_Hit").Guid.GuidHash, true, "SS_BashU_Hit") })
        {
            bool gotLeech = false, gotSnare = false;
            int tries = 0;
            for (; tries < 4 && !gotSnare; tries++)
            {
                if (!Tools.Exists(holder) || !Tools.Exists(archer)) break;
                Heal(holder); Heal(archer);
                foreach (string old in new[] { "SS_BashU_Guard" }) Remove(holder, Copies.Get(old).Guid);
                float3 hp = Tools.Position(holder), ap = Tools.Position(archer);
                if (math.distance(hp, ap) > 2f)
                {
                    float3 near = ap - math.normalizesafe(ap - hp) * 1.5f;
                    EM.SetComponentData(holder, new Unity.Transforms.Translation { Value = near });
                    EM.SetComponentData(holder, new LastTranslation { Value = near });
                    float w = 0f;
                    while (w < 2f) { Tools.Wake(holder); Tools.Wake(archer); w += Time.deltaTime; yield return null; }
                }
                float apart = math.distance(Tools.Position(holder), Tools.Position(archer));
                Entity made = Entity.Null;
                try { made = Server.Manager.InstantiateEntityImmediate(holder, new PrefabGUID(hit)); } catch (Exception ex) { Line($"hit {what}: making it threw {ex.Message}"); }
                float sec = 0f;
                while (sec < 1.5f)
                {
                    if (!Tools.Exists(archer)) break;
                    string ab = Buffs(archer);
                    gotLeech |= ab.Contains("Blood_Vampire_Buff_Leech");
                    gotSnare |= ab.Contains("Buff_General_FadingSnare");
                    Tools.Wake(holder); Tools.Wake(archer);
                    sec += Time.deltaTime;
                    yield return null;
                }
                Line($"hit {what}, try {tries + 1}: {F(apart)} m apart, made {made.Index}:{made.Version}; the archer [{(Tools.Exists(archer) ? Buffs(archer) : "gone")}], health {(Tools.Exists(archer) ? F(Health(archer)) : "-")}, the holder {(Tools.Exists(holder) ? F(Health(holder)) : "gone")}");
                // the effects of this try are taken off the archer before the next
                float c = 0f;
                // (0.10.3) the two go on fighting while the test waits: the archer is kept alive too (a run of
                // 2026-12-13 ended this check after two tries with one of them gone)
                while (c < 6f) { Tools.Wake(holder); Tools.Wake(archer); if (Tools.Exists(holder) && Health(holder) < 60f) Heal(holder); if (Tools.Exists(archer) && Health(archer) < 60f) Heal(archer); c += Time.deltaTime; yield return null; }
            }
            Check(gotSnare && gotLeech == leech, $"hit, {what} ({tries} tries{(!Tools.Exists(holder) ? ", the holder is GONE" : "")}{(!Tools.Exists(archer) ? ", the archer is GONE" : "")}): the archer {(gotSnare ? "was hit (snare)" : "was NOT hit")}, {(gotLeech ? "got leech" : "no leech")}");
        }
        if (Tools.Exists(holder)) DestroyUtility.Destroy(EM, holder, DestroyDebugReason.None, "", 0);
        if (Tools.Exists(archer)) DestroyUtility.Destroy(EM, archer, DestroyDebugReason.None, "", 0);
        yield return new WaitForSeconds(1f);

        // the casts themselves, by a creature that stands alone (one in a fight loses an order given during its attack)
        Entity lone = SpawnUnit(Thug, Site + new float3(40f, 0f, 0f));
        float lw = 0f;
        while (lw < 7f) { Tools.Wake(lone); lw += Time.deltaTime; yield return null; }
        foreach ((string group, bool unique) in new[] { (Catalog.BashGroupName, false), ("SS_BashU_Group", true) })
        {
            bool guard = false, barrier = false, started = false;
            int tries = 0;
            for (; tries < 3 && !barrier; tries++)
            {
                if (!Tools.Exists(lone)) break;
                Raw.TryReadInt(lone, "AbilityBar_Shared", 0x28, out int casts0);
                try { Cast(lone, lone, 0, Copies.Get(group).Guid.GuidHash, Tools.Position(lone) + new float3(3f, 0f, 0f)); } catch (Exception ex) { Line($"cast {group}: threw {ex.Message}"); }
                float sec = 0f;
                while (sec < 2.5f)
                {
                    if (!Tools.Exists(lone)) break;
                    string hb = Buffs(lone);
                    guard |= hb.Contains("SS_BashU_Guard");
                    barrier |= hb.Contains(Catalog.BarrierName);
                    started |= Raw.TryReadInt(lone, "AbilityBar_Shared", 0x28, out int now) && now != casts0;
                    Tools.Wake(lone);
                    sec += Time.deltaTime;
                    yield return null;
                }
                float c = 0f;
                while (c < 9.5f) { Tools.Wake(lone); c += Time.deltaTime; yield return null; }   // the strike's cooldown
            }
            Check(started && barrier && guard == unique, $"cast, {group} ({tries} tries): the cast {(started ? "started" : "did NOT start")}; the caster got {(barrier ? "the barrier" : "NO barrier")}, {(guard ? "the dash guard" : "no dash guard")}");
        }
        if (Tools.Exists(lone)) DestroyUtility.Destroy(EM, lone, DestroyDebugReason.None, "", 0);
    }

    /// <summary>Seconds a buff has lived (Age.Value), -1 when it has none.</summary>
    static float Age(Entity buff) => buff != Entity.Null && EM.HasComponent<Age>(buff) ? EM.GetComponentData<Age>(buff).Value : -1f;

    static Dictionary<int, int> EquipSlots(Entity equip)
    {
        Raw.Comp slots = Raw.Find(equip, "ReplaceAbilityOnSlotBuff");
        var bySlot = new Dictionary<int, int>();
        for (int i = 0; slots.Data != null && i < slots.Length; i++) bySlot[*(int*)(slots.Data + (long)i * slots.Size + 4)] = *(int*)(slots.Data + (long)i * slots.Size + 0xc);
        return bySlot;
    }

    static List<string> StartList(Entity group, out bool allOurs)
    {
        Raw.Comp start = Raw.Find(group, "AbilityGroupStartAbilitiesBuffer");
        var names = new List<string>();
        allOurs = start.Data != null && start.Length > 0;
        for (int i = 0; start.Data != null && i < start.Length; i++)
        {
            int guid = *(int*)(start.Data + (long)i * start.Size);
            names.Add(Game.PrefabName(guid));
            allOurs &= Copies.IsOurs(guid);
        }
        return names;
    }

    static List<string> Spawns(Entity cast)
    {
        Raw.Comp spawn = Raw.Find(cast, "AbilitySpawnPrefabOnCast");
        var spawns = new List<string>();
        for (int i = 0; spawn.Data != null && i < spawn.Length; i++) spawns.Add(Game.PrefabName(*(int*)(spawn.Data + (long)i * spawn.Size)) + "@" + spawn.Data[(long)i * spawn.Size + 4]);
        return spawns;
    }

    static bool Is(Dictionary<int, int> slots, int slot, string copy)
        => slots.TryGetValue(slot, out int guid) && Copies.Get(copy) is Copy c && c.Ok && c.Guid.GuidHash == guid;

    static IEnumerable<string> Describe(Dictionary<int, int> slots)
    {
        var keys = new List<int>(slots.Keys);
        keys.Sort();
        foreach (int k in keys) yield return $"{k}={Game.PrefabName(slots[k])}";
    }

    /// <summary>Slot -> group on it now: AbilityGroupSlotBuffer (GroupSlotEntity @8) -> AbilityGroupSlot (GroupGuid @0, SlotId @0x28).</summary>
    static Dictionary<int, int> SlotGroups(Entity character)
    {
        var map = new Dictionary<int, int>();
        Raw.Comp b = Raw.Find(character, "AbilityGroupSlotBuffer");
        for (int i = 0; b.Data != null && i < b.Length; i++)
        {
            Entity slot = *(Entity*)(b.Data + (long)i * b.Size + 8);
            if (!Tools.Exists(slot)) continue;
            if (!Raw.TryReadInt(slot, "AbilityGroupSlot", 0, out int group)) continue;
            int id = Raw.TryReadInt(slot, "AbilityGroupSlot", 0x28, out int s) ? s : i;
            map[id] = group;
        }
        return map;
    }

    static Entity Find(Entity character, int guid)
    {
        Raw.Comp b = Raw.Find(character, "BuffBuffer");
        for (int i = 0; b.Data != null && i < b.Length; i++)
        {
            byte* e = b.Data + (long)i * b.Size;
            if (*(int*)(e + 8) == guid && Tools.Exists(*(Entity*)e)) return *(Entity*)e;
        }
        return Entity.Null;
    }

    static void Apply(Entity character, Entity user, PrefabGUID buff)
    {
        var debug = Game.World.GetExistingSystemManaged<DebugEventsSystem>();
        debug.ApplyBuff(new FromCharacter { Character = character, User = user }, new ApplyBuffDebugEvent { BuffPrefabGUID = buff });
    }

    /// <summary>Takes off every effect whose prefab name starts with the text.</summary>
    static void RemoveNamed(Entity character, string start)
    {
        Raw.Comp b = Raw.Find(character, "BuffBuffer");
        var found = new List<Entity>();
        for (int i = 0; b.Data != null && i < b.Length; i++)
        {
            byte* e = b.Data + (long)i * b.Size;
            if (Tools.Exists(*(Entity*)e) && Game.PrefabName(*(int*)(e + 8)).StartsWith(start, StringComparison.Ordinal)) found.Add(*(Entity*)e);
        }
        foreach (Entity e in found) DestroyUtility.Destroy(EM, e, DestroyDebugReason.TryRemoveBuff, "", 0);
    }

    static void Remove(Entity character, PrefabGUID buff)
    {
        Entity e = Find(character, buff.GuidHash);
        if (e != Entity.Null) DestroyUtility.Destroy(EM, e, DestroyDebugReason.TryRemoveBuff, "", 0);
    }

    static Entity FindPlayer(out Entity user)
    {
        user = Entity.Null;
        List<Entity> found = Tools.Query(Il2CppType.Of<PlayerCharacter>());
        if (found.Count == 0) return Entity.Null;
        Entity character = found[0];
        Raw.Comp pc = Raw.Find(character, "PlayerCharacter");
        if (pc.Data != null && pc.Size >= 0x68) user = *(Entity*)(pc.Data + 0x60);
        Line("woke the test character: " + Tools.Wake(character));
        return character;
    }
}
