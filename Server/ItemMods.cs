using System.Collections.Generic;
using ProjectM;
using Stunlock.Core;
using Unity.Collections;
using Unity.Entities;

namespace SwordShield;

/// <summary>
/// (0.9.1, his screenshot of 2026-12-12: «Костяной страж» still showed «Напитанное иллюзиями» under «Парирование»)
/// A legendary item keeps what was rolled for it when it was made: a weapon given before 0.9.0 holds the infusion of
/// the ancestral roll and nothing for E. The properties of ours are fixed, not a matter of luck, so the server writes
/// them into every such item that holds something else: LegendaryItemSpellModSetComponent, AbilityMods0 @0x48 and
/// AbilityMods1 @0x90, each = SyncId, 8 x { PrefabGUID Id, float Power } from @4, byte Count @0x44. The three rolled
/// stats (StatMods @0) stay as they are.
/// </summary>
internal static unsafe class ItemMods
{
    static EntityQuery _items;
    static bool _query;
    public static string Last = "";

    /// <summary>Returns how many items were rewritten now.</summary>
    public static int Ensure()
    {
        var wanted = new Dictionary<int, int[]>();
        foreach (KeyValuePair<string, List<string>> pair in Catalog.FixedAbilityMods)
        {
            Copy item = Copies.Get(pair.Key);
            if (item == null || !item.Ok) continue;
            var ids = new int[pair.Value.Count];
            for (int i = 0; i < ids.Length; i++)
                foreach (Catalog.SpellModDef m in Catalog.SpellMods) if (m.Name == pair.Value[i]) ids[i] = m.Guid;
            wanted[item.Guid.GuidHash] = ids;
        }
        if (wanted.Count == 0) return 0;
        if (!_query)
        {
            _items = Game.EM.CreateEntityQuery(new[] { ComponentType.ReadOnly<ProjectM.Shared.LegendaryItemSpellModSetComponent>(), ComponentType.ReadOnly<PrefabGUID>() });
            _query = true;
        }
        int found = 0, fixedNow = 0;
        var had = new List<string>();
        NativeArray<Entity> items = _items.ToEntityArray(Allocator.Temp);
        try
        {
            for (int n = 0; n < items.Length; n++)
            {
                if (!wanted.TryGetValue(Tools.GuidOf(items[n]), out int[] ids)) continue;
                found++;
                Raw.Comp look = Raw.Find(items[n], "LegendaryItemSpellModSetComponent");
                if (look.Data == null || look.Size < 0xd8) continue;
                bool right = true;
                for (int i = 0; i < ids.Length && i < 2; i++)
                {
                    byte* set = look.Data + 0x48 + i * 0x48;
                    right &= ids[i] != 0 && set[0x44] == 1 && *(int*)(set + 4) == ids[i];
                }
                if (right) continue;
                Raw.Comp c = Raw.Find(items[n], "LegendaryItemSpellModSetComponent", true);
                if (c.Data == null) continue;
                for (int i = 0; i < ids.Length && i < 2; i++)
                {
                    if (ids[i] == 0) continue;
                    byte* set = c.Data + 0x48 + i * 0x48;
                    if (had.Count < 6) had.Add(set[0x44] == 0 ? "nothing" : Game.PrefabName(*(int*)(set + 4)));
                    for (int b = 4; b < 0x44; b++) set[b] = 0;
                    *(int*)(set + 4) = ids[i];
                    *(float*)(set + 8) = 1.25f;   // what the game itself writes for a unique's fixed property (seen on fresh items)
                    set[0x44] = 1;
                }
                fixedNow++;
            }
        }
        finally { items.Dispose(); }
        Last = $"items with fixed properties: {found} in the world, {fixedNow} rewritten now{(had.Count > 0 ? " (they held: " + string.Join(", ", had) + ")" : "")}";
        return fixedNow;
    }
}
