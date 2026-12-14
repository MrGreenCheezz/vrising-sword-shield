using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime;
using ProjectM;
using Stunlock.Core;
using Unity.Collections;
using Unity.Entities;

namespace SwordShield;

/// <summary>What is to be copied: one game prefab under a new name, and what makes the copy a thing of its own.</summary>
internal sealed class CopyDef
{
    public string Name;                                      // the copy's name; its GUID is a hash of it, the same on every machine
    public int Source;                                       // GUID of the game's prefab
    public Dictionary<int, string> Refs = new();             // GUIDs inside the copy that must point at OTHER copies (game GUID -> copy name)
    public Action<Copy> Edit;                                // changes to the copy's data, run after all copies exist
    public object Tag;                                       // what the catalog wants to find again (a weapon, a nature)
}

internal sealed class Copy
{
    public CopyDef Def;
    public string Name => Def.Name;
    public PrefabGUID SourceGuid, Guid;
    public Entity Source, Entity;
    public string Announced, Problem;
    public bool Ok => Problem == null && Entity != Entity.Null;
}

/// <summary>
/// Copies of the game's prefabs under new GUIDs: the route SpellForge uses for spells, proven for items, recipes
/// and stations in mods/CraftLab (2026-11-23). A copy is an instance of the original with the Prefab tag put back,
/// its own GUID in the PrefabGUID component and in the network snapshot header, and an entry in the registry the
/// game looks prefabs up in. The originals are never written to. Server and client run the same code, so both
/// hold the same copies under the same GUIDs.
/// </summary>
internal static unsafe class Copies
{
    public static readonly List<CopyDef> Defs = new();
    public static readonly List<Copy> All = new();
    static readonly Dictionary<string, Copy> ByName = new();
    static readonly Dictionary<int, Copy> ByGuid = new();
    public static bool Built { get; private set; }

    static EntityManager EM => Game.EM;

    public static PrefabGUID GuidFor(string name)
    {
        // our weapons' GUIDs are chosen, not hashed (Catalog.ItemGuid says why); (0.5.0) the weapon file gives them
        if (Catalog.ChosenGuid(name) is int chosen) return new PrefabGUID(chosen);
        uint h = 2166136261;
        foreach (char c in ModInfo.NAME + "/" + name) { h ^= c; h *= 16777619; }
        return new PrefabGUID(h == 0 ? 1 : (int)h);
    }

    public static Copy Get(string name) => name != null && ByName.TryGetValue(name, out Copy c) ? c : null;
    public static Copy Get(int guid) => ByGuid.TryGetValue(guid, out Copy c) ? c : null;
    public static bool IsOurs(int guid) => ByGuid.ContainsKey(guid);

    /// <summary>Forget the copies (a client's session world went away and took them with it).</summary>
    public static void Reset()
    {
        All.Clear();
        ByName.Clear();
        ByGuid.Clear();
        Built = false;
    }

    /// <summary>
    /// Lab only (Game.LabWatch: the client part inside a lab server that also runs the server part, whose copies
    /// carry the same GUIDs): the copies the server part made, taken as they are, so that the client part can watch
    /// them without making its own (it would take the GUIDs first and the server part would fail to start, as it did
    /// on 2026-12-02). -1 while the server part has not made them yet (our weapon is the sign).
    /// </summary>
    public static int Adopt()
    {
        if (Built) return All.FindAll(c => c.Ok).Count;
        if (!Game.TryPrefab(GuidFor(Catalog.ItemName), out _)) return -1;
        Built = true;
        foreach (CopyDef def in Defs)
        {
            var copy = new Copy { Def = def, Guid = GuidFor(def.Name), SourceGuid = new PrefabGUID(def.Source) };
            if (Game.TryPrefab(copy.Guid, out Entity made)) copy.Entity = made;
            else copy.Problem = "the server part has no such prefab";
            All.Add(copy);
            ByName[def.Name] = copy;
            if (copy.Ok) ByGuid[copy.Guid.GuidHash] = copy;
        }
        return All.FindAll(c => c.Ok).Count;
    }

