using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Il2CppInterop.Runtime;
using ProjectM;
using ProjectM.Shared;
using Stunlock.Core;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;

namespace SwordShield;

/// <summary>
/// (0.10.0) The throwing axes in the lab (SWORDSHIELD_SELFTEST=axes for these checks alone): the copies and their
/// numbers; a thrown axe of ours wounds a creature and comes back (the flight is where and as long as asked, harms
/// nobody, missed gives nothing, caught gives the catch effect and its power); the cast itself throws our axe
/// straight ahead.
/// </summary>
internal static unsafe partial class SelfTest
{
    const float PerStack = 0.08f, BuffSeconds = 6f, FlySeconds = 1.5f;
    const int MaxStacks = 5;
    const int CatchSequence = 557703449;    // (0.11.1) what the game plays when a healing orb is picked up (AB_General_HealingOrb_Object_AutoPickup); 0.10.4 had the Blood Rite trigger 1136165824: it shook his screen

    const string AxePack = "throwingaxes";
    const int GameThrow = -1660992845;      // AB_CastleMan_AxeThrow_Throw
    const int FadingSnare = 0x4c123979;     // Buff_General_FadingSnare

    static float F4(Entity e, string component, int offset) => Raw.TryReadFloat(e, component, offset, out float v) ? v : float.NaN;
    static bool Near(float a, float b, float by = 0.001f) => Math.Abs(a - b) <= by;
    static bool Has(Entity e, string component) => Raw.Find(e, component).Name != null;
    static int I4(Entity e, string component, int offset) => Raw.TryReadInt(e, component, offset, out int v) ? v : -1;
    static int B1(Entity e, string component, int offset) { Raw.Comp c = Raw.Find(e, component); return c.Data != null && offset < c.Size ? c.Data[offset] : -1; }
    /// <summary>Where a lobbed throw is to land (TargetAoE.EndPosition @0x14), set before the game sets the throw up.</summary>
    static void LandAt(Entity fly, float3 point) { Raw.Comp c = Raw.Find(fly, "TargetAoE", true); if (c.Data != null && c.Size >= 0x20) *(float3*)(c.Data + 0x14) = point; }

    static bool FlashRight(Entity flash, Entity thrower) => FlashIs(flash, thrower, CatchSequence);

    static bool FlashIs(Entity flash, Entity thrower, int sequence)
    {
        Raw.Comp sc = Raw.Find(flash, "SpawnSequenceForEntity");
        return sc.Data != null && *(int*)sc.Data == sequence && *(Entity*)(sc.Data + 4) == thrower && Near(*(float*)(sc.Data + 0x20), 1f);
    }

    static string FlashParts(Entity flash)
    {
        string s = "";
        foreach (Raw.Comp c in Raw.Components(flash)) s += $" {c.Name}{(c.Name == "LifeTime" || c.Name == "Age" ? "=" + F(*(float*)c.Data) : "")}";
        return s;
    }

