using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime;
using ProjectM;
using Stunlock.Core;
using Unity.Collections;
using Unity.Entities;

namespace SwordShield;

/// <summary>
/// The game does NOT send an item's GUID when it tells a client what lies in an inventory: it sends the item's
/// NUMBER in a list of all items (NetworkSync.WriteItemPrefabGUID / ReadItemPrefabGUID, 21 bits; the list is the
/// singleton ItemKeyLookup { NativeList&lt;PrefabGUID&gt; Items; NativeHashMap&lt;PrefabGUID,int&gt; ItemToIndex },
/// kept sorted by GUID by BuildItemKeyLookupSystem). A GUID the server does not find is sent as number 0, and a
/// client turns a number into Items[number]. Our copies were in neither list, so on 2026-11-23/24, the first
/// evening in the real game, EVERY thing our stations made was shown as item number 0, a "shattered" legendary axe
/// (the lowest GUID of all items), while the thing itself was right (a weapon taken in the hand worked).
///
/// So our items are entered here, on the server AND in the client, the way the game's own system enters an item:
/// added to the list, the list sorted by GUID, every item's number written to the map. Both sides hold the same
/// set, so both get the same numbers; a later run of the game's system sorts the same way and changes nothing.
/// Consequence: a client WITHOUT the client part now reads wrong numbers for the game's own items too (they shift),
/// so the client part is a must for everyone on the server. The game itself checks the two lists against each
/// other when a player joins and writes "ItemsLookup Count/Hashcode Mismatch" to the client's Player.log.
/// </summary>
internal static unsafe class ItemKeys
{
    static string _last = "item numbers: not looked at yet";
    public static string Last => _last;

    /// <summary>Makes sure every item of ours has its number. Returns how many were entered now; -1 when the list is not there yet.</summary>
    public static int Ensure()
    {
        if (!Game.HasWorld || !Copies.Built) { _last = "item numbers: nothing built"; return -1; }
        // (for the self-test only: shows that its check fails when the numbers are not entered, as in the real game on 2026-11-23)
        if (Environment.GetEnvironmentVariable("BLIGHTWORKS_NO_ITEMKEYS") == "1") { _last = "item numbers: NOT entered, switched off for a test"; return -1; }
        try
        {
            if (!TryLookup(out Raw.Comp c, out string why)) { _last = "item numbers: " + why; return -1; }
            if (c.Size != sizeof(ItemKeyLookup)) { _last = $"item numbers: the list's component is {c.Size} bytes, expected {sizeof(ItemKeyLookup)}; left alone"; return -1; }
            ItemKeyLookup lookup = *(ItemKeyLookup*)c.Data;
            NativeList<PrefabGUID> items = lookup.Items;
            NativeHashMap<PrefabGUID, int> numbers = lookup.ItemToIndex;
            if (!items.IsCreated || !numbers.IsCreated) { _last = "item numbers: the game's list is not made yet"; return -1; }

            byte* list = *(byte**)c.Data;               // UnsafeList: element pointer at 0, length at 8, capacity at 12
            int length = *(int*)(list + 8);
            int* at = *(int**)list;
            // (an empty list is one the game has not filled yet: ours go in after the game's, so that the room it made is known)
            if (length == 0 || at == null) { _last = "item numbers: the game has not filled its list yet"; return -1; }
            var have = new HashSet<int>();
            bool sorted = true;
            for (int i = 0; i < length; i++)
            {
                have.Add(at[i]);
                if (i > 0 && at[i - 1] >= at[i]) sorted = false;
            }
            if (!sorted) { _last = $"item numbers: the game's list of {length} items is not in rising order of GUID as expected; left alone"; return -1; }

            var missing = new List<int>();
            int ours = 0, wrong = 0;
            foreach (Copy copy in Copies.All)
            {
                if (!copy.Ok || Raw.Find(copy.Entity, "ItemData").Name == null) continue;
                ours++;
                if (!have.Contains(copy.Guid.GuidHash)) { missing.Add(copy.Guid.GuidHash); continue; }
                if (!numbers.TryGetValue(copy.Guid, out int number) || number < 0 || number >= length || at[number] != copy.Guid.GuidHash) wrong++;
            }
            if (missing.Count == 0 && wrong == 0)
            {
                _last = $"item numbers: all {ours} of our items have theirs (the list holds {length} items)";
                return 0;
            }

            bool trace = Environment.GetEnvironmentVariable("BLIGHTWORKS_TRACE_ITEMKEYS") == "1";
            if (trace) Game.Log.LogInfo($"item numbers trace: list at {(long)list:X}, elements at {(long)at:X}, length {length}, capacity {*(int*)(list + 12)}, allocator {*(ushort*)(list + 16)}:{*(ushort*)(list + 18)}; {missing.Count} to add; map handle {*(long*)(c.Data + 8):X}");
            // The list's own Add, called from here, takes the server down (seen in the lab, 2026-11-24). The game
            // makes the list with room to spare (1083 items in room for 2048), so ours are written into that room
            // and the length is set; when there is not room enough, nothing is done and the log says so.
            int capacity = *(int*)(list + 12);
            if (length + missing.Count > capacity)
            {
                // (seen in the lab while the game is still filling its list: room for 16, 7 in it; a second later 1083 in room for 2048)
                _last = $"item numbers: NOT entered yet: the game's list has room for {capacity} items and holds {length}, {missing.Count} of ours do not fit; tried again until they do (if this line stays, our items are shown wrongly in inventories)";
                return -1;
            }
            for (int i = 0; i < missing.Count; i++) at[length + i] = missing[i];
            *(int*)(list + 8) = length + missing.Count;
            if (trace) Game.Log.LogInfo("item numbers trace: all written");
            length = *(int*)(list + 8);
            at = *(int**)list;
            if (length != have.Count + missing.Count) { _last = $"item numbers: the list holds {length} items after adding {missing.Count} to {have.Count}; PROBLEM"; return -1; }
            var all = new int[length];
            for (int i = 0; i < length; i++) all[i] = at[i];
            Array.Sort(all);                            // rising order of the GUID as a signed number, the game's order (checked above)
            for (int i = 0; i < length; i++) at[i] = all[i];
            if (trace) Game.Log.LogInfo("item numbers trace: sorted, numbering");
            for (int i = 0; i < length; i++) numbers[new PrefabGUID(all[i])] = i;
            if (trace) Game.Log.LogInfo("item numbers trace: numbered");

            int low = int.MaxValue, high = -1;
            foreach (int guid in missing)
            {
                int number = Array.BinarySearch(all, guid);
                if (number < low) low = number;
                if (number > high) high = number;
            }
            _last = $"item numbers: {missing.Count} of our {ours} items entered now ({wrong} had a wrong number); the list holds {length} items, ours got numbers between {low} and {high}; item number 0 is {Game.PrefabName(all[0])}";
            return missing.Count + wrong;
        }
        catch (Exception ex)
        {
            _last = $"item numbers: FAILED: {ex.GetType().Name}: {ex.Message}";
            return -1;
        }
    }

