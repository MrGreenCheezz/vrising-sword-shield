using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Il2CppInterop.Runtime;
using ProjectM;
using ProjectM.Gameplay.Systems;
using ProjectM.Network;
using ProjectM.Shared;
using Stunlock.Core;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;

namespace SwordShield;

/// <summary>
/// (0.10.0, his «метательные топоры … при попадании в противника летят вверх и падают в случайную точку рядом с
/// персонажем, который их кинул; если успеть поймать до приземления, то будет получен бафф на доп. урон»)
///
/// A projectile copy marked "returns" in a weapon file comes back after it has wounded a creature:
///   1. the wound is seen in a prefix of the game's StatChangeSystem.OnUpdate (the one place where health is taken;
///      the hook DamageMeter has used on his server since 2026-11-27): a health loss whose source is one of our
///      returning projectiles. The prefix only reads and notes;
///   2. from the mod's own frame loop a copy of a lobbed throw of the game (the castle guard's axe throw) is made
///      for the thrower. The game's TargetAOESystem takes the start from the entity's position and KEEPS an end
///      position that is already set (decompiled 2026-12-13: with EndPosition not zero the aim is not asked), so the
///      throw starts at the wounded creature and comes down at a point of our choosing near the thrower. The copy
///      harms nobody (no collision check on landing, damage factor 0, no effect);
///   3. the thrower who is within reach of the landing point in the last moments of the flight has caught it: the
///      throw is taken away and the catch effect is put on the thrower.
/// Clients need nothing for this but the copies themselves (the flight is the game's own replicated throw).
/// </summary>
internal static unsafe class Returns
{
    internal sealed class Rule { public string Name; public int Throw, Buff, Stick, Burst, Mark, Ignite, Blast, HotArea, GiveHot, UseHot; public Pack.ReturnEntry E; public float Time, StickTime; }
    /// <summary>(0.11.0) Every mark that tears axes out, and the marks that leave a trail (mark -> its area).</summary>
    static readonly HashSet<int> Marks = new();
    static readonly Dictionary<int, int> Trails = new();
    static readonly Dictionary<long, float> Trailed = new();
    /// <summary>Lab: creatures watched for a trail mark like players are.</summary>
    public static readonly List<Entity> LabCasters = new();
    public static int Areas, TrailsMade, HotGiven, HotUsed;
    public static readonly List<(int guid, float3 at)> LabAreas = new();
    struct Hit { public Entity Thrower, Target; public float3 From; public Rule Rule; }

    /// <summary>(0.11.0) An axe of «Зазубренный бросок» that sits in a creature: it comes back when its bleed ends, or is torn out by «Вырывание».</summary>
    internal sealed class Stuck { public Entity Thrower, Target; public float3 At; public float Age, NextCut = 1f; public Rule Rule; public float3 Speed; }
    static readonly List<Stuck> Sitting = new();
    public static int Stuckk => Sitting.Count;
    public static int Sticks, Rips, CameBack, Cuts;
    /// <summary>Lab: the burst made last and its damage factor.</summary>
    public static Entity LastBurst; public static float LastBurstFactor;

    internal sealed class Flight
    {
        public Entity Thrower, Axe;
        public float3 Start, Land;
        public float Left, Total;
        public int Frames;
        public Rule Rule;
        public string AsMade;
        /// <summary>(0.11.0) Torn out: its catch effect was given when it left the creature, the flight is only shown.</summary>
        public bool Held;
    }

    static readonly Dictionary<int, Rule> Rules = new();
    static readonly List<Hit> Waiting = new();
    static readonly List<Flight> Flying = new();
    static readonly Dictionary<long, float> Counted = new();     // a projectile entity -> when it was counted (one return per projectile)
    static readonly System.Random Dice = new();
    static DateTime _lastError = DateTime.MinValue;

    public static bool Lab;
    /// <summary>Lab: the landing distance from the thrower instead of the rule's (0 = the rule's).</summary>
    public static float LabMin, LabMax;
    /// <summary>Lab: land exactly here (the next flight only).</summary>
    public static float3? LabLandAt;
    public static int Seen, Started, Caught, Missed;
    /// <summary>Lab: the flight started last.</summary>
    internal static Flight Last;
    /// <summary>Lab: health losses counted by the prefab of their source, for the prefabs put here.</summary>
    public static readonly Dictionary<int, int> LabWounds = new();
    public static readonly List<string> Notes = new();

    static EntityManager EM => Game.EM;
    public static int RuleCount => Rules.Count;
    public static int InFlight => Flying.Count;

    static void Note(string text) { if (Lab && Notes.Count < 400) Notes.Add(text); }

