using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime;
using ProjectM;
using Stunlock.Core;
using Unity.Collections;
using Unity.Entities;

namespace SwordShield;

/// <summary>
/// (0.12.0, his «всем новым оружиям нужно добавить рецепты, чтобы они были … получаемы в обычной игре») Recipes for
/// the weapons of the weapon files, in the game's OWN stations.
///
/// A recipe is a copy of the game's recipe for the sword / the axes of the same tier (time, "always unlocked" flag
/// as the game has them) with the needs and the product the weapon file gives it ('recipe' of a copy entry). Three
/// things make it usable, all found for mods/Blightworks and measured there:
///  - the game's registers (Registers.cs enters every recipe copy, with its time for Bloodcraft);
///  - the station's recipe list WorkstationRecipesBuffer (4-byte GUIDs): on the station's PREFAB on both sides (a
///    client shows the list of its own prefab; a station built later is an instance of it), and on the server on
///    every station that already stands (a placed station keeps the list it was built with);
///  - the lists of the game's techs: a recipe opens with the game's recipe it is a copy of. A client fills its lists
///    of open recipes itself from every tech's TechUnlockRecipeBuffer / a book's ProgressionBookRecipeElement, so
///    ours is added to each such list that holds its original (mods/Blightworks/Shared/Progression.cs, 0.5.2).
/// The game's own entries are never removed or changed: ours are only appended.
/// </summary>
internal static unsafe class Recipes
{
    sealed class Def { public Copy Copy; public Pack.RecipeEntry E; }
    struct Pair { public int Tech, Ours; }

    static readonly List<Def> _defs = new();
    static readonly List<Pair> _pairs = new();
    static readonly HashSet<int> _stations = new();
    static bool _defined, _prefabsDone, _techsDone;
    public static string Last { get; private set; } = "recipes: not looked at yet";
    public static int Count { get { Define(); return _defs.Count; } }
    public static int TechPairs => _pairs.Count;

    public static void Reset()
    {
        _defs.Clear(); _pairs.Clear(); _stations.Clear();
        _defined = _prefabsDone = _techsDone = false;
        Last = "recipes: not looked at yet";
    }

    static void Define()
    {
        if (_defined || !Copies.Built) return;
        _defined = true;
        foreach (Copy c in Copies.All)
        {
            Pack.RecipeEntry e = Catalog.TagOf(c)?.Entry?.Recipe;
            if (e == null || !c.Ok) continue;
            _defs.Add(new Def { Copy = c, E = e });
            foreach (int s in e.Stations) _stations.Add(s);
        }
    }

    /// <summary>The edit of a recipe copy: what it needs and what it gives, as the weapon file says.</summary>
    public static void Write(Copy copy, Pack.RecipeEntry e)
    {
        Copy gives = Copies.Get(e.Gives);
        if (gives == null || !gives.Ok) { copy.Problem = $"recipe: the product {e.Gives} was not made"; return; }
        var needs = new List<(int, int)>();
        foreach (Pack.NeedEntry n in e.Needs)
        {
            int guid = n.Game;
            if (n.Ours != null)
            {
                Copy c = Copies.Get(n.Ours);
                if (c == null || !c.Ok) { copy.Problem = $"recipe: the material {n.Ours} was not made"; return; }
                guid = c.Guid.GuidHash;
            }
            else if (!Game.TryPrefab(guid, out _)) { copy.Problem = $"recipe: the game has no item {guid} ({n.GameName})"; return; }
            needs.Add((guid, n.Amount));
        }
        if (Raw.Find(copy.Entity, "RecipeData").Data == null) { copy.Problem = "recipe: the copy is no recipe (no RecipeData)"; return; }
        if (!Copies.SetPairs(copy.Entity, "RecipeRequirementBuffer", needs.ToArray())
            || !Copies.SetPairs(copy.Entity, "RecipeOutputBuffer", (gives.Guid.GuidHash, 1)))
            copy.Problem = "recipe: the lists of needs and products could not be written";
    }

