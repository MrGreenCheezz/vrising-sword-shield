using System;
using System.Collections.Generic;
using System.Text;
using Il2CppInterop.Runtime;
using ProjectM;
using Stunlock.Core;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

namespace SwordShield;

/// <summary>Small helpers of the experiment: buffers of any type, inventories, placing things in the world.</summary>
internal static unsafe class Tools
{
    static EntityManager EM => Game.EM;

    public static bool Exists(Entity entity) => entity != Entity.Null && EM.Exists(entity);

    /// <summary>
    /// Sets the length of a buffer of any type and returns its data (null when the entity has no such buffer).
    /// New elements are zeroed. No generic code is involved (the accessor SpellForge's Forge.Append uses).
    /// Pointers taken from the buffer before this call are stale afterwards.
    /// </summary>
    public static byte* Resize(Entity entity, string component, int newLength, out int size)
    {
        size = 0;
        Raw.Comp target = default;
        foreach (Raw.Comp c in Raw.Components(entity))
            if (c.Name == component && c.IsBuffer && c.Size > 0) { target = c; break; }
        if (target.Name == null) return null;

        EntityStorageInfo where = EM.GetStorageInfo(entity);
        ArchetypeChunk chunk = where.Chunk;
        ComponentType type = ComponentType.FromTypeIndex(target.Type);
        SuperUnsafeUntypedBufferAccessor accessor = UnsafeChunkUtility.GetUntypedBufferAccessorByType(ref chunk, type, false, EM.GlobalSystemVersion);
        int before = accessor.GetBufferLength(where.IndexInChunk);
        accessor.ResizeUninitialized(where.IndexInChunk, newLength);
        byte* data = (byte*)accessor.GetUnsafePtrAndLength(where.IndexInChunk, out int now);
        if (now != newLength) return null;
        size = target.Size;
        if (data != null)
            for (long i = (long)before * size; i < (long)newLength * size; i++) data[i] = 0;
        return data;
    }

    /// <summary>One more element at the end of a buffer, zeroed; null when the entity has no such buffer.</summary>
    public static byte* Append(Entity entity, string component, out int size, out int index)
    {
        index = -1;
        Raw.Comp c = Raw.Find(entity, component);
        int length = c.Name == null ? -1 : (c.Data == null ? 0 : c.Length);
        if (c.Name == null || !c.IsBuffer) { size = 0; return null; }
        byte* data = Resize(entity, component, length + 1, out size);
        if (data == null) return null;
        index = length;
        return data + (long)length * size;
    }