    /// <summary>The returning projectiles of the weapon files.</summary>
    public static void Define()
    {
        Rules.Clear();
        LoadChoice();
        Made.Clear();
        Sitting.Clear(); Marks.Clear(); Trails.Clear(); Trailed.Clear(); LabCasters.Clear(); LabAreas.Clear();
        Waiting.Clear();
        Flying.Clear();
        Counted.Clear();
        foreach (KeyValuePair<string, Pack.ReturnEntry> kv in Catalog.Returning)
        {
            Copy projectile = Copies.Get(kv.Key), fly = Copies.Get(kv.Value.Throw), buff = Copies.Get(kv.Value.Buff);
            if (projectile == null || !projectile.Ok || fly == null || !fly.Ok || buff == null || !buff.Ok)
            {
                Game.Log.LogWarning($"{ModInfo.NAME}: {kv.Key} does not come back: it, its throw {kv.Value.Throw} or its effect {kv.Value.Buff} was not made.");
                continue;
            }
            double time = Pack.Num(kv.Value.Throw, "throw.time");
            var rule = new Rule { Name = kv.Key, Throw = fly.Guid.GuidHash, Buff = buff.Guid.GuidHash, E = kv.Value, Time = double.IsNaN(time) ? 1.2f : (float)time };
            if (kv.Value.Stick != null)
            {
                Copy stick = Copies.Get(kv.Value.Stick), burst = Copies.Get(kv.Value.Burst), mark = Copies.Get(kv.Value.Mark);
                if (stick == null || !stick.Ok || burst == null || !burst.Ok || mark == null || !mark.Ok)
                {
                    Game.Log.LogWarning($"{ModInfo.NAME}: {kv.Key} does not stick: {kv.Value.Stick}, {kv.Value.Burst} or {kv.Value.Mark} was not made.");
                    continue;
                }
                double sticks = Pack.Num(kv.Value.Stick, "lifetime");
                rule.Stick = stick.Guid.GuidHash; rule.Burst = burst.Guid.GuidHash; rule.Mark = mark.Guid.GuidHash;
                Marks.Add(rule.Mark);
                rule.StickTime = double.IsNaN(sticks) ? 5f : (float)sticks;
            }
            rule.Ignite = Guid(kv.Value.IgniteArea); rule.Blast = Guid(kv.Value.BlastArea); rule.HotArea = Guid(kv.Value.HotArea);
            rule.GiveHot = Guid(kv.Value.GiveHot); rule.UseHot = Guid(kv.Value.UseHot);
            if (Guid(kv.Value.TrailMark) != 0 && Guid(kv.Value.TrailArea) != 0) { Trails[Guid(kv.Value.TrailMark)] = Guid(kv.Value.TrailArea); Marks.Add(Guid(kv.Value.TrailMark)); }
            Rules[projectile.Guid.GuidHash] = rule;
        }
    }

    static long Key(Entity e) => ((long)e.Version << 32) | (uint)e.Index;

    /// <summary>Inside the game's system, before it runs: the wounds of this pass made by our returning projectiles.</summary>
    public static void Collect(StatChangeSystem system)
    {
        if (Rules.Count == 0 || !Game.HasWorld) return;
        NativeArray<Entity> events = system._Query.ToEntityArray(Allocator.Temp);
        try
        {
            Entity* p = (Entity*)events.m_Buffer;
            for (int i = 0; i < events.Length && Waiting.Count < 32; i++)
            {
                // StatChangeEvent: Entity @8 (who changes), Source @0x10, StatType @0x18 (0 = health), Change @0x1c
                Raw.Comp c = Raw.Find(p[i], "StatChangeEvent");
                if (c.Data == null || c.Size < 0x20) continue;
                if (*(int*)(c.Data + 0x18) != 0 || !(*(float*)(c.Data + 0x1c) < 0f)) continue;
                Entity source = *(Entity*)(c.Data + 0x10);
                if (!Tools.Exists(source)) continue;
                int from = Tools.GuidOf(source);
                if (Lab && LabWounds.TryGetValue(from, out int wounds)) LabWounds[from] = wounds + 1;
                if (!Rules.TryGetValue(from, out Rule rule)) continue;
                Entity target = *(Entity*)(c.Data + 8);
                // a creature or a player: something that moves (trees and rocks send nothing back)
                if (!Tools.Exists(target) || !EM.HasComponent<Movement>(target)) { Note($"a wound by {rule.Name} on {Tools.NameOf(target)}: not a creature, nothing comes back"); continue; }
                Entity thrower = EM.HasComponent<EntityOwner>(source) ? EM.GetComponentData<EntityOwner>(source).Owner : Entity.Null;
                if (!Tools.Exists(thrower) || thrower == target) { Note($"a wound by {rule.Name}: its thrower is {(thrower == target ? "the wounded one" : "gone")}"); continue; }
                long key = Key(source);
                if (Counted.ContainsKey(key)) { Note($"a second wound by the same {rule.Name}: counted once"); continue; }
                Counted[key] = Time.realtimeSinceStartup;
                Seen++;
                Waiting.Add(new Hit { Thrower = thrower, Target = target, From = Tools.Position(target), Rule = rule });
            }
        }
        finally { events.Dispose(); }
    }