    static IEnumerator Axes()
    {
        Line("--- throwing axes");
        Catalog.Weapon[] axes = Catalog.Weapons.Where(w => w.Pack == AxePack).ToArray();
        Check(axes.Length == 11, $"{axes.Length} throwing axes: {string.Join(", ", axes.Select(w => w.Key))}");
        Copy group = Copies.Get("TA_Primary_Group"), fly = Copies.Get("TA_Return_Throw"), buff = Copies.Get("TA_Catch_Buff");
        if (group == null || !group.Ok || fly == null || !fly.Ok || buff == null || !buff.Ok) { Check(false, "the primary group, the return throw and the catch effect are made"); yield break; }

        // ---- the items: the game's axes with our equip effect and nothing else changed
        foreach (Catalog.Weapon w in axes)
        {
            Copy it = Catalog.ItemOf(w), eq = Copies.Get(w.EquipBuff);
            if (it == null || !it.Ok || eq == null || !eq.Ok) { Check(false, $"{w.Key}: the weapon and its equip effect are made"); continue; }
            bool buffOk = Raw.TryReadInt(it.Entity, "EquippableData", 0, out int buffGuid) && buffGuid == eq.Guid.GuidHash;
            Raw.TryReadInt(it.Entity, "EquippableData", 8, out int kind);
            Raw.TryReadInt(it.Source, "EquippableData", 8, out int gameKind);
            Raw.TryReadInt(it.Source, "EquippableData", 0, out int gameBuff);
            string stats = Copies.Stats(it.Entity), gameStats = Copies.Stats(it.Source);
            Check(buffOk && kind == gameKind && stats == gameStats && Copies.Get(w.Guid) == it,
                $"{w.Key} «{w.Name}» ({w.Guid}) from {Game.PrefabName(it.SourceGuid)}: equip effect {Game.PrefabName(buffGuid)} (the game's: {Game.PrefabName(gameBuff)}), kind {kind} (the game's {gameKind}); stats: {stats}");
        }

        // ---- the equip effects: our throw on slot 0, every other slot as the game's axes have it
        // (0.11.0) Q is «Зазубренный бросок» from copper on, E is «Вырывание» from iron on; bone axes have the throw alone
        foreach (string name in new[] { "TA_EquipBuff_ThrowingAxes_Bone", "TA_EquipBuff_ThrowingAxes_Q", "TA_EquipBuff_ThrowingAxes" })
        {
            Copy eq = Copies.Get(name);
            if (eq == null || !eq.Ok) { Check(false, $"{name} is made"); continue; }
            Dictionary<int, int> ours = EquipSlots(eq.Entity), game = EquipSlots(eq.Source);
            bool q = name != "TA_EquipBuff_ThrowingAxes_Bone", e = name == "TA_EquipBuff_ThrowingAxes";
            bool others = ours.Count == game.Count && game.All(kv => kv.Key == 0 || (q && kv.Key == 1) || (e && kv.Key == 4) || ours.TryGetValue(kv.Key, out int g) && g == kv.Value)
                && (!q || Is(ours, 1, "TA_Barb_Group")) && (!e || Is(ours, 4, "TA_Rip_Group")) && (q || !ours.ContainsKey(1) || ours[1] == game[1]);
            Check(Is(ours, 0, "TA_Primary_Group") && others && game.ContainsKey(0), $"{name}: slots {string.Join(", ", Describe(ours))} (the game's: {string.Join(", ", Describe(game))})");
        }

        // ---- the throw on LMB: three casts, each throws its own axe
        List<string> starts = StartList(group.Entity, out bool allOurs);
        Check(allOurs && starts.Count == 3, $"TA_Primary_Group starts {string.Join(", ", starts)}");
        float[] factors = { 0.7f, 0.7f, 0.85f };   // (0.10.2) stronger and rarer: 0.25 s + 0.6 s a throw (was 0.4 / 0.4 / 0.5 at 0.25 + 0.25)
        for (int i = 0; i < 3; i++)
        {
            Copy cast = Copies.Get("TA_Primary_Cast0" + (i + 1)), proj = Copies.Get("TA_Axe_Projectile0" + (i + 1));
            if (cast == null || !cast.Ok || proj == null || !proj.Ok) { Check(false, $"cast {i + 1} and its axe are made"); continue; }
            List<string> spawns = Spawns(cast.Entity);
            Check(spawns.Count == 1 && spawns[0] == proj.Name + "@0" && Near(F4(cast.Entity, "AbilityCastTimeData", 0), F4(cast.Source, "AbilityCastTimeData", 0)) && Near(F4(cast.Entity, "AbilityCastTimeData", 4), 0.6f), $"{cast.Name} spawns {string.Join(", ", spawns)} (the game's cast: {string.Join(", ", Spawns(cast.Source))}); cast {F(F4(cast.Entity, "AbilityCastTimeData", 0))} s + {F(F4(cast.Entity, "AbilityCastTimeData", 4))} s (the game's {F(F4(cast.Source, "AbilityCastTimeData", 0))} + {F(F4(cast.Source, "AbilityCastTimeData", 4))})");
            int snare = I4(proj.Entity, "ApplyBuffOnGameplayEvent", 0x18), gameSnare = I4(proj.Source, "ApplyBuffOnGameplayEvent", 0x18);
            bool numbers = Near(F4(proj.Entity, "Projectile", 0x18), 11f) && Near(F4(proj.Entity, "Projectile", 0x1c), 16f) && B1(proj.Entity, "Projectile", 0x28) == 0 && Near(F4(proj.Entity, "Projectile", 0x2c), 0.69f)
                && Near(F4(proj.Entity, "LifeTime", 0), 0.69f) && Near(F4(proj.Entity, "SpellMovement", 0x1c), 0f) && Near(F4(proj.Entity, "DealDamageOnGameplayEvent", 0x5c), factors[i]);
            Check(numbers && snare == 0 && gameSnare == FadingSnare,
                $"{proj.Name}: range {F(F4(proj.Entity, "Projectile", 0x18))} m, speed {F(F4(proj.Entity, "Projectile", 0x1c))}, to the cursor {B1(proj.Entity, "Projectile", 0x28)} (the game's {B1(proj.Source, "Projectile", 0x28)}), flies {F(F4(proj.Entity, "Projectile", 0x2c))} s (lifetime {F(F4(proj.Entity, "LifeTime", 0))}), side arc {F(F4(proj.Entity, "SpellMovement", 0x1c))} m (the game's {F(F4(proj.Source, "SpellMovement", 0x1c))}), "
                + $"damage factor {F(F4(proj.Entity, "DealDamageOnGameplayEvent", 0x5c))} (the game's {F(F4(proj.Source, "DealDamageOnGameplayEvent", 0x5c))}); first effect entry {Game.PrefabName(snare)} (the game's {Game.PrefabName(gameSnare)})");
        }

        // ---- the flight back and the catch effect, as data
        {
            int snare = I4(fly.Entity, "ApplyBuffOnGameplayEvent", 0x18);
            bool quiet = I4(fly.Entity, "TargetAOESequence", 4) == 0 && I4(fly.Source, "TargetAOESequence", 4) != 0 && !Has(fly.Entity, "CreateGameplayEventsOnDestroy") && I4(fly.Entity, "TargetAOESequence", 0) == I4(fly.Source, "TargetAOESequence", 0);
            bool bare = !Has(fly.Entity, "CollisionCastOnDestroy") && !Has(fly.Entity, "GetTranslationOnSpawn") && !Has(fly.Entity, "OffsetTranslationOnSpawn") && Has(fly.Source, "CollisionCastOnDestroy");
            Check(bare && snare == 0 && Near(F4(fly.Entity, "TargetAoE", 0x28), FlySeconds) && Near(F4(fly.Entity, "TargetAoE", 0x2c), FlySeconds) && quiet && Near(F4(fly.Entity, "TargetAoE", 0x38), 5f) && Near(F4(fly.Entity, "DealDamageOnGameplayEvent", 0x5c), 0f),
                $"TA_Return_Throw: flies {F(F4(fly.Entity, "TargetAoE", 0x28))} s (the game's {F(F4(fly.Source, "TargetAoE", 0x28))}), arc {F(F4(fly.Entity, "TargetAoE", 0x38))} m (the game's {F(F4(fly.Source, "TargetAoE", 0x38))}), range {F(F4(fly.Entity, "TargetAoE", 0x24))}..{F(F4(fly.Entity, "TargetAoE", 0x20))} m, "
                + $"damage factor {F(F4(fly.Entity, "DealDamageOnGameplayEvent", 0x5c))}, effect {Game.PrefabName(snare)}, {(bare ? "no collision check on landing, no place of its own on spawn" : "STILL has a collision check or a spawn place")}; {(quiet ? "no landing effect (impact sequence 0, no events on landing), the flying axe itself is the game's" : "STILL has a landing effect")}");
            string stats = Copies.Stats(buff.Entity);
            Check(stats == "PhysicalPower Multiply 1.08 per stack 0.08" && B1(buff.Entity, "Buff", 0x12) == MaxStacks && Near(F4(buff.Entity, "LifeTime", 0), BuffSeconds) && !Has(buff.Entity, "ModifyMovementSpeedBuff"),
                $"TA_Catch_Buff: {stats}, up to {B1(buff.Entity, "Buff", 0x12)} stacks, for {F(F4(buff.Entity, "LifeTime", 0))} s (the game's Frenzy: {Copies.Stats(buff.Source)}, {F(F4(buff.Source, "LifeTime", 0))} s{(Has(buff.Source, "ModifyMovementSpeedBuff") ? ", faster movement" : "")})");
            Check(Returns.RuleCount == 5, $"{Returns.RuleCount} projectiles come back after a hit");
            {
                string texts = ""; int n = 0; bool full = true;
                foreach (Catalog.GroupText b in Catalog.Buffs) { n++; full &= b.Group.StartsWith("TA_") && !string.IsNullOrWhiteSpace(b.Name) && !string.IsNullOrWhiteSpace(b.Description) && !b.Description.Contains("{"); texts += $" {b.Group}: «{b.Name}» - «{b.Description}»"; }
                int seq = 0; foreach (var kv in Catalog.Returning) seq = kv.Value.CatchSequence;
                Check(n == 2 && full && seq == CatchSequence, $"the weapon file names the catch effect for the effect bar ({n}):{texts}; the catch is marked by sequence {seq}");
            }
        }
        foreach (string note in Catalog.SequenceNotes) Line("note: " + note);

        // ---- an axe into a bag
        Entity character = FindPlayer(out _);
        if (character != Entity.Null && Tools.TryInventory(character, out Entity bag))
        {
            Catalog.Weapon w = Catalog.WeaponByKey("ax8");
            AddItemResponse added = default;
            string threw = null;
            try { added = Server.Manager.TryAddInventoryItem(bag, new PrefabGUID(w.Guid), 1); } catch (Exception ex) { threw = ex.Message; }
            yield return new WaitForSeconds(1.5f);
            Entity inst = Entity.Null;
            foreach (Tools.Slot sl in Tools.Slots(bag)) if (sl.Item == w.Guid) inst = sl.Instance;
            Check(w.Key == "AX08" && threw == null && inst != Entity.Null, $"`.ss give ax8` = {w.Key} «{w.Name}» into the bag: {(threw ?? added.Result.ToString())}; own stats: {(inst != Entity.Null ? Copies.Stats(inst) : "-")}");
        }
        else Line("no test character with a bag: giving an axe is skipped");

        IEnumerator flights = AxeFlights();
        while (flights.MoveNext()) yield return flights.Current;
        IEnumerator cast1 = AxeCast();
        while (cast1.MoveNext()) yield return cast1.Current;
        IEnumerator barb = AxeBarb();
        while (barb.MoveNext()) yield return barb.Current;
        IEnumerator rip = AxeRipCast();
        while (rip.MoveNext()) yield return rip.Current;
        IEnumerator unique = AxeUnique();
        while (unique.MoveNext()) yield return unique.Current;
    }

    static Entity _thrown; static float _turned, _apart, _near;
    static bool Living(Entity e) => Tools.Exists(e) && Health(e) > 0.5f && !EM.HasComponent<Dead>(e);
    static Entity _fresh;
    /// <summary>A new thug for the lab when the old one is dead or gone (a dead one still exists for a while, and axes fly through it).</summary>
    static IEnumerator FreshThug(Entity thrower, Entity old)
    {
        Line($"lab: the thug is {(Tools.Exists(old) ? $"dead ({F(Health(old))} hp)" : "gone")}: a new one is made");
        if (Tools.Exists(old)) DestroyUtility.Destroy(EM, old, DestroyDebugReason.None, "", 0);
        _fresh = SpawnUnit(-301730941, Tools.Position(thrower) + new float3(5f, 0f, 0f));
        float w = 0f;
        while (w < 4f) { Tools.Wake(thrower); if (Tools.Exists(_fresh)) Tools.Wake(_fresh); w += Time.deltaTime; yield return null; }
    }
    static string Where(Entity thrower, Entity target) { float3 a = Tools.Position(thrower), b = Tools.Position(target); return $"the thug has {F(Health(target))} hp{(Tools.Exists(target) && EM.HasComponent<Dead>(target) ? ", DEAD" : "")}; thrower at {F(a.x)} {F(a.y)} {F(a.z)}, thug at {F(b.x)} {F(b.y)} {F(b.z)}, the axe came {F(_near)} m near it; notes: {string.Join(" | ", Returns.Notes)}"; }

    /// <summary>
    /// The target is put where the thrower looks, so many metres ahead; returns how far off the thrower looked before.
    /// An axe flies where its thrower looks (measured 0.11.0: 2 and 16 deg off - a hit, 39 deg and more - past the
    /// target; writing the thrower's Rotation in the frame of the throw changes nothing), and the longbowman runs
    /// from the thug between its shots: waiting for it to look at the thug gave no throw in 8 s at one lab site.
    /// </summary>
    static float PlaceAhead(Entity thrower, Entity target, float metres)
    {
        float3 me = Tools.Position(thrower), look = Tools.Position(target) - me; look.y = 0f;
        float3 ahead = math.mul(EM.GetComponentData<Rotation>(thrower).Value, new float3(0f, 0f, 1f)); ahead.y = 0f; ahead = math.normalizesafe(ahead, new float3(1f, 0f, 0f));
        float off = math.degrees(math.acos(math.clamp(math.dot(ahead, math.normalizesafe(look)), -1f, 1f)));
        float3 to = me + ahead * metres;
        EM.SetComponentData(target, new Translation { Value = to });
        EM.SetComponentData(target, new LastTranslation { Value = to });
        return off;
    }
    /// <summary>Our axe thrown at the moment its thrower looks at the target (an axe flies where the thrower looks; the longbowman runs from the thug between its shots).</summary>
    static IEnumerator FacingThrow(Entity thrower, Entity target, int projectile, Action keep)
    {
        _thrown = Entity.Null; _turned = 999f; _near = 99f;
        if (!Tools.Exists(thrower) || !Tools.Exists(target)) yield break;
        keep();
        PlaceAhead(thrower, target, 5f);
        yield return null;
        if (!Tools.Exists(thrower) || !Tools.Exists(target)) yield break;
        _turned = PlaceAhead(thrower, target, 5f);
        _apart = math.distance(Tools.Position(thrower), Tools.Position(target));
        _thrown = Throw(thrower, target, projectile);
    }

    static int AreasOf(int guid, int from) { int n = 0; for (int i = from; i < Returns.LabAreas.Count; i++) if (Returns.LabAreas[i].guid == guid) n++; return n; }

    /// <summary>
    /// (0.11.0) The unique axes. The barbed axe heats up: fire on the thug where it sticks, a blast of chaos where it
    /// leaves. Torn out: the blast, the heated-axe effect on the thrower, a trail of three areas on the path of the
    /// roll. The heated axe: the next throw that wounds spends the effect on one more blast. The axe of the unique
    /// «Вырывание», caught: the heated-axe effect.
    /// </summary>
    static IEnumerator AxeUnique()
    {
        Copy heat = Copies.Get("TA_Heat_Area"), blast = Copies.Get("TA_Blast_Area"), trailA = Copies.Get("TA_Trail_Area"), hotA = Copies.Get("TA_Hot_Area"), hot = Copies.Get("TA_Hot_Buff"),
             barbU = Copies.Get("TA_BarbU_Projectile"), markU = Copies.Get("TA_RipU_Mark"), eq = Copies.Get("TA_EquipBuff_ThrowingAxes_Unique"), ripCast = Copies.Get("TA_RipU_Cast");
        if (new[] { heat, blast, trailA, hotA, hot, barbU, markU, eq, ripCast }.Any(c => c == null || !c.Ok)) { Check(false, "the copies of the unique axes are made"); yield break; }
        Dictionary<int, int> slots = EquipSlots(eq.Entity);
        Check(Is(slots, 0, "TA_Primary_Group") && Is(slots, 1, "TA_BarbU_Group") && Is(slots, 4, "TA_RipU_Group"), $"TA_EquipBuff_ThrowingAxes_Unique: slots {string.Join(", ", Describe(slots))}");
        string areas = ""; bool right = true;
        foreach ((Copy a, float f) in new[] { (heat, 0.15f), (blast, 1f), (trailA, 0.35f), (hotA, 0.6f) })
        {
            right &= Near(F4(a.Entity, "Script_BranchOnRandomGameplayEventData", 0), 1f) && B1(a.Entity, "Script_BranchOnRandomGameplayEventData", 4) == 0 && B1(a.Source, "Script_BranchOnRandomGameplayEventData", 4) == 1;
            right &= Near(F4(a.Entity, "DealDamageOnGameplayEvent", 0x5c), f) && !Has(a.Entity, "GetTranslationOnSpawn") && Has(a.Source, "GetTranslationOnSpawn") && ApplyBuffOf(a.Entity, 0) == ApplyBuffOf(a.Source, 0) && ApplyBuffOf(a.Entity, 0) != 0;
            areas += $" {a.Name} x{F(F4(a.Entity, "DealDamageOnGameplayEvent", 0x5c))} puts {Game.PrefabName(ApplyBuffOf(a.Entity, 0))};";
        }
        List<int> spawns = SpawnsOf(ripCast.Entity);
        Check(right && spawns.Count == 1 && spawns.Contains(markU.Guid.GuidHash) && Near(F4(hot.Entity, "LifeTime", 0), 8f),
            $"the areas of the unique axes (the game's Chaos ignite blast: x{F(F4(blast.Source, "DealDamageOnGameplayEvent", 0x5c))}):{areas} no place of their own on spawn, the fire is certain (the game's: its chance is multiplied by the stacks of {Game.PrefabName(I4(blast.Source, "Script_BranchOnRandomGameplayEventData", 8))} on the target); TA_RipU_Cast makes {string.Join(", ", spawns.Select(Game.PrefabName))}; TA_Hot_Buff lasts {F(F4(hot.Entity, "LifeTime", 0))} s");

        const int Thug = -301730941, Longbow = 203103783;
        // the flat test site again (the creatures of the barb lab are gone by now)
        float3 site = Site;
        Entity thrower = SpawnUnit(Longbow, site), target = SpawnUnit(Thug, site + new float3(6f, 0f, 0f));
        if (thrower == Entity.Null || target == Entity.Null) { Check(false, "the two creatures of the unique lab are made"); yield break; }
        float t = 0f;
        while (t < 8f) { Tools.Wake(thrower); Tools.Wake(target); t += Time.deltaTime; yield return null; }
        int heatG = heat.Guid.GuidHash, blastG = blast.Guid.GuidHash, trailG = trailA.Guid.GuidHash, hotAG = hotA.Guid.GuidHash, hotG = hot.Guid.GuidHash, stuck = Copies.Get("TA_Stuck_Buff").Guid.GuidHash,
            catchBuff = Copies.Get("TA_Catch_Buff").Guid.GuidHash, axe = Copies.Get("TA_Axe_Projectile01").Guid.GuidHash;
        Returns.LabCasters.Add(thrower);

        void Keep()
        {
            Tools.Wake(thrower); Tools.Wake(target);
            RemoveNamed(thrower, "Buff_Shared_Return"); RemoveNamed(target, "Buff_Shared_Return");
            foreach (Entity e in new[] { thrower, target })
                if (Living(e) && Raw.TryReadFloat(e, "Health", 0, out float max) && Health(e) < max * 0.9f) Heal(e);
            if (Tools.Exists(_thrown) && Tools.Exists(target)) _near = math.min(_near, math.distance(Tools.Position(_thrown), Tools.Position(target) + new float3(0f, 1f, 0f)));
        }
        bool Burning() => Buffs(target).Contains("Ignite");

        foreach (string stage in new[] { "left alone", "torn out", "heated throw" })
        {
            bool done = false;
            for (int tries = 1; tries <= 5 && !done; tries++)
            {
                if (!Tools.Exists(thrower)) { Check(false, $"unique, {stage}: the thrower is gone"); yield break; }
                if (!Living(target)) { IEnumerator again = FreshThug(thrower, target); while (again.MoveNext()) yield return again.Current; target = _fresh; }
                RemoveNamed(target, "Chaos_Vampire_Buff_Ignite"); RemoveNamed(target, "Buff_General_Ignite");
                if (stage != "heated throw") Remove(thrower, new PrefabGUID(hotG));
                Remove(thrower, new PrefabGUID(catchBuff));
                float calm = 0f; while (calm < 0.5f) { Keep(); calm += Time.deltaTime; yield return null; }
                foreach (int g in new[] { heatG, blastG, trailG, hotAG }) Returns.LabWounds[g] = 0;
                int areas0 = Returns.LabAreas.Count, sticks0 = Returns.Sticks, back0 = Returns.CameBack, rips0 = Returns.Rips, trails0 = Returns.TrailsMade, given0 = Returns.HotGiven, used0 = Returns.HotUsed, seen0 = Returns.Seen, caught0 = Returns.Caught;
                Returns.Notes.Clear();
                if (stage == "left alone" || stage == "torn out")
                {
                    IEnumerator thr = FacingThrow(thrower, target, barbU.Guid.GuidHash, Keep);
                    while (thr.MoveNext()) yield return thr.Current;
                    float sec = 0f;
                    while (sec < 1.5f && Returns.Sticks == sticks0) { Keep(); sec += Time.deltaTime; yield return null; }
                    if (Returns.Sticks == sticks0) { Line($"unique, {stage} (try {tries}): thrown from {F(_apart)} m, {F(_turned)} deg off the thug: it wounded nobody ({Where(thrower, target)}); again"); continue; }
                    float held = 0f; bool burnt = false;
                    while (held < 1.2f) { Keep(); burnt |= Burning(); held += Time.deltaTime; yield return null; }
                    string what = $"unique, {stage} (try {tries}): the barbed axe sits in the thug: {AreasOf(heatG, areas0)} fire area made, it wounded {Returns.LabWounds[heatG]} time(s), the thug {(burnt ? "burns" : "does NOT burn")} ({Buffs(target)}); ";
                    if (stage == "left alone")
                    {
                        float wait = 0f;
                        while (wait < 8f && Returns.CameBack == back0) { Keep(); wait += Time.deltaTime; yield return null; }
                        float after = 0f; while (after < 0.8f) { Keep(); after += Time.deltaTime; yield return null; }
                        done = true;
                        Check(burnt && AreasOf(heatG, areas0) == 1 && Returns.CameBack == back0 + 1 && AreasOf(blastG, areas0) == 1 && Returns.LabWounds[blastG] >= 1 && Returns.HotGiven == given0 && AreasOf(trailG, areas0) == 0,
                            what + $"it left the thug {F(wait + 1.2f)} s after the hit: {AreasOf(blastG, areas0)} blast made, it wounded {Returns.LabWounds[blastG]} time(s); no heated axe, no trail");
                    }
                    else
                    {
                        float3 at = Tools.Position(thrower), ahead = math.mul(EM.GetComponentData<Rotation>(thrower).Value, new float3(0f, 0f, 1f));
                        Returns.Apply(thrower, markU.Guid.GuidHash);
                        float after = 0f; bool heated = false;
                        while (after < 1.2f) { Keep(); heated |= Find(thrower, hotG) != Entity.Null; after += Time.deltaTime; yield return null; }
                        done = true;
                        float far = 0f, off = 0f; int n = 0;
                        for (int i = areas0; i < Returns.LabAreas.Count; i++)
                            if (Returns.LabAreas[i].guid == trailG) { float3 d = Returns.LabAreas[i].at - at; d.y = 0f; far = math.max(far, math.length(d)); n++; if (math.length(d) > 0.5f) off = math.max(off, math.degrees(math.acos(math.clamp(math.dot(math.normalize(d), math.normalizesafe(ahead)), -1f, 1f)))); }
                        Check(burnt && Returns.Rips == rips0 + 1 && AreasOf(blastG, areas0) == 1 && Returns.LabWounds[blastG] >= 1 && heated && Returns.HotGiven == given0 + 1 && Returns.TrailsMade == trails0 + 1 && n == 3 && far > 2.4f && far < 5f,
                            what + $"torn out: {AreasOf(blastG, areas0)} blast made, it wounded {Returns.LabWounds[blastG]} time(s); the thrower {(heated ? "holds the heated axe" : "does NOT hold the heated axe")}; {Returns.TrailsMade - trails0} trail of {n} areas, up to {F(far)} m from where the thrower stood, {F(off)} deg off where it looked (a creature turns as it fights), they wounded {Returns.LabWounds[trailG]} time(s)");
                    }
                }
                else if (stage == "heated throw")
                {
                    if (Find(thrower, hotG) == Entity.Null) { Returns.Apply(thrower, hotG); float w = 0f; while (w < 0.4f) { Keep(); w += Time.deltaTime; yield return null; } }
                    bool had = Find(thrower, hotG) != Entity.Null;
                    Returns.LabLandAt = Tools.Position(thrower) + new float3(0f, 0f, 9f);
                    IEnumerator thr = FacingThrow(thrower, target, axe, Keep);
                    while (thr.MoveNext()) yield return thr.Current;
                    float sec = 0f; bool burnt = false;
                    while (sec < 1.5f) { Keep(); burnt |= Burning(); sec += Time.deltaTime; yield return null; }
                    if (Returns.Seen == seen0) { Line($"unique, {stage} (try {tries}): thrown from {F(_apart)} m, {F(_turned)} deg off the thug: it wounded nobody, the heated axe is {(Find(thrower, hotG) != Entity.Null ? "still held" : "GONE")} ({Where(thrower, target)}); again"); continue; }
                    done = true;
                    bool spent = Find(thrower, hotG) == Entity.Null;
                    Check(had && spent && Returns.HotUsed == used0 + 1 && AreasOf(hotAG, areas0) == 1 && Returns.LabWounds[hotAG] >= 1 && burnt,
                        $"unique, {stage} (try {tries}): the thrower held the heated axe, its throw wounded the thug: the effect is {(spent ? "spent" : "STILL held")}, {AreasOf(hotAG, areas0)} blast made, it wounded {Returns.LabWounds[hotAG]} time(s), the thug {(burnt ? "burns" : "does NOT burn")}");
                    int used1 = Returns.HotUsed, areas1 = Returns.LabAreas.Count, seen1 = Returns.Seen;
                    float fl = 0f; while (fl < 2.5f) { Keep(); fl += Time.deltaTime; yield return null; }
                    for (int again = 1; again <= 4 && Returns.Seen == seen1; again++)
                    {
                        IEnumerator thr2 = FacingThrow(thrower, target, axe, Keep);
                        while (thr2.MoveNext()) yield return thr2.Current;
                        float s2 = 0f; while (s2 < 1.5f) { Keep(); s2 += Time.deltaTime; yield return null; }
                    }
                    Check(Returns.Seen > seen1 && Returns.HotUsed == used1 && AreasOf(hotAG, areas1) == 0, $"unique: the next throw that wounds, with no heated axe held: {Returns.HotUsed - used1} effect spent, {AreasOf(hotAG, areas1)} blast");
                    float fl2 = 0f; while (fl2 < 2.5f) { Keep(); fl2 += Time.deltaTime; yield return null; }
                }
                foreach (string note in Returns.Notes) Line($"unique, {stage}, try {tries}: {note}");
            }
            if (!done) Check(false, $"unique, {stage}: no usable try in five");
        }
        Returns.LabLandAt = null;
        Returns.LabCasters.Clear();
        if (Tools.Exists(thrower)) DestroyUtility.Destroy(EM, thrower, DestroyDebugReason.None, "", 0);
        if (Tools.Exists(target)) DestroyUtility.Destroy(EM, target, DestroyDebugReason.None, "", 0);
        yield return new WaitForSeconds(1f);
    }

    static int ApplyBuffOf(Entity prefab, int entry) { Raw.Comp c = Raw.Find(prefab, "ApplyBuffOnGameplayEvent"); return c.Data != null && entry < c.Length && c.Size >= 0x1c ? *(int*)(c.Data + (long)entry * c.Size + 0x18) : 0; }
    static List<int> SpawnsOf(Entity cast) { var l = new List<int>(); Raw.Comp c = Raw.Find(cast, "AbilitySpawnPrefabOnCast"); for (int i = 0; c.Data != null && i < c.Length; i++) l.Add(*(int*)(c.Data + (long)i * c.Size)); return l; }

    /// <summary>(0.11.0) «Зазубренный бросок» and «Вырывание» as data.</summary>
    static void BarbData()
    {
        Copy cast = Copies.Get("TA_Barb_Cast"), proj = Copies.Get("TA_Barb_Projectile"), stuck = Copies.Get("TA_Stuck_Buff"), ripCast = Copies.Get("TA_Rip_Cast"), mark = Copies.Get("TA_Rip_Mark"), burst = Copies.Get("TA_Rip_Burst");
        if (new[] { cast, proj, stuck, ripCast, mark, burst }.Any(c => c == null || !c.Ok)) { Check(false, "the copies of «Зазубренный бросок» and «Вырывание» are made"); return; }
        List<int> throws = SpawnsOf(cast.Entity);
        Check(Near(F4(cast.Entity, "AbilityCastTimeData", 0), 0.45f) && Near(F4(cast.Entity, "AbilityCastTimeData", 4), 0.35f) && Near(F4(cast.Entity, "AbilityCooldownData", 4), 8f) && throws.Count == 1 && throws[0] == proj.Guid.GuidHash,
            $"TA_Barb_Cast: {F(F4(cast.Entity, "AbilityCastTimeData", 0))} s + {F(F4(cast.Entity, "AbilityCastTimeData", 4))} s, cooldown {F(F4(cast.Entity, "AbilityCooldownData", 4))} s, throws {string.Join(", ", throws.Select(Game.PrefabName))}");
        Check(ApplyBuffOf(proj.Entity, 0) == stuck.Guid.GuidHash && Near(F4(proj.Entity, "DealDamageOnGameplayEvent", 0x5c), 1.3f) && Near(F4(stuck.Entity, "LifeTime", 0), 5f) && Has(stuck.Entity, "CreateGameplayEventsOnTick")
              && Near(F4(proj.Entity, "ApplyBuffOnGameplayEvent", 0x10), 5f) && Near(F4(proj.Source, "ApplyBuffOnGameplayEvent", 0x10), 1.5f) && Near(F4(stuck.Entity, "DealDamageOnGameplayEvent", 0x5c), 0.25f),
            $"TA_Barb_Projectile: damage factor {F(F4(proj.Entity, "DealDamageOnGameplayEvent", 0x5c))}, puts {Game.PrefabName(ApplyBuffOf(proj.Entity, 0))} on what it hits (the game's X-Strike axe: {Game.PrefabName(ApplyBuffOf(proj.Source, 0))}); for {F(F4(proj.Entity, "ApplyBuffOnGameplayEvent", 0x10))} s (the game's entry: {F(F4(proj.Source, "ApplyBuffOnGameplayEvent", 0x10))} s); the bleed lasts {F(F4(stuck.Entity, "LifeTime", 0))} s, a tick's damage factor {F(F4(stuck.Entity, "DealDamageOnGameplayEvent", 0x5c))} (the castle guard's: {F(F4(stuck.Source, "DealDamageOnGameplayEvent", 0x5c))}) (the castle guard's: {F(F4(stuck.Source, "LifeTime", 0))} s)");
        List<int> spawns = SpawnsOf(ripCast.Entity), gameSpawns = SpawnsOf(ripCast.Source);
        Check(Near(F4(ripCast.Entity, "MoveDuringCastData", 4), -5f) && F4(ripCast.Source, "MoveDuringCastData", 4) > 0f && Near(F4(ripCast.Entity, "AbilityCooldownData", 4), 10f) && spawns.Contains(mark.Guid.GuidHash) && spawns.Count == 1 && gameSpawns.Count == 1,
            $"TA_Rip_Cast: moves the caster {F(F4(ripCast.Entity, "MoveDuringCastData", 4))} m (the game's Frenzy: {F(F4(ripCast.Source, "MoveDuringCastData", 4))} m), cooldown {F(F4(ripCast.Entity, "AbilityCooldownData", 4))} s, makes {string.Join(", ", spawns.Select(Game.PrefabName))} (the game's: {string.Join(", ", gameSpawns.Select(Game.PrefabName))})");
        Check(Near(F4(burst.Entity, "TargetAoE", 0x28), 0.1f) && Near(F4(burst.Entity, "DealDamageOnGameplayEvent", 0x5c), 1f) && ApplyBuffOf(burst.Entity, 0) == ApplyBuffOf(burst.Source, 0) && Has(burst.Entity, "CollisionCastOnDestroy") && Near(F4(mark.Entity, "LifeTime", 0), 0.4f),
            $"TA_Rip_Burst: lands in {F(F4(burst.Entity, "TargetAoE", 0x28))} s, damage factor {F(F4(burst.Entity, "DealDamageOnGameplayEvent", 0x5c))}, puts {Game.PrefabName(ApplyBuffOf(burst.Entity, 0))} on what it hits; TA_Rip_Mark lasts {F(F4(mark.Entity, "LifeTime", 0))} s ({Copies.Stats(mark.Entity)})");
    }

    /// <summary>
    /// (0.11.0) A militia longbowman's barbed axe in a bandit thug: left alone it bleeds the thug and comes back when
    /// the bleed is over; with the mark of «Вырывание» on the thrower it is torn out - bleed off, a burst on the
    /// thug, the catch effect on the thrower at once.
    /// </summary>
    static IEnumerator AxeBarb()
    {
        BarbData();
        const int Thug = -301730941, Longbow = 203103783;
        // The flat test site itself (the creatures of the flights lab are gone by now): 30 m north and south of it the
        // ground steps (heights 5, 2.2 and -1.25 were read there), and an axe flies level - past a creature on a lower step.
        float3 site = Site;
        Entity thrower = SpawnUnit(Longbow, site), target = SpawnUnit(Thug, site + new float3(6f, 0f, 0f));
        if (thrower == Entity.Null || target == Entity.Null) { Check(false, "the two creatures of the barb lab are made"); yield break; }
        float t = 0f;
        while (t < 8f) { Tools.Wake(thrower); Tools.Wake(target); t += Time.deltaTime; yield return null; }
        int barb = Copies.Get("TA_Barb_Projectile").Guid.GuidHash, stuck = Copies.Get("TA_Stuck_Buff").Guid.GuidHash, mark = Copies.Get("TA_Rip_Mark").Guid.GuidHash,
            burst = Copies.Get("TA_Rip_Burst").Guid.GuidHash, catchBuff = Copies.Get("TA_Catch_Buff").Guid.GuidHash;

        void Keep()
        {
            Tools.Wake(thrower); Tools.Wake(target);
            RemoveNamed(thrower, "Buff_Shared_Return"); RemoveNamed(target, "Buff_Shared_Return");
            foreach (Entity e in new[] { thrower, target })
                if (Living(e) && Raw.TryReadFloat(e, "Health", 0, out float max) && Health(e) < max * 0.9f) Heal(e);
        }

        foreach (string stage in new[] { "left alone", "torn out" })
        {
            bool done = false;
            for (int tries = 1; tries <= 5 && !done; tries++)
            {
                if (!Tools.Exists(thrower)) { Check(false, $"barb, {stage}: the thrower is gone"); yield break; }
                if (!Living(target)) { IEnumerator again = FreshThug(thrower, target); while (again.MoveNext()) yield return again.Current; target = _fresh; }
                Remove(thrower, new PrefabGUID(catchBuff));
                float3 tp = Tools.Position(target);
                if (math.distance(Tools.Position(thrower), tp) > 7f)
                {
                    float3 near = tp + new float3(-5f, 0f, 0f);
                    EM.SetComponentData(thrower, new Translation { Value = near });
                    EM.SetComponentData(thrower, new LastTranslation { Value = near });
                    float w = 0f; while (w < 0.5f) { Keep(); w += Time.deltaTime; yield return null; }
                }
                Returns.LabWounds[stuck] = 0; Returns.LabWounds[burst] = 0; Returns.LabWounds[barb] = 0;
                int sticks0 = Returns.Sticks, back0 = Returns.CameBack, rips0 = Returns.Rips, started0 = Returns.Started, flashes0 = Returns.Flashes;
                float apart = math.distance(Tools.Position(thrower), Tools.Position(target));
                Returns.Notes.Clear();
                // The axe flies where its thrower looks (measured 0.11.0: 2 deg off - a hit, 140-165 deg off - past the thug;
                // writing Rotation in the frame of the throw changes nothing), and the longbowman runs from the thug between
                // its shots: the throw waits for a moment when it looks at the thug.
                PlaceAhead(thrower, target, 5f);
                yield return null;
                float turned = PlaceAhead(thrower, target, 5f);
                apart = math.distance(Tools.Position(thrower), Tools.Position(target));
                Entity thrown = Throw(thrower, target, barb);
                float sec = 0f, lived = 0f, nearest = 99f;
                while (sec < 1.5f && Returns.Sticks == sticks0)
                {
                    Keep();
                    if (Tools.Exists(thrown)) { lived = sec; nearest = math.min(nearest, math.distance(Tools.Position(thrown), Tools.Position(target) + new float3(0f, 1f, 0f))); }
                    sec += Time.deltaTime; yield return null;
                }
                foreach (string note in Returns.Notes) Line($"barb, {stage}, try {tries}: {note}");
                if (Returns.Sticks == sticks0) { Line($"barb, {stage} (try {tries}): thrown from {F(apart)} m, it wounded nobody (the thug has {F(Health(target))} hp; the thrower looked {F(turned)} deg off the thug; {Returns.LabWounds[barb]} wound(s) by it; the axe {(thrown == Entity.Null ? "was NOT made" : $"lived {F(lived)} s and came {F(nearest)} m near the thug")}; on the thug: {Buffs(target)}); again"); continue; }
                float held = 0f; bool bled = false;
                while (held < 1.5f) { Keep(); bled |= Find(target, stuck) != Entity.Null; held += Time.deltaTime; yield return null; }
                string what = $"barb, {stage} (try {tries}): thrown from {F(apart)} m (the thrower looked {F(turned)} deg off the thug), the axe sits in the thug {F(sec)} s later, the bleed is {(bled ? "on it" : "NOT on it")}, {Returns.LabWounds[stuck]} bleed wound(s) in 1.5 s; ";
                if (stage == "left alone")
                {
                    float wait = 0f;
                    while (wait < 8f && Returns.CameBack == back0) { Keep(); wait += Time.deltaTime; yield return null; }
                    int ticks = Returns.LabWounds[stuck];
                    done = true;
                    Check(bled && ticks >= 4 && Returns.CameBack == back0 + 1 && Returns.Rips == rips0 && Returns.Started == started0 + 1 && Math.Abs(wait + 1.5f - 5f) < 1.2f && Returns.Stuckk == 0,
                        what + $"it bled the thug {ticks} times and left it {F(wait + 1.5f)} s after the hit (the bleed lasts 5 s): {Returns.Started - started0} flight back started, nothing torn out");
                    float fl = 0f; while (fl < 2.5f) { Keep(); fl += Time.deltaTime; yield return null; }
                }
                else
                {
                    Heal(target);
                    Returns.LabWounds[burst] = 0;
                    Returns.Apply(thrower, mark);
                    float after = 0f; bool snare = false, caughtNow = false; float caughtAt = -1f;
                    while (after < 1.5f)
                    {
                        Keep();
                        snare |= Buffs(target).Contains("Buff_General_FadingSnare");
                        if (!caughtNow && Find(thrower, catchBuff) != Entity.Null) { caughtNow = true; caughtAt = after; }
                        after += Time.deltaTime; yield return null;
                    }
                    done = true;
                    bool off = Find(target, stuck) == Entity.Null;
                    Check(bled && Returns.Rips == rips0 + 1 && Returns.CameBack == back0 && off && Returns.LabWounds[burst] >= 1 && snare && caughtNow && caughtAt < 0.5f
                          && Returns.LastBurstFactor > 1.5f && Returns.LastBurstFactor < 1.8f && Returns.Flashes == flashes0 + 1 && Returns.Started == started0 + 1 && Returns.Stuckk == 0,
                        what + $"torn out 1.5 s after the hit: the bleed is {(off ? "off" : "STILL on")}, the burst (damage factor {F(Returns.LastBurstFactor)}: 1 + what was left of the bleed) wounded {Returns.LabWounds[burst]} time(s), the thug {(snare ? "was slowed" : "was NOT slowed")}; the thrower has the catch effect {F(caughtAt)} s later, {Returns.Flashes - flashes0} flash, {Returns.Started - started0} flight shown");
                    float fl = 0f; while (fl < 2.5f) { Keep(); fl += Time.deltaTime; yield return null; }
                    Check(Returns.InFlight == 0, $"barb: the shown flight of a torn out axe is over ({Returns.InFlight} under way), no second catch effect: {(Find(thrower, catchBuff) != Entity.Null ? B1(Find(thrower, catchBuff), "Buff", 0x11) : 0)} stack(s)");
                }
            }
            if (!done) Check(false, $"barb, {stage}: no usable try in five");
        }
        if (Tools.Exists(thrower)) DestroyUtility.Destroy(EM, thrower, DestroyDebugReason.None, "", 0);
        if (Tools.Exists(target)) DestroyUtility.Destroy(EM, target, DestroyDebugReason.None, "", 0);
        yield return new WaitForSeconds(1f);
    }

    /// <summary>(0.11.0) A lone thug casts «Зазубренный бросок» and «Вырывание»: the right axe flies; «Вырывание» moves it backwards and marks it.</summary>
    static IEnumerator AxeRipCast()
    {
        const int Thug = -301730941;
        Entity lone = SpawnUnit(Thug, Site + new float3(-40f, 0f, 60f));
        if (lone == Entity.Null) { Check(false, "the lone caster of the rip lab is made"); yield break; }
        float lw = 0f;
        while (lw < 7f) { Tools.Wake(lone); lw += Time.deltaTime; yield return null; }
        int mark = Copies.Get("TA_Rip_Mark").Guid.GuidHash;
        foreach ((string groupName, string axeName, bool rip) in new[] { ("TA_Barb_Group", "TA_Barb_Projectile", false), ("TA_Rip_Group", "no axe", true) })
        {
            int group = Copies.Get(groupName).Guid.GuidHash, want = rip ? 0 : Copies.Get(axeName).Guid.GuidHash;
            bool ok = false;
            for (int tries = 1; tries <= 3 && !ok; tries++)
            {
                if (!Tools.Exists(lone)) break;
                float3 at = Tools.Position(lone), aim = at + new float3(8f, 0f, 0f);
                float3 facing = math.mul(EM.GetComponentData<Rotation>(lone).Value, new float3(0f, 0f, 1f));
                Raw.TryReadInt(lone, "AbilityBar_Shared", 0x28, out int casts0);
                try { Cast(lone, lone, 0, group, aim); } catch (Exception ex) { Line($"{groupName} cast: threw {ex.Message}"); }
                float sec = 0f, appeared = -1f, startedAt = -1f, most = 0f, walked = 0f; int count = 0; bool started = false, marked = false; var seen = new HashSet<Entity>();
                float3 p0 = at, f0 = facing, prev = at;
                float path = 0f, turnedBy = 0f; var track = new List<string>(); float nextMark = 0.1f;
                while (sec < 2.5f)
                {
                    Tools.Wake(lone);
                    if (!started && Raw.TryReadInt(lone, "AbilityBar_Shared", 0x28, out int now) && now != casts0)
                    {
                        started = true; startedAt = sec; p0 = Tools.Position(lone);
                        f0 = math.mul(EM.GetComponentData<Rotation>(lone).Value, new float3(0f, 0f, 1f));
                    }
                    float3 here = Tools.Position(lone);
                    if (!started) walked += math.distance(here, prev);
                    else
                    {
                        float3 d = here - p0; d.y = 0f; most = math.max(most, -math.dot(d, math.normalizesafe(f0)));
                        if (sec - startedAt <= 1f)
                        {
                            path += math.distance(here, prev);
                            float3 fn = math.mul(EM.GetComponentData<Rotation>(lone).Value, new float3(0f, 0f, 1f));
                            turnedBy = math.max(turnedBy, math.degrees(math.acos(math.clamp(math.dot(math.normalizesafe(fn), math.normalizesafe(f0)), -1f, 1f))));
                            if (sec - startedAt >= nextMark) { track.Add(F(math.length(d))); nextMark += 0.1f; }
                        }
                    }
                    prev = here;
                    marked |= Find(lone, mark) != Entity.Null;
                    foreach (Entity e in Tools.Query(Il2CppType.Of<Projectile>(), Il2CppType.Of<PrefabGUID>()))
                        if ((want == 0 || Tools.GuidOf(e) == want) && EM.HasComponent<EntityOwner>(e) && EM.GetComponentData<EntityOwner>(e).Owner == lone && seen.Add(e)) { count++; if (appeared < 0f) appeared = sec; }
                    sec += Time.deltaTime;
                    yield return null;
                }
                float3 moved = Tools.Position(lone) - p0; moved.y = 0f;
                float back = most;
                if (rip ? !started : count == 0) { Line($"{groupName} cast, try {tries}: the cast {(started ? "started" : "did NOT start")}, no {axeName} appeared; again"); continue; }
                ok = true;
                if (rip) Line($"{groupName} cast (try {tries}): metres from the start every 0.1 s: {string.Join(" ", track)}; path in the first second {F(path)} m; the caster turned by {F(turnedBy)} deg at most");
                Check(started && (rip ? count == 0 && marked && path > 3f && path < 6.5f : count == 1 && !marked && math.length(moved) < 1.5f),
                    $"{groupName} cast (try {tries}): {count} {axeName} thrown {F(appeared)} s after the order; the cast began {F(startedAt)} s after the order (the caster had walked {F(walked)} m by then); from there it moved {F(math.length(moved))} m, {F(back)} m backwards at most{(rip ? $"; the mark was {(marked ? "on it" : "NOT on it")}" : "")}");
                float c = 0f; while (c < 3f) { Tools.Wake(lone); c += Time.deltaTime; yield return null; }
            }
            if (!ok) Check(false, $"{groupName} cast: no {axeName} in three casts");
        }
        if (Tools.Exists(lone)) DestroyUtility.Destroy(EM, lone, DestroyDebugReason.None, "", 0);
    }

    /// <summary>Our axe made for the thrower as its cast would make it, flying at the target (Reflect.Send's way).</summary>
    static Entity Throw(Entity thrower, Entity target, int projectile)
    {
        float3 from = Tools.Position(thrower), to = Tools.Position(target);
        float3 flat = to - from; flat.y = 0f;
        if (math.lengthsq(flat) < 0.01f) return Entity.Null;
        float3 dir = math.normalize(flat);
        Entity made = Server.Manager.InstantiateEntityImmediate(thrower, new PrefabGUID(projectile));
        if (!Tools.Exists(made)) return Entity.Null;
        float3 start = from + dir * math.min(0.6f, math.length(flat) * 0.4f) + new float3(0f, 1f, 0f);
        EM.SetComponentData(made, new Translation { Value = start });
        if (EM.HasComponent<LastTranslation>(made)) EM.SetComponentData(made, new LastTranslation { Value = start });
        EM.SetComponentData(made, new Rotation { Value = quaternion.LookRotationSafe(dir, math.up()) });
        Projectile p = EM.GetComponentData<Projectile>(made);
        p.StartPosition = start;
        p.EndPosition = start + dir * (p.Range > 0.5f ? p.Range : 11f);
        p.TravelToMouseCursor = false;
        EM.SetComponentData(made, p);
        return made;
    }

    /// <summary>
    /// A militia longbowman throws (it mostly stands still) at a bandit thug that fights it. Three kinds of flight:
    /// landing far from the thrower (missed), landing on the wounded creature (harms nobody; the game's own throw is
    /// the control that does), landing on the thrower (caught: the effect and its power).
    /// </summary>
    static IEnumerator AxeFlights()
    {
        const int Thug = -301730941, Longbow = 203103783;
        float3 site = Site;
        Entity thrower = SpawnUnit(Longbow, site), target = SpawnUnit(Thug, site + new float3(6f, 0f, 0f));
        if (thrower == Entity.Null || target == Entity.Null) { Check(false, "the two creatures of the axe lab are made"); yield break; }
        float t = 0f;
        while (t < 8f) { Tools.Wake(thrower); Tools.Wake(target); t += Time.deltaTime; yield return null; }
        int axe = Copies.Get("TA_Axe_Projectile01").Guid.GuidHash, flyGuid = Copies.Get("TA_Return_Throw").Guid.GuidHash, buffGuid = Copies.Get("TA_Catch_Buff").Guid.GuidHash;
        Returns.LabWounds[axe] = 0; Returns.LabWounds[flyGuid] = 0; Returns.LabWounds[GameThrow] = 0;
        Line($"axe lab: thrower {Tools.NameOf(thrower)} {F(Health(thrower))} hp, target {Tools.NameOf(target)} {F(Health(target))} hp, {F(math.distance(Tools.Position(thrower), Tools.Position(target)))} m apart");

        void KeepAlive()
        {
            Tools.Wake(thrower); Tools.Wake(target);
            RemoveNamed(thrower, "Buff_Shared_Return"); RemoveNamed(target, "Buff_Shared_Return");
            foreach (Entity e in new[] { thrower, target })
                if (Tools.Exists(e) && Raw.TryReadFloat(e, "Health", 0, out float max) && Health(e) < max * 0.7f) Heal(e);
        }

        bool snared = false;
        foreach (string stage in new[] { "missed", "on the wounded creature", "caught" })
        {
            bool done = false;
            for (int tries = 1; tries <= 4 && !done; tries++)
            {
                if (!Tools.Exists(thrower) || !Tools.Exists(target)) { Check(false, $"axe, {stage}: a creature of the lab is gone"); yield break; }
                Remove(thrower, new PrefabGUID(buffGuid));
                // thrown only at a target within reach (the two wander while they fight): 8 m at most, waited for 12 s
                float w = 0f;
                while (w < 12f && (w < 0.5f || math.distance(Tools.Position(thrower), Tools.Position(target)) > 8f)) { KeepAlive(); w += Time.deltaTime; yield return null; }
                Returns.Notes.Clear();
                Returns.LabMin = 3f; Returns.LabMax = 4f; Returns.LabLandAt = null;
                float3 thrownFrom = Tools.Position(thrower);
                if (stage == "on the wounded creature") Returns.LabLandAt = Tools.Position(target);
                if (stage == "caught") Returns.LabLandAt = thrownFrom;
                int flashes0 = Returns.Flashes;
                int seen0 = Returns.Seen, started0 = Returns.Started, caught0 = Returns.Caught, missed0 = Returns.Missed, wounds0 = Returns.LabWounds[axe], flyWounds0 = Returns.LabWounds[flyGuid];
                float power0 = F4(thrower, "UnitStats", 0);
                Entity made = Throw(thrower, target, axe);
                if (made == Entity.Null) { Line($"axe, {stage}, try {tries}: the axe could not be made"); continue; }

                // the throw out, then the flight back
                Returns.Flight flight = null;
                float sec = 0f, top = float.MinValue, flew = 0f, power1 = float.NaN, buffSeenAt = -1f;
                float3 last = default;
                bool gotBuff = false;
                while (sec < 3.2f)
                {
                    KeepAlive();
                    // "caught" needs the thrower where the axe lands: the bowman walks 3 m a second while it fights (two
                    // tries of a run were, rightly, counted as missed for that), so the lab holds it on its spot.
                    if (stage != "on the wounded creature" && Tools.Exists(thrower))   // (0.10.1) "missed" too: in 1.5 s the bowman once walked onto the landing point and caught the axe
                    {
                        EM.SetComponentData(thrower, new Unity.Transforms.Translation { Value = thrownFrom });
                        if (EM.HasComponent<LastTranslation>(thrower)) EM.SetComponentData(thrower, new LastTranslation { Value = thrownFrom });
                    }
                    snared |= Tools.Exists(target) && Find(target, FadingSnare) != Entity.Null;
                    if (flight == null && Returns.Started > started0) flight = Returns.Last;
                    if (flight != null && Tools.Exists(flight.Axe))
                    {
                        last = Tools.Position(flight.Axe);
                        top = math.max(top, last.y);
                        flew += Time.deltaTime;
                    }
                    if (!gotBuff && Find(thrower, buffGuid) != Entity.Null) { gotBuff = true; buffSeenAt = sec; }
                    if (gotBuff && float.IsNaN(power1) && sec > buffSeenAt + 0.3f) power1 = F4(thrower, "UnitStats", 0);
                    sec += Time.deltaTime;
                    yield return null;
                }
                foreach (string note in Returns.Notes) Line($"axe, {stage}, try {tries}: {note}");
                bool hit = Returns.LabWounds[axe] > wounds0, came = Returns.Seen == seen0 + 1 && Returns.Started == started0 + 1 && flight != null;
                if (!hit) { Line($"axe, {stage}, try {tries}: the axe did not wound the target (waited {F(w)} s for it to be near; now {F(math.distance(thrownFrom, Tools.Position(target)))} m apart; thrower [{Buffs(thrower)}], target [{Buffs(target)}] {F(Health(target))} hp); again"); continue; }
                float landGap = flight != null ? math.distance(new float2(last.x, last.z), new float2(flight.Land.x, flight.Land.z)) : -1f;
                float moved = math.distance(thrownFrom, Tools.Position(thrower));
                string what = $"axe, {stage} (try {tries}): the hit was seen {Returns.Seen - seen0} time(s), {Returns.Started - started0} flight(s) started; ";
                if (flight != null) what += $"the server keeps it at the landing point from the first frame (the arc from the start point is the client's drawing), last seen {F(landGap)} m from the landing point after {F(flew)} s (asked {F(flight.Total)} s); ";
                int flyWounds = Returns.LabWounds[flyGuid] - flyWounds0;
                if (flight == null) { Line(what + "NO flight; again"); continue; }
                if (stage == "missed")
                {
                    done = true;
                    Check(Returns.Flashes == flashes0, what + $"a missed axe made {Returns.Flashes - flashes0} flashes");
                    Check(came && Returns.Missed == missed0 + 1 && Returns.Caught == caught0 && !gotBuff && landGap < 1f && Math.Abs(flew - FlySeconds) < 0.3f && flyWounds == 0,
                        what + $"landed {F(math.distance(new float2(flight.Land.x, flight.Land.z), new float2(Tools.Position(thrower).x, Tools.Position(thrower).z)))} m from the thrower: missed, no effect; the flight wounded {flyWounds}");
                }
                else if (stage == "on the wounded creature")
                {
                    // the game's own throw, landing on the same creature, as the control: that one does wound
                    done = true;
                    int game0 = Returns.LabWounds[GameThrow], controlTries = 0;
                    for (; controlTries < 3 && Returns.LabWounds[GameThrow] == game0; controlTries++)
                    {
                        Entity control = Server.Manager.InstantiateEntityImmediate(thrower, new PrefabGUID(GameThrow));
                        float3 landOn = Tools.Position(target);
                        if (Tools.Exists(control)) LandAt(control, landOn);
                        float c = 0f;
                        // (0.11.0) the thug is held where the throw lands: it walks as it fights, and in one run all three
                        // control throws (1.5 s in the air each) came down where it no longer stood
                        while (c < 2.2f)
                        {
                            KeepAlive();
                            if (c < 1.7f && Tools.Exists(target)) { EM.SetComponentData(target, new Translation { Value = landOn }); EM.SetComponentData(target, new LastTranslation { Value = landOn }); }
                            c += Time.deltaTime; yield return null;
                        }
                    }
                    Check(came && flyWounds == 0 && Returns.LabWounds[GameThrow] > game0,
                        what + $"our flight wounded {flyWounds}; the game's own axe throw landed on the same creature wounded {Returns.LabWounds[GameThrow] - game0} ({controlTries} tries)");
                }
                else
                {
                    if (moved > 1.2f) { Line(what + $"the thrower walked {F(moved)} m meanwhile; again"); continue; }
                    done = true;
                    bool axeGone = flight != null && !Tools.Exists(flight.Axe);
                    Check(came && Returns.Caught == caught0 + 1 && gotBuff && axeGone && Math.Abs(power1 / power0 - (1f + PerStack)) < 0.01f,
                        what + $"caught: the effect is on the thrower {F(buffSeenAt)} s after the throw, physical power {F(power0)} -> {F(power1)} (x{F(power1 / power0)}); the flying axe is {(axeGone ? "gone" : "STILL there")}");
                    // (0.10.3) the catch is marked by one of the game's sequences on the thrower: the entity the game's own call would make
                    {
                        Entity flash = Returns.LastFlash;
                        bool there = EM.Exists(flash);
                        bool right = there && FlashRight(flash, thrower);
                        if (there) Line("axe: the flash entity is made of: " + FlashParts(flash));
                        Check(Returns.Flashes == flashes0 + 1 && (right || !there),
                            what + $"the catch made {Returns.Flashes - flashes0} flash (sequence {CatchSequence} on the thrower); 3 s later its entity is {(there ? (right ? "still there with the right data" : "there with WRONG data") : "gone (the game took it)")}");
                    }
                    // (0.10.4) every effect of the chat command's list can be made on a character; the kept choice replaces the file's
                    {
                        int shown = 0; var seen = new HashSet<int>();
                        foreach ((int guid, string _) in Returns.Choices) { seen.Add(guid); if (Returns.Show(thrower, guid) && FlashIs(Returns.LastFlash, thrower, guid)) shown++; }
                        Check(shown == Returns.Choices.Length && seen.Count == shown && seen.Contains(CatchSequence) && Returns.Chosen == 0,
                            $"axe: the {Returns.Choices.Length} catch effects of `.ss flash` ({seen.Count} different): {shown} made on the thrower; the weapon file's is among them; no kept choice in the lab ({Returns.Chosen})");
                    }
                    // how long the effect lasts
                    float life = 0f;
                    while (life < 8f && Find(thrower, buffGuid) != Entity.Null) { KeepAlive(); life += Time.deltaTime; yield return null; }
                    float total = life + (3.2f - buffSeenAt);
                    Check(Math.Abs(total - BuffSeconds) < 0.4f && Near(F4(thrower, "UnitStats", 0), power0, 0.01f), $"axe: the catch effect lasted {F(total)} s; physical power back to {F(F4(thrower, "UnitStats", 0))}");
                    // (0.10.3) what the game's own "give it again" does to a held effect: the same entity? its time restarted? its stacks?
                    {
                        Returns.Give(thrower, buffGuid);
                        float held = 0f; while (held < 1.5f) { KeepAlive(); held += Time.deltaTime; yield return null; }
                        Entity first = Find(thrower, buffGuid);
                        float age0 = first != Entity.Null ? F4(first, "Age", 0) : -1f;
                        int st0 = first != Entity.Null ? B1(first, "Buff", 0x11) : -1;
                        Returns.Apply(thrower, buffGuid);
                        string seen = "";
                        for (int fr = 1; fr <= 6; fr++)
                        {
                            KeepAlive(); yield return null;
                            Entity now = Find(thrower, buffGuid);
                            seen += $" f{fr}: {(now == first ? "same" : now == Entity.Null ? "none" : "NEW")} age {F(now != Entity.Null ? F4(now, "Age", 0) : -1f)} stacks {(now != Entity.Null ? B1(now, "Buff", 0x11) : -1)} x{F(F4(thrower, "UnitStats", 0) / power0)};";
                        }
                        Line($"axe: the game's own re-apply on a held effect (aged {F(age0)}, {st0} stack):{seen}");
                        float gone = 0f; while (gone < 8f && Find(thrower, buffGuid) != Entity.Null) { KeepAlive(); gone += Time.deltaTime; yield return null; }
                        Check(!EM.Exists(Returns.LastFlash), $"axe: the flash entity of the catch is {(EM.Exists(Returns.LastFlash) ? "STILL there" : "gone")} some 15 s later (nobody near in the lab: taken away by the mod after 8 s)");
                    }
                    // (0.10.1) stacks: every further catch while it lasts adds one, up to MaxStacks, and restarts the time
                    string steps = ""; bool stacksOk = true;
                    for (int n = 1; n <= MaxStacks + 1; n++)   // catch 1 gives the effect, the next ones add to it
                    {
                        Returns.Give(thrower, buffGuid);
                        float s = 0f; while (s < 0.5f) { KeepAlive(); s += Time.deltaTime; yield return null; }
                        Entity on = Find(thrower, buffGuid);
                        int stacks = on != Entity.Null && Raw.TryReadInt(on, "Buff", 0x10, out int word) ? (word >> 8) & 0xff : -1;
                        float ratio = F4(thrower, "UnitStats", 0) / power0;
                        int want = Math.Min(n, MaxStacks);
                        stacksOk &= stacks == want && Math.Abs(ratio - (1f + PerStack * want)) < 0.01f;
                        steps += $"{(n > 1 ? ", " : "")}catch {n}: {stacks} stack(s) x{F(ratio)}";
                    }
                    float left = 0f;
                    while (left < 10f && Find(thrower, buffGuid) != Entity.Null) { KeepAlive(); left += Time.deltaTime; yield return null; }
                    Check(stacksOk && Math.Abs(left + 0.5f - BuffSeconds) < 0.4f && Near(F4(thrower, "UnitStats", 0), power0, 0.01f),
                        $"axe: stacks: {steps}; after the last catch it lasted {F(left + 0.5f)} s more (the time starts again), then power back to {F(F4(thrower, "UnitStats", 0))}");
                    // (0.10.2) catches at awkward moments: right before and right after the effect ends, in a burst, at the cap
                    {
                        float[] gaps = { 0.1f, 0.1f, 2f, 5.5f, 5.55f, 5.58f, 5.6f, 5.62f, 5.65f, 5.7f, 0.05f, 3f, 5.57f, 5.61f, 1f, 1f, 1f, 1f, 1f, 5.59f, 5.63f, 5.6f, 5.6f, 5.6f, 5.56f, 5.64f, 0.3f };   // + 0.4 s of waiting after each: 5.6 = the very end
                        string story = ""; int odd = 0, lastStacks = 0, atEnd = 0;
                        foreach (float gap in gaps)
                        {
                            float g = 0f; while (g < gap) { KeepAlive(); g += Time.deltaTime; yield return null; }
                            Entity before = Find(thrower, buffGuid);
                            int had = before != Entity.Null && Raw.TryReadInt(before, "Buff", 0x10, out int w0) ? (w0 >> 8) & 0xff : 0;
                            float ageBefore = before != Entity.Null ? F4(before, "Age", 0) : -1f;
                            Returns.Give(thrower, buffGuid);
                            float s2 = 0f; while (s2 < 0.4f) { KeepAlive(); s2 += Time.deltaTime; yield return null; }
                            Entity on = Find(thrower, buffGuid);
                            int stacks = on != Entity.Null && Raw.TryReadInt(on, "Buff", 0x10, out int w1) ? (w1 >> 8) & 0xff : -1;
                            float lifeNow = on != Entity.Null ? F4(on, "LifeTime", 0) : -1f, age = on != Entity.Null ? F4(on, "Age", 0) : -1f;
                            float ratio = F4(thrower, "UnitStats", 0) / power0;
                            int want = before != Entity.Null ? Math.Min(had + 1, MaxStacks) : 1;
                            // a catch in the effect's last moment counts as one more stack on a new effect (the test's own look may already see none)
                            bool late = stacks != want && stacks == Math.Min(lastStacks + 1, MaxStacks);
                            if (late) atEnd++;
                            bool fine = (stacks == want || late) && stacks >= 1 && Math.Abs(ratio - (1f + PerStack * stacks)) < 0.01f && Math.Abs(lifeNow - BuffSeconds) < 0.01f && age < s2 + 0.1f;   // (0.11.1) not older than the look itself waited: one long frame of the lab made a right effect "0.63 s old" against a fixed 0.6
                            if (!fine) odd++;
                            story += $" [{F(gap)} s: {(before != Entity.Null ? $"held {had} aged {F(ageBefore)}" : "none")} -> {stacks} x{F(ratio)} life {F(lifeNow)} age {F(age)}{(fine ? "" : " ODD")}]";
                            lastStacks = stacks;
                        }
                        float rest = 0f;
                        while (rest < 70f && Find(thrower, buffGuid) != Entity.Null) { KeepAlive(); rest += Time.deltaTime; yield return null; }
                        Check(odd == 0 && Math.Abs(rest + 0.4f - BuffSeconds) < 0.4f && Near(F4(thrower, "UnitStats", 0), power0, 0.01f),
                            $"axe: catches at awkward moments: {odd} odd of {gaps.Length}, {atEnd} in the last moment of the effect;{story}; then it ended {F(rest + 0.4f)} s after the last catch, power back to {F(F4(thrower, "UnitStats", 0))}");
                    }
                }
            }
            if (!done) Check(false, $"axe, {stage}: no usable try in four");
        }
        Check(!snared, $"axe: the wounded creature was {(snared ? "SNARED" : "never snared")} by our axes (the X-Strike axe of the game snares)");
        Returns.LabMin = Returns.LabMax = 0f; Returns.LabLandAt = null;
        if (Tools.Exists(thrower)) DestroyUtility.Destroy(EM, thrower, DestroyDebugReason.None, "", 0);
        if (Tools.Exists(target)) DestroyUtility.Destroy(EM, target, DestroyDebugReason.None, "", 0);
        yield return new WaitForSeconds(1f);
    }

    /// <summary>The cast itself, by a creature that stands alone: it throws our axe, straight, as far and as long as set.</summary>
    static IEnumerator AxeCast()
    {
        const int Thug = -301730941;
        Entity lone = SpawnUnit(Thug, Site + new float3(40f, 0f, 60f));
        if (lone == Entity.Null) { Check(false, "the lone caster is made"); yield break; }
        float lw = 0f;
        while (lw < 7f) { Tools.Wake(lone); lw += Time.deltaTime; yield return null; }
        int group = Copies.Get("TA_Primary_Group").Guid.GuidHash;
        var ours = new HashSet<int> { Copies.Get("TA_Axe_Projectile01").Guid.GuidHash, Copies.Get("TA_Axe_Projectile02").Guid.GuidHash, Copies.Get("TA_Axe_Projectile03").Guid.GuidHash };
        bool flown = false;
        for (int tries = 1; tries <= 3 && !flown; tries++)
        {
            if (!Tools.Exists(lone)) break;
            float3 at = Tools.Position(lone), aim = at + new float3(8f, 0f, 0f);
            Raw.TryReadInt(lone, "AbilityBar_Shared", 0x28, out int casts0);
            try { Cast(lone, lone, 0, group, aim); } catch (Exception ex) { Line($"axe cast: threw {ex.Message}"); }
            Entity axe = Entity.Null;
            float sec = 0f, appeared = -1f, flew = 0f, aside = 0f, along = 0f;
            float3 first = default, dir = default, facing = default;
            int frames = 0;
            bool started = false;
            string name = null;
            while (sec < 2.5f)
            {
                Tools.Wake(lone);
                started |= Raw.TryReadInt(lone, "AbilityBar_Shared", 0x28, out int now) && now != casts0;
                if (axe == Entity.Null)
                    foreach (Entity e in Tools.Query(Il2CppType.Of<Projectile>(), Il2CppType.Of<PrefabGUID>()))
                        if (ours.Contains(Tools.GuidOf(e)) && EM.HasComponent<EntityOwner>(e) && EM.GetComponentData<EntityOwner>(e).Owner == lone) { axe = e; appeared = sec; first = Tools.Position(e); name = Tools.NameOf(e); facing = math.mul(EM.GetComponentData<Unity.Transforms.Rotation>(lone).Value, new float3(0f, 0f, 1f)); facing.y = 0f; break; }
                if (axe != Entity.Null && Tools.Exists(axe))
                {
                    float3 d = Tools.Position(axe) - first; d.y = 0f;
                    if (frames == 3 && math.lengthsq(d) > 0.0001f) dir = math.normalize(d);
                    if (frames > 3)
                    {
                        along = math.max(along, math.dot(d, dir));
                        aside = math.max(aside, math.length(d - dir * math.dot(d, dir)));
                    }
                    frames++;
                    flew += Time.deltaTime;
                }
                sec += Time.deltaTime;
                yield return null;
            }
            if (axe == Entity.Null) { Line($"axe cast, try {tries}: the cast {(started ? "started" : "did NOT start")}, no axe of ours appeared; again"); float c = 0f; while (c < 2f) { Tools.Wake(lone); c += Time.deltaTime; yield return null; } continue; }
            flown = true;
            // A creature throws where IT looks (its own aim; a player's is the cursor), not where the debug order points:
            // in the full run the thug had other lab creatures to look at. So the flight is compared with its facing.
            float3 want = math.normalize(aim - at);
            float offOrder = math.degrees(math.acos(math.clamp(math.dot(dir, want), -1f, 1f)));
            float off = math.lengthsq(facing) > 0.0001f ? math.degrees(math.acos(math.clamp(math.dot(dir, math.normalize(facing)), -1f, 1f))) : 999f;
            Check(started && name == "TA_Axe_Projectile01" && along > 8.5f && along < 12.5f && aside < 0.35f && flew > 0.5f && flew < 0.95f && off < 20f,
                $"axe cast (try {tries}): the cast threw {name} {F(appeared)} s after the order; it flew {F(along)} m in {F(flew)} s ({frames} frames), {F(aside)} m aside of a straight line at most, {F(off)} deg off where the thrower faced ({F(offOrder)} deg off the point of the debug order)");
        }
        if (!flown) Check(false, "axe cast: no axe of ours in three casts");
        if (Tools.Exists(lone)) DestroyUtility.Destroy(EM, lone, DestroyDebugReason.None, "", 0);
    }
}
