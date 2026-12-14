using System;
using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using ProjectM;
using ProjectM.Gameplay.Systems;
using Stunlock.Core;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;

namespace SwordShield;

/// <summary>
/// (0.9.0, his «а и отражение снарядов давай сразу доделаем») The game's block only stops a projectile (the block
/// buff's CreateGameplayEventsOnHitConsume destroys the spell); the game has nothing that sends one back. Here it is
/// done by the server: when a projectile is stopped by a character that wears one of our effects marked "reflect" in
/// the weapon file, the SAME projectile (its prefab) is made anew for that character, flying at the one who shot it.
/// Being the blocker's own spell now, it hits the blocker's enemies with the blocker's power.
///
/// The game tells of a stopped hit with a one-frame entity EntityHitConsumedEvent { EntityOwner, Entity, Source,
/// Destroyed }; a coroutine never sees those (they are gone before it runs), so they are read in a prefix of the
/// system that works on them (CreateGameplayEventOnOwnerSpellHitConsumedSystem.OnUpdate: a function of its own,
/// 336 bytes, checked with tools/inspect/methodaddr.cs). The prefix only reads and notes; the new projectile is made
/// from the mod's own frame loop (nothing is made or destroyed inside a game system's update).
/// </summary>
internal static unsafe class Reflect
{
    struct Shot { public Entity Blocker, Shooter; public int Prefab; public float3 From; }

    static readonly List<Shot> Waiting = new();
    static readonly HashSet<int> Effects = new();
    static EntityQuery _events;
    static bool _query;
    public static bool Lab;
    public static int Seen, Made, Landed;
    public static readonly List<string> Notes = new();

    static EntityManager EM => Game.EM;

    /// <summary>The effects of the weapon file that send projectiles back (copies marked "reflect").</summary>
    public static void Define()
    {
        Effects.Clear();
        foreach (string name in Catalog.ReflectEffects)
        {
            Copy c = Copies.Get(name);
            if (c != null && c.Ok) Effects.Add(c.Guid.GuidHash);
        }
        _query = false;
        Waiting.Clear();
    }

    public static int EffectCount => Effects.Count;

    static void Note(string text) { if (Lab && Notes.Count < 400) Notes.Add(text); }

    /// <summary>Inside the game's system, before it runs: read the stopped hits of this frame.</summary>
    public static void Collect()
    {
        if (Effects.Count == 0 || !Game.HasWorld) return;
        if (!_query)
        {
            _events = EM.CreateEntityQuery(new[] { ComponentType.ReadOnly<EntityHitConsumedEvent>() });
            _query = true;
        }
        NativeArray<Entity> events = _events.ToEntityArray(Allocator.Temp);
        try
        {
            for (int i = 0; i < events.Length && Waiting.Count < 16; i++)
            {
                Raw.Comp c = Raw.Find(events[i], "EntityHitConsumedEvent");
                if (c.Data == null || c.Size < 0x19) continue;
                Entity owner = *(Entity*)c.Data, spell = *(Entity*)(c.Data + 8), source = *(Entity*)(c.Data + 0x10);
                bool destroyed = c.Data[0x18] != 0;
                Seen++;
                if (Lab) Note($"stopped hit: EntityOwner {Describe(owner)}, Entity {Describe(spell)}, Source {Describe(source)}, destroyed {destroyed}");
                // seen on the test server 2026-12-12: EntityOwner is the one who SHOT, Entity the projectile, Source the
                // block effect that stopped it (the buff entity on the blocker)
                if (!Tools.Exists(spell) || !EM.HasComponent<Projectile>(spell)) continue;
                if (!Tools.Exists(source) || !Effects.Contains(Tools.GuidOf(source))) continue;
                Entity shooter = owner;
                Entity blocker = EM.HasComponent<EntityOwner>(source) ? EM.GetComponentData<EntityOwner>(source).Owner : Entity.Null;
                if (!Tools.Exists(blocker) || !Tools.Exists(shooter) || blocker == shooter) continue;
                int prefab = Tools.GuidOf(spell);
                if (prefab == 0) continue;
                Waiting.Add(new Shot { Blocker = blocker, Shooter = shooter, Prefab = prefab, From = Tools.Position(spell) });
            }
        }
        finally { events.Dispose(); }
    }

    static string Describe(Entity e) => !Tools.Exists(e) ? $"{e.Index}:{e.Version} (gone)" : $"{Tools.NameOf(e)} {e.Index}:{e.Version}";