    /// <summary>The mod's own frame loop: new flights are started, the ones under way are watched.</summary>
    public static IEnumerator Loop()
    {
        float tidy = 0f, trail = 0f;
        while (true)
        {
            yield return null;
            try
            {
                if (Waiting.Count > 0)
                {
                    var now = new List<Hit>(Waiting);
                    Waiting.Clear();
                    foreach (Hit h in now) Start(h);
                }
                if (Flying.Count > 0) Watch(Time.deltaTime);
                if (Sitting.Count > 0) WatchStuck(Time.deltaTime);
                if (Trails.Count > 0 && (trail += Time.deltaTime) >= 0.1f) { trail = 0f; WatchTrails(); }
                if (Fresh.Count > 0) Settle(Time.deltaTime);
                if (Made.Count > 0) TidyFlashes();
                tidy += Time.deltaTime;
                if (tidy > 5f && Counted.Count > 0)
                {
                    tidy = 0f;
                    float t = Time.realtimeSinceStartup;
                    var old = new List<long>();
                    foreach (KeyValuePair<long, float> kv in Counted) if (t - kv.Value > 5f) old.Add(kv.Key);
                    foreach (long k in old) Counted.Remove(k);
                }
            }
            catch (Exception ex)
            {
                Waiting.Clear();
                if ((DateTime.UtcNow - _lastError).TotalSeconds > 60)
                {
                    _lastError = DateTime.UtcNow;
                    Game.Log.LogError($"{ModInfo.NAME}: a returning throw failed this frame (the game goes on): {ex}");
                }
            }
        }
    }

    static void Start(Hit h)
    {
        if (h.Rule.Stick != 0)
        {
            // (0.11.0) the axe stays in the creature: the projectile itself has put the bleed on it
            if (!Tools.Exists(h.Thrower) || Sitting.Count >= 64) return;
            Sitting.Add(new Stuck { Thrower = h.Thrower, Target = h.Target, At = h.From, Rule = h.Rule });
            Sticks++;
            if (h.Rule.Ignite != 0) Area(h.Thrower, h.Rule.Ignite, h.From);
            Note($"an axe of {h.Rule.Name} sits in {Tools.NameOf(h.Target)}");
            return;
        }
        if (h.Rule.UseHot != 0 && Tools.Exists(h.Thrower))
        {
            // (0.11.0) the heated axe: the effect is spent on the first creature the throw wounds
            Entity hot = Held(h.Thrower, h.Rule.UseHot);
            if (hot != Entity.Null && Raw.TryReadFloat(hot, "LifeTime", 0, out float life) && Raw.TryReadFloat(hot, "Age", 0, out float age) && life - age > 0.15f)
            {
                DestroyUtility.Destroy(EM, hot, DestroyDebugReason.None, "", 0);
                Area(h.Thrower, h.Rule.HotArea, h.From);
                HotUsed++;
            }
        }
        Fly(h.Thrower, h.From, h.Rule, false);
    }

    static int Guid(string copy) { if (copy == null) return 0; Copy c = Copies.Get(copy); return c != null && c.Ok ? c.Guid.GuidHash : 0; }

    static Entity AnyMark(Entity who, ICollection<int> marks)
    {
        if (!Tools.Exists(who)) return Entity.Null;
        Raw.Comp list = Raw.Find(who, "BuffBuffer");
        for (int i = 0; list.Data != null && i < list.Length; i++)
        {
            byte* e = list.Data + (long)i * list.Size;
            Entity on = *(Entity*)e;
            if (marks.Contains(*(int*)(e + 8)) && Tools.Exists(on) && EM.HasComponent<Buff>(on)) return on;
        }
        return Entity.Null;
    }

    /// <summary>(0.11.0) An area of ours (a copy of a game spell's blast) made for the thrower at a point: it wounds and sets on fire by its own data, as the thrower's.</summary>
    static void Area(Entity thrower, int prefab, float3 at)
    {
        if (prefab == 0 || !Tools.Exists(thrower)) return;
        Entity area = Server.Manager.InstantiateEntityImmediate(thrower, new PrefabGUID(prefab));
        if (!Tools.Exists(area)) { Note("an area could not be made"); return; }
        if (EM.HasComponent<Translation>(area)) EM.SetComponentData(area, new Translation { Value = at });
        if (EM.HasComponent<LastTranslation>(area)) EM.SetComponentData(area, new LastTranslation { Value = at });
        Areas++;
        if (Lab) LabAreas.Add((prefab, at));
    }