    /// <summary>
    /// Stations and techs, once per world; then (server) the stations that stand and the players' lists as they are
    /// now. Returns how many entries were written in this call, -1 while the game's stations are not there yet.
    /// </summary>
    public static int Ensure()
    {
        if (!Game.HasWorld || !Copies.Built) return -1;
        Define();
        if (_defs.Count == 0) { Last = "recipes: the weapon files have none"; return 0; }
        int written = 0;
        if (!_prefabsDone)
        {
            int listed = 0, were = 0;
            foreach (Def d in _defs)
                foreach (int s in d.E.Stations)
                {
                    if (!Game.TryPrefab(s, out Entity station)) { Last = $"recipes: the station {s} is not registered yet"; return -1; }
                    int r = AppendGuid(station, "WorkstationRecipesBuffer", d.Copy.Guid.GuidHash);
                    if (r < 0) { Last = $"recipes: {Game.PrefabName(s)} has no 4-byte recipe list"; _prefabsDone = true; return 0; }
                    if (r > 0) listed++; else were++;
                }
            _prefabsDone = true;
            written += listed;
            Last = $"recipes: {_defs.Count} of ours in the lists of {_stations.Count} game stations ({listed} entered now, {were} were there)";
        }
        if (!_techsDone)
        {
            int t = Techs();
            if (t >= 0) { written += t; }
        }
        if (Game.IsServer) written += Standing();
        written += Players();
        return written;
    }

    /// <summary>1 = added, 0 = was there, -1 = no such list.</summary>
    static int AppendGuid(Entity entity, string list, int guid)
    {
        Raw.Comp c = Raw.Find(entity, list);
        if (c.Name == null || !c.IsBuffer || c.Size != 4) return -1;
        for (int i = 0; c.Data != null && i < c.Length; i++)
            if (*(int*)(c.Data + (long)i * 4) == guid) return 0;
        byte* slot = Tools.Append(entity, list, out int size, out _);
        if (slot == null || size != 4) return -1;
        *(int*)slot = guid;
        return 1;
    }

    /// <summary>Stations that already stand in the world get the recipes their prefab has got (a placed station keeps its own list).</summary>
    public static int Standing()
    {
        if (_stations.Count == 0) return 0;
        int added = 0;
        foreach (Entity e in Tools.Query(Il2CppType.Of<WorkstationRecipesBuffer>(), Il2CppType.Of<PrefabGUID>()))
        {
            int guid = Tools.GuidOf(e);
            if (!_stations.Contains(guid)) continue;
            foreach (Def d in _defs)
                if (d.E.Stations.Contains(guid) && AppendGuid(e, "WorkstationRecipesBuffer", d.Copy.Guid.GuidHash) > 0) added++;
        }
        if (added > 0) Game.Say($"recipes: {added} entries added to stations standing in the world");
        return added;
    }

    static readonly string[] TechLists = { "TechUnlockRecipeBuffer", "ProgressionBookRecipeElement" };