    /// <summary>Null when every source prefab is registered; otherwise what is still missing.</summary>
    public static string NotReady()
    {
        if (!Game.HasWorld) return "no world";
        int missing = 0;
        string first = null;
        foreach (CopyDef def in Defs)
            if (!Game.TryPrefab(def.Source, out _)) { missing++; first ??= $"{def.Source} (for {def.Name})"; }
        return missing == 0 ? null : $"{missing} of {Defs.Count} source prefabs are not registered yet, first: {first}";
    }

    /// <summary>Makes every copy. Returns how many are fine.</summary>
    public static int Build()
    {
        if (Built) return All.FindAll(c => c.Ok).Count;
        Built = true;
        foreach (CopyDef def in Defs)
        {
            Copy copy = Clone(def);
            All.Add(copy);
            ByName[def.Name] = copy;
            if (copy.Ok) ByGuid[copy.Guid.GuidHash] = copy;
        }

        // references: the copy's own GUID and entity instead of its original's, and the named other copies
        int failed = 0;
        var map = new Dictionary<int, int>();
        var entities = new Dictionary<long, Entity>();
        foreach (Copy copy in All)
        {
            if (!copy.Ok) { failed++; if (failed <= 5) Game.Log.LogWarning($"{ModInfo.NAME}: copy {copy.Name} FAILED: {copy.Problem}"); continue; }
            map.Clear();
            entities.Clear();
            map[copy.SourceGuid.GuidHash] = copy.Guid.GuidHash;
            entities[Key(copy.Source)] = copy.Entity;
            foreach (KeyValuePair<int, string> r in copy.Def.Refs)
            {
                Copy other = Get(r.Value);
                if (other == null || !other.Ok) continue;
                map[r.Key] = other.Guid.GuidHash;
            }
            Raw.ReplaceGuids(copy.Entity, map);
            ReplaceEntities(copy.Entity, entities);
        }

        int edited = 0;
        foreach (Copy copy in All)
        {
            if (!copy.Ok || copy.Def.Edit == null) continue;
            try { copy.Def.Edit(copy); edited++; }
            catch (Exception ex) { copy.Problem = "edit failed: " + ex.Message; Game.Log.LogError($"{ModInfo.NAME}: editing {copy.Name} failed: {ex}"); }
        }
        int ok = All.FindAll(c => c.Ok).Count;
        Game.Say($"{ok} of {All.Count} copies made ({edited} with changes of their own){(failed > 0 ? $", {failed} FAILED" : "")}.");
        // every copy that is not right, by reason (an edit that gives up says so only here)
        var reasons = new Dictionary<string, (int count, string first)>();
        foreach (Copy copy in All)
        {
            if (copy.Ok) continue;
            string why = copy.Problem ?? "no entity";
            reasons[why] = reasons.TryGetValue(why, out (int count, string first) r) ? (r.count + 1, r.first) : (1, copy.Name);
        }
        foreach (KeyValuePair<string, (int count, string first)> r in reasons)
            Game.Log.LogWarning($"{ModInfo.NAME}: {r.Value.count} copies NOT right: {r.Key} (first: {r.Value.first})");
        return ok;
    }

    static long Key(Entity e) => ((long)e.Version << 32) | (uint)e.Index;