    /// <summary>
    /// (0.11.0) The trail of the unique «Вырывание»: a caster that holds a trail mark (its cast puts it on, at the
    /// moment the axe is thrown - the roll backwards is mostly done by then) gets three areas on the path it has
    /// rolled: where it is and 1.7 m / 3.4 m ahead of it (it rolls backwards, so the path is where it looks).
    /// </summary>
    static void WatchTrails()
    {
        float now = Time.realtimeSinceStartup;
        if (Trailed.Count > 0) foreach (long old in Trailed.Where(kv => now - kv.Value > 5f).Select(kv => kv.Key).ToList()) Trailed.Remove(old);
        List<Entity> casters = Tools.Query(Il2CppType.Of<PlayerCharacter>());
        if (LabCasters.Count > 0) casters.AddRange(LabCasters);
        foreach (Entity who in casters)
        {
            Entity mark = AnyMark(who, Trails.Keys);
            if (mark == Entity.Null || Trailed.ContainsKey(Key(mark))) continue;
            Trailed[Key(mark)] = now;
            if (!EM.HasComponent<Rotation>(who)) continue;
            float3 at = Tools.Position(who), ahead = math.mul(EM.GetComponentData<Rotation>(who).Value, new float3(0f, 0f, 1f));
            ahead.y = 0f; ahead = math.normalizesafe(ahead);
            int area = Trails[Tools.GuidOf(mark)];
            for (int k = 0; k < 3; k++) Area(who, area, at + ahead * (k * 1.7f));
            TrailsMade++;
        }
    }

    /// <summary>
    /// (0.11.0) The axes sitting in creatures. Torn out when their thrower holds the mark of «Вырывание» (its cast
    /// puts it on the caster): the bleed is taken off, a burst of the thrower lands on the creature - its damage the
    /// greater the more of the bleed was left - and the axe is in the thrower's hand at once (the catch effect; the
    /// flight back is only shown). Left alone, the axe comes back when the bleed is over or the creature is gone.
    /// </summary>
    static void WatchStuck(float dt)
    {
        for (int i = Sitting.Count - 1; i >= 0; i--)
        {
            Stuck s = Sitting[i];
            s.Age += dt;
            if (!Tools.Exists(s.Thrower)) { Sitting.RemoveAt(i); continue; }
            bool there = Tools.Exists(s.Target);
            if (there) { float3 was = s.At, at = Tools.Position(s.Target); if (dt > 0.0001f && s.Age > dt * 1.5f) s.Speed = math.lerp(s.Speed, (at - was) / dt, 0.5f); s.At = at; }
            Entity bleed = there ? Held(s.Target, s.Rule.Stick) : Entity.Null;
            // (0.11.1, his "нет кровотечения": it was there and nothing showed it) the bleed seen: the game's own
            // cut effect of an axe hit on the creature, with every tick of the bleed
            if (bleed != Entity.Null && s.Rule.E.StickSequence != 0 && s.Age >= s.NextCut) { s.NextCut += 1f; Flash(s.Target, s.Rule.E.StickSequence, true); Cuts++; }
            if (s.Age > 0.1f && AnyMark(s.Thrower, Marks) != Entity.Null)
            {
                Sitting.RemoveAt(i);
                Rips++;
                float left = bleed != Entity.Null && Raw.TryReadFloat(bleed, "LifeTime", 0, out float life) && Raw.TryReadFloat(bleed, "Age", 0, out float age) && life > 0f ? Math.Clamp((life - age) / life, 0f, 1f) : 0f;
                if (bleed != Entity.Null) DestroyUtility.Destroy(EM, bleed, DestroyDebugReason.None, "", 0);
                if (there) Burst(s, left);
                if (s.Rule.Blast != 0) Area(s.Thrower, s.Rule.Blast, s.At);
                if (s.Rule.GiveHot != 0) { Apply(s.Thrower, s.Rule.GiveHot); HotGiven++; }
                Give(s.Thrower, s.Rule.Buff);
                Flash(s.Thrower, Chosen != 0 ? Chosen : s.Rule.E.CatchSequence);
                Fly(s.Thrower, s.At, s.Rule, true);
                Note($"an axe was torn out of {Tools.NameOf(s.Target)} with {left:0.00} of its bleed left");
                continue;
            }
            if ((bleed == Entity.Null && s.Age > 0.6f) || s.Age > s.Rule.StickTime + 1.5f)
            {
                Sitting.RemoveAt(i);
                CameBack++;
                if (s.Rule.Blast != 0) Area(s.Thrower, s.Rule.Blast, s.At);
                Fly(s.Thrower, s.At, s.Rule, false);
                Note($"an axe left {(there ? Tools.NameOf(s.Target) : "a creature that is gone")} after {s.Age:0.0} s");
            }
        }
    }