    public static string Hex(byte* data, int bytes)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < bytes; i++) { sb.Append(data[i].ToString("x2")); if ((i & 3) == 3) sb.Append(' '); }
        return sb.ToString();
    }

    // ------------------------------------------------------------------ the world

    public static List<Entity> Query(params Il2CppSystem.Type[] all) => QueryWith(EntityQueryOptions.IncludeDisabled, all);

    /// <summary>
    /// With EntityQueryOptions.IncludeSystems the entities of systems are found too: a system keeps its singleton on
    /// its own entity (the game's AssetSubSceneStreamingHandler.OnCreate: AddComponentData(SystemHandle, singleton)),
    /// and a plain query never sees it (SwordShieldClient 0.1.1: "its singleton is not there yet" for 30 s).
    /// </summary>
    public static List<Entity> QueryWith(EntityQueryOptions options, params Il2CppSystem.Type[] all)
    {
        var list = new List<Entity>();
        var builder = new EntityQueryBuilder(Allocator.Temp);
        foreach (Il2CppSystem.Type t in all) builder.AddAll(ComponentType.ReadOnly(t));
        builder.WithOptions(options);
        EntityQuery query = EM.CreateEntityQuery(ref builder);
        NativeArray<Entity> found = query.ToEntityArray(Allocator.Temp);
        for (int i = 0; i < found.Length; i++) list.Add(((Entity*)found.m_Buffer)[i]);
        found.Dispose();
        query.Dispose();
        builder.Dispose();
        return list;
    }

    /// <summary>Live entities (not prefabs) made from the prefab with this GUID, among those that have component T.</summary>
    public static List<Entity> InstancesOf<T>(PrefabGUID guid)
    {
        var list = new List<Entity>();
        foreach (Entity e in Query(Il2CppType.Of<T>(), Il2CppType.Of<PrefabGUID>()))
            if (EM.GetComponentData<PrefabGUID>(e).GuidHash == guid.GuidHash) list.Add(e);
        return list;
    }

    public static int GuidOf(Entity entity)
        => Exists(entity) && EM.HasComponent<PrefabGUID>(entity) ? EM.GetComponentData<PrefabGUID>(entity).GuidHash : 0;

    public static string NameOf(Entity entity) => Game.PrefabName(GuidOf(entity));

    /// <summary>With no player near the game switches things off; the experiment has no player.</summary>
    public static string Wake(Entity entity)
    {
        var removed = new List<string>();
        if (!Exists(entity)) return "gone";
        if (EM.HasComponent<DisableWhenNoPlayersInRange>(entity)) { EM.RemoveComponent<DisableWhenNoPlayersInRange>(entity); removed.Add("DisableWhenNoPlayersInRange"); }
        if (EM.HasComponent<DisableWhenNoPlayersInRangeOfChunk>(entity)) { EM.RemoveComponent<DisableWhenNoPlayersInRangeOfChunk>(entity); removed.Add("DisableWhenNoPlayersInRangeOfChunk"); }
        if (EM.HasComponent<DisabledDueToNoPlayersInRange>(entity)) { EM.RemoveComponent<DisabledDueToNoPlayersInRange>(entity); removed.Add("DisabledDueToNoPlayersInRange"); }
        if (EM.HasComponent<Disabled>(entity)) { EM.RemoveComponent<Disabled>(entity); removed.Add("Disabled"); }
        return removed.Count == 0 ? "was not switched off" : string.Join(", ", removed);
    }

    public static Entity Place(PrefabGUID guid, float3 position)
    {
        if (!Game.TryPrefab(guid, out Entity prefab)) return Entity.Null;
        Entity made = EM.Instantiate(prefab);
        if (EM.HasComponent<Translation>(made)) EM.SetComponentData(made, new Translation { Value = position });
        return made;
    }

    public static float3 Position(Entity entity)
        => EM.HasComponent<Translation>(entity) ? EM.GetComponentData<Translation>(entity).Value : float3.zero;

    // ------------------------------------------------------------------ inventories

    /// <summary>The entity that holds the item slots of a chest, station or character.</summary>
    public static bool TryInventory(Entity owner, out Entity inventory)
    {
        inventory = Entity.Null;
        if (!Exists(owner)) return false;
        if (EM.HasBuffer<InventoryInstanceElement>(owner) && EM.TryGetBuffer<InventoryInstanceElement>(owner, out DynamicBuffer<InventoryInstanceElement> instances))
            for (int i = 0; i < instances.Length; i++)
            {
                Entity external = instances[i].ExternalInventoryEntity._Entity;
                if (Exists(external) && EM.HasBuffer<InventoryBuffer>(external)) { inventory = external; return true; }
            }
        if (EM.HasBuffer<InventoryBuffer>(owner)) { inventory = owner; return true; }
        return false;
    }

    internal struct Slot { public int Index, Item, Amount; public Entity Instance; }

    public static List<Slot> Slots(Entity inventory)
    {
        var list = new List<Slot>();
        if (!Exists(inventory) || !EM.HasBuffer<InventoryBuffer>(inventory) || !EM.TryGetBuffer<InventoryBuffer>(inventory, out DynamicBuffer<InventoryBuffer> slots)) return list;
        for (int i = 0; i < slots.Length; i++)
        {
            InventoryBuffer s = slots[i];
            if (s.Amount <= 0 || s.ItemType.GuidHash == 0) continue;
            list.Add(new Slot { Index = i, Item = s.ItemType.GuidHash, Amount = s.Amount, Instance = s.ItemEntity._Entity });
        }
        return list;
    }

    public static string Contents(Entity inventory)
    {
        var parts = new List<string>();
        foreach (Slot s in Slots(inventory)) parts.Add($"{Game.PrefabName(s.Item)} x{s.Amount}{(s.Instance != Entity.Null ? " (own entity)" : "")}");
        return parts.Count > 0 ? string.Join(", ", parts) : "empty";
    }

    public static int Count(Entity inventory, PrefabGUID item)
    {
        int n = 0;
        foreach (Slot s in Slots(inventory)) if (s.Item == item.GuidHash) n += s.Amount;
        return n;
    }
}