    /// <summary>The mod's own frame loop: the noted projectiles are made anew, flying back.</summary>
    public static IEnumerator Loop()
    {
        while (true)
        {
            yield return null;
            if (Waiting.Count == 0) continue;
            var now = new List<Shot>(Waiting);
            Waiting.Clear();
            foreach (Shot s in now)
            {
                try { Send(s); }
                catch (Exception ex) { Note($"sending back threw {ex.GetType().Name}: {ex.Message}"); }
            }
        }
    }

    static void Send(Shot s)
    {
        if (!Tools.Exists(s.Blocker) || !Tools.Exists(s.Shooter)) return;
        float3 from = Tools.Position(s.Blocker), to = Tools.Position(s.Shooter);
        float3 flat = to - from; flat.y = 0f;
        if (math.lengthsq(flat) < 0.01f) return;
        float3 dir = math.normalize(flat);
        Entity made = Server.Manager.InstantiateEntityImmediate(s.Blocker, new PrefabGUID(s.Prefab));
        if (!Tools.Exists(made)) { Note($"{Game.PrefabName(s.Prefab)} could not be made for {Describe(s.Blocker)}"); return; }
        Made++;
        // it starts in front of the blocker, at the height it was stopped at, and flies at the shooter
        // (never past a shooter who stands right at the shield)
        float3 start = from + dir * math.min(0.6f, math.length(flat) * 0.4f);
        start.y = s.From.y;
        quaternion look = quaternion.LookRotationSafe(dir, math.up());
        if (EM.HasComponent<Translation>(made)) EM.SetComponentData(made, new Translation { Value = start });
        if (EM.HasComponent<LastTranslation>(made)) EM.SetComponentData(made, new LastTranslation { Value = start });
        if (EM.HasComponent<Rotation>(made)) EM.SetComponentData(made, new Rotation { Value = look });
        string before = null;
        if (EM.HasComponent<Projectile>(made))
        {
            Projectile p = EM.GetComponentData<Projectile>(made);
            before = $"start {p.StartPosition} end {p.EndPosition} range {p.Range} speed {p.Speed}";
            float range = p.Range > 0.5f ? p.Range : 20f;
            p.StartPosition = start;
            p.EndPosition = start + dir * range;
            p.TravelToMouseCursor = false;
            EM.SetComponentData(made, p);
        }
        if (Lab)
        {
            Note($"sent back: {Game.PrefabName(s.Prefab)} for {Describe(s.Blocker)} at {Describe(s.Shooter)} {math.length(flat):0.0} m away; as made: {before}");
            Server.StartCoroutine(Follow(made, s.Shooter, start, dir));
        }
    }

    /// <summary>Lab: where the projectile we made went, and whether the shooter lost health when it ended.</summary>
    static IEnumerator Follow(Entity made, Entity shooter, float3 start, float3 dir)
    {
        float hp0 = Health(shooter), time = 0f, along = 0f, aside = 0f;
        float3 last = start;
        int frames = 0;
        string first = null;
        while (Tools.Exists(made) && time < 6f)
        {
            float3 p = Tools.Position(made);
            float3 d = p - start; d.y = 0f;
            along = math.dot(d, dir);
            aside = math.length(d - dir * along);
            if (frames == 2 && EM.HasComponent<Projectile>(made))
            {
                Projectile pr = EM.GetComponentData<Projectile>(made);
                first = $"two frames on: start {pr.StartPosition} end {pr.EndPosition}";
            }
            last = p;
            frames++;
            time += Time.deltaTime;
            yield return null;
        }
        yield return null;
        yield return null;
        float hp1 = Tools.Exists(shooter) ? Health(shooter) : -1f;
        float gap = Tools.Exists(shooter) ? math.distance(last, Tools.Position(shooter)) : -1f;
        bool hit = hp1 >= 0f && hp1 < hp0 - 0.01f && gap < 2.5f;
        if (hit) Landed++;
        Note($"flight: {frames} frames, {time:0.00} s, {along:0.0} m along the way back and {aside:0.00} m aside; ended {gap:0.0} m from the shooter, whose health went {hp0:0.0} -> {hp1:0.0}{(hit ? " (hit)" : "")}; {first}");
    }

    static float Health(Entity e) => Raw.TryReadFloat(e, "Health", 0x10, out float v) ? v : -1f;
}

[HarmonyPatch(typeof(CreateGameplayEventOnOwnerSpellHitConsumedSystem), nameof(CreateGameplayEventOnOwnerSpellHitConsumedSystem.OnUpdate))]
internal static class ReflectPatch
{
    [HarmonyPrefix]
    static void Prefix()
    {
        try { Reflect.Collect(); }
        catch (Exception) { }
    }
}