    static void Burst(Stuck s, float left)
    {
        Entity burst = Server.Manager.InstantiateEntityImmediate(s.Thrower, new PrefabGUID(s.Rule.Burst));
        if (!Tools.Exists(burst)) { Note("the burst could not be made"); return; }
        // (0.11.1) it lands where the creature will be: a creature running after a player who has just leapt back
        // was out of the blow's reach by the time it landed (the lab with a real player: 1 burst of 2 wounded nobody)
        float lands = (float)Pack.Num(s.Rule.E.Burst, "throw.time");
        float3 speed = s.Speed; speed.y = 0f;
        if (math.length(speed) > 8f) speed = math.normalize(speed) * 8f;
        float3 to = s.At + speed * (float.IsNaN(lands) ? 0.1f : lands + 0.03f);
        float3 from = to + new float3(0f, 1f, 0f);
        Note($"the burst lands {math.distance(to, s.At):0.00} m ahead of the creature (it moves {math.length(speed):0.0} m/s)");
        if (EM.HasComponent<Translation>(burst)) EM.SetComponentData(burst, new Translation { Value = from });
        if (EM.HasComponent<LastTranslation>(burst)) EM.SetComponentData(burst, new LastTranslation { Value = from });
        Raw.Comp t = Raw.Find(burst, "TargetAoE", true);
        if (t.Data == null || t.Size < 0x20) { DestroyUtility.Destroy(EM, burst, DestroyDebugReason.None, "", 0); Note("the burst has no TargetAoE"); return; }
        *(float3*)(t.Data + 8) = from;
        *(float3*)(t.Data + 0x14) = to;
        // DealDamageOnGameplayEvent: the main factor @0x5c (the field of the weapon files' damage.factor)
        Raw.Comp d = Raw.Find(burst, "DealDamageOnGameplayEvent", true);
        LastBurstFactor = -1f;
        if (d.Data != null && d.Size >= 0x60) { *(float*)(d.Data + 0x5c) *= 1f + s.Rule.E.BurstBonus * left; LastBurstFactor = *(float*)(d.Data + 0x5c); }
        LastBurst = burst;
    }

    static void Fly(Entity thrower, float3 from, Rule rule, bool held)
    {
        var h = new Hit { Thrower = thrower, From = from, Rule = rule };
        if (!Tools.Exists(h.Thrower) || Flying.Count >= 64) { Note("a flight is not started: the thrower is gone, or 64 are under way"); return; }
        Note($"a flight is being started for {Tools.NameOf(h.Thrower)}");
        Pack.ReturnEntry e = h.Rule.E;
        float3 me = Tools.Position(h.Thrower);
        float min = LabMax > 0f ? LabMin : e.Min, max = LabMax > 0f ? LabMax : e.Max;
        double angle = Dice.NextDouble() * Math.PI * 2.0;
        float far = min + (float)Dice.NextDouble() * (max - min);
        float3 land = me + new float3((float)Math.Cos(angle) * far, 0f, (float)Math.Sin(angle) * far);
        if (held) land = me;   // torn out: straight to the hand
        else if (LabLandAt is float3 forced) { land = forced; LabLandAt = null; }
        land.y = me.y;
        float3 start = h.From + new float3(0f, e.Height, 0f);

        Entity axe = Server.Manager.InstantiateEntityImmediate(h.Thrower, new PrefabGUID(h.Rule.Throw));
        if (!Tools.Exists(axe)) { Note($"{Game.PrefabName(h.Rule.Throw)} could not be made"); return; }
        if (EM.HasComponent<Translation>(axe)) EM.SetComponentData(axe, new Translation { Value = start });
        if (EM.HasComponent<LastTranslation>(axe)) EM.SetComponentData(axe, new LastTranslation { Value = start });
        // TargetAoE: StartPosition @8, EndPosition @0x14 (the game's field table)
        Raw.Comp t = Raw.Find(axe, "TargetAoE", true);
        if (t.Data == null || t.Size < 0x20)
        {
            Note("the throw has no TargetAoE: taken away");
            DestroyUtility.Destroy(EM, axe, DestroyDebugReason.None, "", 0);
            return;
        }
        string asMade = Lab ? $"as made: start {*(float3*)(t.Data + 8)} end {*(float3*)(t.Data + 0x14)}" : null;
        *(float3*)(t.Data + 8) = start;
        *(float3*)(t.Data + 0x14) = land;
        Started++;
        Flying.Add(Last = new Flight { Thrower = h.Thrower, Axe = axe, Start = start, Land = land, Left = h.Rule.Time, Total = h.Rule.Time, Rule = h.Rule, AsMade = asMade, Held = held });
    }