    /// <summary>Ours into every tech or book list that holds its original. -1 while the game's techs are not there.</summary>
    static int Techs()
    {
        var openers = new Dictionary<int, List<(Entity tech, string list)>>();
        int techs = 0;
        var types = new[] { Il2CppType.Of<TechUnlockRecipeBuffer>(), Il2CppType.Of<ProgressionBookRecipeElement>() };
        for (int k = 0; k < types.Length; k++)
            foreach (Entity e in Prefabs(types[k]))
            {
                Raw.Comp c = Raw.Find(e, TechLists[k]);
                if (c.Data == null || !c.IsBuffer || c.Size != 4) continue;
                techs++;
                for (int i = 0; i < c.Length; i++)
                {
                    int g = *(int*)(c.Data + (long)i * 4);
                    if (!openers.TryGetValue(g, out var who)) openers[g] = who = new List<(Entity, string)>();
                    who.Add((e, TechLists[k]));
                }
            }
        if (techs == 0) return -1;
        _pairs.Clear();
        int added = 0, free = 0, closed = 0;
        foreach (Def d in _defs)
        {
            Raw.Comp data = Raw.Find(d.Copy.Entity, "RecipeData");
            if (data.Data != null && data.Size > 0x14 && data.Data[0x14] != 0) { free++; continue; }   // AlwaysUnlocked: only the station is needed
            if (!openers.TryGetValue(d.Copy.SourceGuid.GuidHash, out var who)) { closed++; continue; }
            foreach ((Entity tech, string list) in who)
            {
                if (AppendGuid(tech, list, d.Copy.Guid.GuidHash) > 0) added++;
                _pairs.Add(new Pair { Tech = Tools.GuidOf(tech), Ours = d.Copy.Guid.GuidHash });
            }
        }
        _techsDone = true;
        Last += $"; techs: {free} need no unlock, {_defs.Count - free - closed} open with the game's recipe they copy ({_pairs.Count} list entries, {added} added now; {techs} techs and books looked at)"
            + (closed > 0 ? $", {closed} have NO tech that opens their original" : "");
        return added;
    }

    static List<Entity> Prefabs(Il2CppSystem.Type type)
    {
        var list = new List<Entity>();
        var builder = new EntityQueryBuilder(Allocator.Temp);
        builder.AddAll(ComponentType.ReadOnly(Il2CppType.Of<Prefab>()));
        builder.AddAll(ComponentType.ReadOnly(type));
        builder.WithOptions(EntityQueryOptions.IncludePrefab | EntityQueryOptions.IncludeDisabled);
        EntityQuery query = Game.EM.CreateEntityQuery(ref builder);
        NativeArray<Entity> found = query.ToEntityArray(Allocator.Temp);
        for (int i = 0; i < found.Length; i++) list.Add(((Entity*)found.m_Buffer)[i]);
        found.Dispose();
        query.Dispose();
        builder.Dispose();
        return list;
    }

    /// <summary>
    /// A player's list of open recipes as it is NOW gets what the techs he has give (the game rebuilds the list only
    /// at the next unlock). Adds only. Returns how many entries were added.
    /// </summary>
    public static int Players()
    {
        if (!_techsDone || _pairs.Count == 0) return 0;
        int added = 0;
        foreach (Entity progression in Tools.Query(Il2CppType.Of<UnlockedProgressionElement>()))
        {
            Raw.Comp have = Raw.Find(progression, "UnlockedProgressionElement");
            if (have.Data == null || !have.IsBuffer) continue;
            var techs = new HashSet<int>();
            for (int i = 0; i < have.Length; i++) techs.Add(*(int*)(have.Data + (long)i * have.Size));
            Raw.Comp list = Raw.Find(progression, "UnlockedRecipeElement");
            if (list.Name == null || !list.IsBuffer || list.Size != 8) continue;
            var present = new HashSet<int>();
            for (int i = 0; list.Data != null && i < list.Length; i++) present.Add(*(int*)(list.Data + (long)i * 8));
            foreach (Pair p in _pairs)
            {
                if (!techs.Contains(p.Tech) || !present.Add(p.Ours)) continue;
                byte* slot = Tools.Append(progression, "UnlockedRecipeElement", out int size, out _);
                if (slot == null || size != 8) break;
                *(int*)slot = p.Ours;
                slot[4] = 1;                       // UserHasRequiredContentFlags
                added++;
            }
        }
        return added;
    }

    /// <summary>For the lab: every recipe of ours as "name: needs -> product @ stations".</summary>
    public static IEnumerable<(Copy copy, Pack.RecipeEntry e)> All()
    {
        Define();
        foreach (Def d in _defs) yield return (d.Copy, d.E);
    }

    /// <summary>For the lab: the first tech whose list holds this recipe of ours (0 = none).</summary>
    public static int TechOf(int ours)
    {
        foreach (Pair p in _pairs) if (p.Ours == ours) return p.Tech;
        return 0;
    }
}