    /// <summary>For the self-test: the number the server would send for an item, and the item a client would read from it.</summary>
    public static bool TryNumber(int guid, out int number, out int back, out int count)
    {
        number = back = count = 0;
        if (!TryLookup(out Raw.Comp c, out _) || c.Size != sizeof(ItemKeyLookup)) return false;
        ItemKeyLookup lookup = *(ItemKeyLookup*)c.Data;
        byte* list = *(byte**)c.Data;
        count = *(int*)(list + 8);
        int* at = *(int**)list;
        // (the game's writer starts from 0 and keeps it when the item is not found)
        if (!lookup.ItemToIndex.TryGetValue(new PrefabGUID(guid), out number)) number = 0;
        back = number >= 0 && number < count ? at[number] : 0;
        return true;
    }

    static bool TryLookup(out Raw.Comp c, out string why)
    {
        c = default;
        why = null;
        EntityManager em = Game.EM;
        var builder = new EntityQueryBuilder(Allocator.Temp);
        builder.AddAll(ComponentType.ReadOnly(Il2CppType.Of<ItemKeyLookup>()));
        builder.WithOptions(EntityQueryOptions.IncludeSystems | EntityQueryOptions.IncludePrefab | EntityQueryOptions.IncludeDisabledEntities);
        EntityQuery query = em.CreateEntityQuery(ref builder);
        builder.Dispose();
        NativeArray<Entity> found = query.ToEntityArray(Allocator.Temp);
        try
        {
            if (found.Length == 0) { why = "the game's list is not in this world yet"; return false; }
            if (found.Length > 1) { why = $"{found.Length} lists found, expected one; left alone"; return false; }
            c = Raw.Find(((Entity*)found.m_Buffer)[0], "ItemKeyLookup");
        }
        finally { found.Dispose(); query.Dispose(); }
        if (c.Data == null || *(byte**)c.Data == null) { why = "the game's list is empty-handed (no data yet)"; return false; }
        return true;
    }
}