    static void Watch(float dt)
    {
        for (int i = Flying.Count - 1; i >= 0; i--)
        {
            Flight f = Flying[i];
            f.Frames++;
            f.Left -= dt;
            if (!Tools.Exists(f.Thrower)) { End(f, i, false, "the thrower is gone"); continue; }
            // two frames on the game has set the throw up: where it really lands and how long it really flies
            if (f.Frames == 3 && Tools.Exists(f.Axe))
            {
                Raw.Comp t = Raw.Find(f.Axe, "TargetAoE");
                float3 was = f.Land;
                if (t.Data != null && t.Size >= 0x20)
                {
                    float3 end = *(float3*)(t.Data + 0x14);
                    if (math.lengthsq(end) > 0.01f) f.Land = end;
                }
                float life = Raw.TryReadFloat(f.Axe, "LifeTime", 0, out float d) ? d : -1f;
                float age = EM.HasComponent<Age>(f.Axe) ? EM.GetComponentData<Age>(f.Axe).Value : 0f;
                if (life > 0.2f && life < 10f) { f.Total = life; f.Left = life - age; }
                if (Lab) Note($"flight set up: {f.AsMade}; asked start {f.Start} land {was}; the game: start {(t.Data != null ? (*(float3*)(t.Data + 8)).ToString() : "?")} end {f.Land}, at {Tools.Position(f.Axe)}, lifetime {life:0.00} s, age {age:0.00} s");
            }
            float3 me = Tools.Position(f.Thrower);
            float gap = math.distance(new float2(me.x, me.z), new float2(f.Land.x, f.Land.z));
            if (f.Held)
            {
                if (f.Left <= f.Rule.E.Window) { if (Tools.Exists(f.Axe)) DestroyUtility.Destroy(EM, f.Axe, DestroyDebugReason.None, "", 0); Flying.RemoveAt(i); }
                continue;
            }
            if (f.Left <= f.Rule.E.Window && gap <= f.Rule.E.Catch) { Catch(f, i, gap); continue; }
            if (f.Left <= -0.15f) { End(f, i, false, $"landed {gap:0.0} m from the thrower"); continue; }
        }
    }

    /// <summary>
    /// The catch effect for a character. (0.10.1) With stacks: the debug event of the game gives the effect or only
    /// restarts its time (measured: stacks stay 0 after six gives, for a Replace and for a Block effect alike), so
    /// the stacks are ours: the game's own "stacks went up" event (StackModifierSystem) recounts the effect's numbers
    /// - it does that for a Block effect with the tag ModifyUnitStatBuff_IncreaseWithStacks, value + perStack x (stacks - 1).
    /// A fresh effect starts with 0 stacks: Settle makes it 1 once it is there.
    /// </summary>
    public static void Give(Entity who, int buff)
    {
        Entity on = Held(who, buff);
        bool ending = on != Entity.Null && Ending(on);
        if (on != Entity.Null && !ending)
        {
            Buff b = EM.GetComponentData<Buff>(on);
            int target = Math.Min(b.Stacks + 1, b.MaxStacks);
            if (b.Stacks < b.MaxStacks) SetStacks(on, (byte)(b.Stacks + 1));
            // should the game ever answer with a new effect instead of restarting this one, the stacks follow it
            Coming known = null;
            foreach (Coming c in Fresh) if (c.Who == who && c.Buff == buff) known = c;
            if (known != null) known.Stacks = Math.Max(known.Stacks, target);
            else Fresh.Add(new Coming { Who = who, Buff = buff, Stacks = target, Applied = true, Left = 1.5f });
            // (0.10.3) The time is restarted by the game itself: giving a held effect again restarts its time in
            // place (lab: the same entity, age 0 a frame later, stacks and numbers kept). 0.10.1 / 0.10.2 wrote
            // Age = 0 here instead: right on the server, but the client counts an effect's age on its own and was
            // told nothing, so from the sixth second its icon showed a wrong time (his "показывает 60 секунд,
            // хотя спадает как нужно"). 0.10.0 went the game's way and had no such complaint.
            Apply(who, buff);
            return;
        }
        // (0.10.2) a second catch before the game has made the effect of the first: one more stack for that one
        foreach (Coming c in Fresh) if (c.Who == who && c.Buff == buff) { c.Stacks++; return; }
        if (ending)
        {
            // (0.10.2) Caught in the effect's last moment. Writing stacks and a new time into an effect the game is
            // already ending left it hanging: 1 stack, no power, its time standing still (lab, 1 catch of 20; his
            // "перестают набираться и становятся бафом на 60 секунд"). So that one is left to end, and the catch
            // gives a new effect right after it, one stack higher.
            Fresh.Add(new Coming { Who = who, Buff = buff, Stacks = EM.GetComponentData<Buff>(on).Stacks + 1, Old = on, Left = 1.5f });
            return;
        }
        Apply(who, buff);
        Fresh.Add(new Coming { Who = who, Buff = buff, Stacks = 1, Applied = true, Left = 1.5f });
    }

    sealed class Coming { public Entity Who, Old; public int Buff, Stacks; public bool Applied; public float Left; }
    static readonly List<Coming> Fresh = new();

    internal static void Apply(Entity who, int buff)
    {
        Entity user = who;
        if (EM.HasComponent<PlayerCharacter>(who)) user = EM.GetComponentData<PlayerCharacter>(who).UserEntity;
        var debug = Game.World.GetExistingSystemManaged<DebugEventsSystem>();
        debug.ApplyBuff(new FromCharacter { Character = who, User = user }, new ApplyBuffDebugEvent { BuffPrefabGUID = new PrefabGUID(buff) });
    }