    static Copy Clone(CopyDef def)
    {
        var copy = new Copy { Def = def, Guid = GuidFor(def.Name), SourceGuid = new PrefabGUID(def.Source) };
        if (!Game.TryPrefab(def.Source, out Entity source) || !EM.Exists(source)) { copy.Problem = "source prefab not found"; return copy; }
        copy.Source = source;
        PrefabLookupMap lookup = Game.Lookup;
        if (lookup.GuidToEntityMap.ContainsKey(copy.Guid)) { copy.Problem = $"GUID {copy.Guid.GuidHash} is already taken by {Game.PrefabName(copy.Guid)}"; return copy; }

        ComponentType prefabTag = new ComponentType(Il2CppType.Of<Prefab>());
        Entity entity = EM.Instantiate(source);
        EM.AddComponent(entity, prefabTag);
        Raw.Comp linked = Raw.Find(entity, "LinkedEntityGroup");
        if (linked.Data != null)
        {
            var children = new List<Entity>();
            for (int i = 0; i < linked.Length; i++) children.Add(*(Entity*)(linked.Data + (long)i * linked.Size));
            foreach (Entity child in children)
                if (child != entity && EM.Exists(child) && !EM.HasComponent(child, prefabTag)) EM.AddComponent(child, prefabTag);
        }
        copy.Entity = entity;

        if (!Raw.TryWriteInt(entity, "PrefabGUID", 0, copy.Guid.GuidHash)) { copy.Problem = "the copy has no PrefabGUID component"; return copy; }

        Raw.Comp snapshot = Raw.Find(entity, "NetSnapshot", writable: true);
        if (snapshot.Data == null) copy.Announced = "not networked";
        else if (snapshot.Size != 1 || snapshot.Length < 4) copy.Announced = $"unexpected snapshot ({snapshot.Length} x {snapshot.Size}), left alone";
        else if (*(int*)snapshot.Data == def.Source) { *(int*)snapshot.Data = copy.Guid.GuidHash; copy.Announced = "own GUID"; }
        else if (*(int*)snapshot.Data == 0) copy.Announced = "snapshot header still empty";     // seen on a client at prefab registration
        else copy.Announced = $"the snapshot starts with {*(int*)snapshot.Data}, not with the source GUID; left alone";

        if (!lookup.GuidToEntityMap.TryAdd(copy.Guid, entity)) { copy.Problem = "the registry refused the new GUID"; return copy; }
        try
        {
            const int Padding = 128;
            byte* buffer = stackalloc byte[sizeof(ConvertedAssetData) + Padding];
            new Span<byte>(buffer, sizeof(ConvertedAssetData) + Padding).Clear();
            if (lookup.AssetDataLookup.TryGetValue(copy.SourceGuid, out *(ConvertedAssetData*)buffer))
            {
                ConvertedAssetData data = *(ConvertedAssetData*)buffer;
                data.AssetName = new FixedString128Bytes(def.Name.Length > 120 ? def.Name.Substring(0, 120) : def.Name);
                lookup.AssetDataLookup.TryAdd(copy.Guid, data);
            }
            lookup.SetConversionState(copy.Guid, lookup.GetConversionState(copy.SourceGuid));
        }
        catch (Exception) { /* the name is a convenience for logs */ }
        return copy;
    }

    /// <summary>
    /// A client fills the snapshot header of its prefabs later than it registers them (seen with SpellForge);
    /// a copy made early keeps an empty header or gets the original's. Looked at again on the clock.
    /// Returns how many headers were set right now.
    /// </summary>
    public static int FixAnnouncements()
    {
        int n = 0;
        foreach (Copy copy in All)
        {
            if (!copy.Ok || !EM.Exists(copy.Entity)) continue;
            Raw.Comp snapshot = Raw.Find(copy.Entity, "NetSnapshot");
            if (snapshot.Data == null || snapshot.Size != 1 || snapshot.Length < 4) continue;
            int head = *(int*)snapshot.Data;
            if (head == copy.Guid.GuidHash || head != copy.SourceGuid.GuidHash) continue;
            Raw.Comp w = Raw.Find(copy.Entity, "NetSnapshot", writable: true);
            *(int*)w.Data = copy.Guid.GuidHash;
            copy.Announced = "own GUID";
            n++;
        }
        return n;
    }

    /// <summary>Replaces every Entity value (8 bytes: index, version) found in the map. Returns how many.</summary>
    static int ReplaceEntities(Entity entity, Dictionary<long, Entity> map)
    {
        int n = 0;
        foreach (Raw.Comp c in Raw.Components(entity, writable: true))
        {
            if (c.Data == null || c.Name == "LinkedEntityGroup") continue;
            for (int e = 0; e < c.Length; e++)
            {
                byte* element = c.Data + (long)e * c.Size;
                for (int o = 0; o + 8 <= c.Size; o += 4)
                {
                    Entity* slot = (Entity*)(element + o);
                    if (slot->Index <= 0 || slot->Version <= 0) continue;
                    if (map.TryGetValue(Key(*slot), out Entity replacement)) { *slot = replacement; n++; }
                }
            }
        }
        return n;
    }