    /// <summary>The effect is being ended by the game, or will be within a few frames: nothing is written into it any more.</summary>
    static bool Ending(Entity on)
    {
        if (Raw.Find(on, "DestroyTag").Name != null || Raw.Find(on, "Disabled").Name != null) return true;
        return Raw.TryReadFloat(on, "LifeTime", 0, out float life) && Raw.TryReadFloat(on, "Age", 0, out float age) && life > 0f && life - age < 0.15f;
    }

    static Entity Held(Entity who, int buff)
    {
        if (!Tools.Exists(who)) return Entity.Null;
        Raw.Comp list = Raw.Find(who, "BuffBuffer");
        for (int i = 0; list.Data != null && i < list.Length; i++)
        {
            byte* e = list.Data + (long)i * list.Size;
            Entity on = *(Entity*)e;
            if (*(int*)(e + 8) == buff && Tools.Exists(on) && EM.HasComponent<Buff>(on)) return on;
        }
        return Entity.Null;
    }

    static void SetStacks(Entity on, byte stacks)
    {
        Buff b = EM.GetComponentData<Buff>(on);
        byte old = b.Stacks;
        b.Stacks = stacks;
        EM.SetComponentData(on, b);
        BuffUtility.CreateStacksIncreaseEvent(on, old, stacks, EM);
    }

    /// <summary>A just given effect gets its stacks as soon as the game has made it; one waiting for an ending effect is given then.</summary>
    static void Settle(float dt)
    {
        for (int i = Fresh.Count - 1; i >= 0; i--)
        {
            Coming f = Fresh[i];
            f.Left -= dt;
            if (!Tools.Exists(f.Who)) { Fresh.RemoveAt(i); continue; }
            Entity on = Held(f.Who, f.Buff);
            if (!f.Applied)
            {
                if (on == Entity.Null || f.Left <= 0f) { if (on == Entity.Null) { Apply(f.Who, f.Buff); f.Applied = true; f.Left = 1.5f; } else Fresh.RemoveAt(i); }
                continue;
            }
            if (on != Entity.Null && on != f.Old && !Ending(on))
            {
                Buff b = EM.GetComponentData<Buff>(on);
                int want = Math.Min(f.Stacks, b.MaxStacks);
                if (b.Stacks < want) SetStacks(on, (byte)want);
                Fresh.RemoveAt(i);
            }
            else if (f.Left <= 0f) Fresh.RemoveAt(i);
        }
    }

    /// <summary>
    /// The flashes made, to be taken away if the game has not done it: the game's entity lives 5 s by its own
    /// LifeTime, but it is made Disabled (as the game makes it) and waits for a player in range to be switched on;
    /// with nobody near (the lab) it would stay for good.
    /// </summary>
    static readonly List<(Entity E, float At)> Made = new();

    static void TidyFlashes()
    {
        float t = Time.realtimeSinceStartup;
        for (int i = Made.Count - 1; i >= 0; i--)
        {
            if (t - Made[i].At < 8f) continue;
            if (EM.Exists(Made[i].E)) EM.DestroyEntity(Made[i].E);
            Made.RemoveAt(i);
        }
    }

    public static int Flashes;
    /// <summary>Lab: the flash made last.</summary>
    public static Entity LastFlash;

    /// <summary>
    /// (0.10.3, his "сам момент, когда игрок поймал топор, нужно обозначить визуально") One of the game's own effect
    /// sequences on a character, seen by every client near: what ServerGameManager.PlaySequenceOnTarget does (a copy
    /// of the game's "networked sequence" prefab with SpawnSequenceForEntity { sequence @0, target @4, scale @0x20 },
    /// at the target's place, Disabled), made here with the EntityManager: that call of the game writes into a
    /// command buffer of the game, which is not to be taken from a frame loop of a mod.
    /// </summary>
    static void Flash(Entity who, int sequence, bool cut = false)
    {
        if (sequence == 0 || !Tools.Exists(who)) return;
        Entity prefab = Server.Manager._NetworkedSequence;
        if (prefab == Entity.Null || !EM.Exists(prefab)) { Note("no networked sequence prefab: no flash"); return; }
        Entity e = EM.Instantiate(prefab);
        Raw.Comp c = Raw.Find(e, "SpawnSequenceForEntity", true);
        if (c.Data == null || c.Size < 0x24) { EM.DestroyEntity(e); Note("the sequence prefab has no SpawnSequenceForEntity: no flash"); return; }
        for (int i = 0; i < c.Size; i++) c.Data[i] = 0;
        *(int*)c.Data = sequence;
        *(Entity*)(c.Data + 4) = who;
        *(float*)(c.Data + 0x20) = 1f;
        if (EM.HasComponent<Translation>(e) && EM.HasComponent<Translation>(who)) EM.SetComponentData(e, EM.GetComponentData<Translation>(who));
        if (EM.HasComponent<Rotation>(e) && EM.HasComponent<Rotation>(who)) EM.SetComponentData(e, EM.GetComponentData<Rotation>(who));
        EM.AddComponent<Disabled>(e);
        if (!cut) { Flashes++; LastFlash = e; }
        Made.Add((e, Time.realtimeSinceStartup));
    }

    /// <summary>
    /// (0.10.4, his "визуал при поимке надо ярче ... вроде вспышки") Effects of the game to choose the catch mark
    /// from: sequences the game's own abilities play on their caster (PlaySequenceOnGameplayEvent of the named
    /// prefab). What each looks like is seen only in the game: `.ss flash N` shows one on the caller,
    /// `.ss flash set N` keeps it (file SwordShield.catchflash.txt in BepInEx/config), 0 = the weapon file's.
    /// </summary>
    internal static readonly (int Guid, string Name)[] Choices =
    {
        (557703449, "подбор сферы лечения (тихий, с 0.11.1)"),   // AB_General_HealingOrb_Object_AutoPickup
        (2066080489, "подбор сферы вытягивания жизни"),          // AB_General_HealingOrb_Leech_Object_AutoPickup
        (551326025, "порез от удара топором"),                   // AB_Vampire_Axe_Primary_MeleeAttack_Hit01 @Target
        (1136165824, "кровавый обряд: срабатывание (0.10.4, трясёт)"),            // AB_Blood_BloodRite_AreaTrigger @Owner
        (-327683158, "разряд: грозовой щит"),                    // AB_Storm_Discharge_StormShield_Buff @Owner
        (1517269966, "разряд: взрыв вокруг себя"),               // AB_Storm_Discharge_Spellmod_Recast_AreaImpact @Owner
        (-125103725, "барьер хаоса"),                            // AB_Chaos_Barrier_Buff @Owner
        (-1362023431, "барьер хаоса: выстрел"),                  // AB_Chaos_Barrier_Recast_Projectile @Owner
        (-185764229, "оберег проклятых"),                        // AB_Unholy_WardOfTheDamned_Buff @Owner
        (-621926604, "оберег проклятых: удар"),                  // AB_Unholy_WardOfTheDamned_Recast_Cone @Owner
        (-69695656, "вуаль крови: кровавая вспышка"),            // AB_Vampire_VeilOfBlood_BloodNova @Self
        (-445225413, "ударная волна меча: срабатывание"),        // AB_Vampire_Sword_Shockwave_Recast_Hit_Trigger @Owner
        (-1366238669, "волчий вой"),                             // AB_Shapeshift_Wolf_Howl_Trigger @Owner
        (207521948, "туманный транс"),                           // AB_Illusion_MistTrance_Buff @Owner
        (-1503901146, "прежний (0.10.3): отклик попадания"),     // AB_Vampire_Axe_Frenzy_Dash_Hit @Owner
    };

    /// <summary>The sequence chosen by `.ss flash set` (0 = the weapon file's).</summary>
    public static int Chosen;
    static string ChoiceFile => System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "SwordShield.catchflash.txt");

    public static void LoadChoice()
    {
        try
        {
            Chosen = 0;
            if (System.IO.File.Exists(ChoiceFile) && int.TryParse(System.IO.File.ReadAllText(ChoiceFile).Trim(), out int v)) Chosen = v;
        }
        catch (Exception ex) { Game.Log.LogWarning($"{ModInfo.NAME}: the catch flash choice could not be read: {ex.Message}"); }
    }

    public static bool SaveChoice(int sequence)
    {
        Chosen = sequence;
        try { System.IO.File.WriteAllText(ChoiceFile, sequence.ToString()); return true; }
        catch (Exception ex) { Game.Log.LogWarning($"{ModInfo.NAME}: the catch flash choice could not be written: {ex.Message}"); return false; }
    }

    /// <summary>The chat command's preview: one sequence on a character, now.</summary>
    public static bool Show(Entity who, int sequence)
    {
        int before = Flashes;
        Flash(who, sequence);
        return Flashes > before;
    }

    static void Catch(Flight f, int index, float gap)
    {
        Give(f.Thrower, f.Rule.Buff);
        if (f.Rule.GiveHot != 0 && f.Rule.Stick == 0) { Apply(f.Thrower, f.Rule.GiveHot); HotGiven++; }
        Flash(f.Thrower, Chosen != 0 ? Chosen : f.Rule.E.CatchSequence);
        if (Tools.Exists(f.Axe)) DestroyUtility.Destroy(EM, f.Axe, DestroyDebugReason.None, "", 0);
        End(f, index, true, $"caught {gap:0.0} m from the landing point, {f.Left:0.00} s before landing");
    }

    static void End(Flight f, int index, bool caught, string how)
    {
        Flying.RemoveAt(index);
        if (caught) Caught++; else Missed++;
        if (Lab) Note($"flight over ({f.Total:0.00} s, {f.Frames} frames): {how}");
    }
}

[HarmonyPatch(typeof(StatChangeSystem), nameof(StatChangeSystem.OnUpdate))]
internal static class ReturnsPatch
{
    [HarmonyPrefix]
    static void Prefix(StatChangeSystem __instance)
    {
        try { Returns.Collect(__instance); }
        catch (Exception) { }
    }
}