    // ------------------------------------------------------------------ small edits used by the catalog

    /// <summary>Makes a buffer whose elements start with a PrefabGUID hold exactly these GUIDs (the rest of each element zero).</summary>
    public static bool SetGuids(Entity entity, string buffer, IList<int> guids)
    {
        byte* data = Tools.Resize(entity, buffer, guids.Count, out int size);
        if (data == null || size < 4) return false;
        for (int i = 0; i < guids.Count; i++)
        {
            byte* e = data + (long)i * size;
            for (int b = 0; b < size; b++) e[b] = 0;
            *(int*)e = guids[i];
        }
        return true;
    }

    /// <summary>Makes a buffer of (PrefabGUID, int) elements hold exactly these pairs.</summary>
    public static bool SetPairs(Entity entity, string buffer, params (int guid, int amount)[] pairs)
    {
        byte* data = Tools.Resize(entity, buffer, pairs.Length, out int size);
        if (pairs.Length == 0) return true;
        if (data == null || size < 8) return false;
        for (int i = 0; i < pairs.Length; i++)
        {
            byte* e = data + (long)i * size;
            for (int b = 0; b < size; b++) e[b] = 0;
            *(int*)e = pairs[i].guid;
            *(int*)(e + 4) = pairs[i].amount;
        }
        return true;
    }

    /// <summary>
    /// One more entry in an item's stat list (ModifyUnitStatBuff_DOTS, 36 bytes: AttributeCapType @0, StatType @4,
    /// ModificationType @5, Value @8, SoftCapValue @0xc, Modifier @0x10, Id @0x20). The first entry is the template,
    /// so everything not set here is what the game's own entry has. False when the item has no stat list.
    /// </summary>
    public static bool AddStat(Entity item, byte stat, byte kind, float value, float perStack = 0f)
    {
        Raw.Comp s = Raw.Find(item, "ModifyUnitStatBuff_DOTS");
        if (s.Data == null || s.Size < 0x24) return false;
        var template = new byte[s.Size];
        for (int b = 0; b < s.Size; b++) template[b] = s.Data[b];
        byte* e = Tools.Append(item, "ModifyUnitStatBuff_DOTS", out int size, out _);
        if (e == null || size != template.Length) return false;
        for (int b = 0; b < size; b++) e[b] = template[b];
        *(int*)e = -1;                  // AttributeCapType.Uncapped: no cap arithmetic in the game or in the tooltip
        e[4] = stat;
        e[5] = kind;
        *(float*)(e + 8) = value;
        *(float*)(e + 0xc) = 0f;        // SoftCapValue
        *(float*)(e + 0x10) = 1f;       // Modifier: the tooltip shows Modifier x Value
        *(int*)(e + 0x14) = perStack != 0f ? 1 : 0;   // IncreaseByStacks
        *(float*)(e + 0x18) = perStack;               // ValueByStacks
        *(int*)(e + 0x1c) = 0;          // Priority
        *(int*)(e + 0x20) = 0;          // ModificationId: the game fills it when the stat is applied
        return true;
    }

    /// <summary>The stat entries of an item as "Stat Kind value; ...".</summary>
    public static string Stats(Entity item)
    {
        Raw.Comp s = Raw.Find(item, "ModifyUnitStatBuff_DOTS");
        if (s.Name == null) return "no stat list";
        if (s.Data == null) return "empty stat list";
        var parts = new List<string>();
        for (int i = 0; i < s.Length; i++)
        {
            byte* e = s.Data + (long)i * s.Size;
            parts.Add($"{(UnitStatType)e[4]} {(ModificationType)e[5]} {(*(float*)(e + 8)).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}{(e[0x14] != 0 ? " per stack " + (*(float*)(e + 0x18)).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) : "")}");
        }
        return string.Join("; ", parts);
    }
}
