using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using ProjectM;
using Stunlock.Core;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace SwordShield;

/// <summary>
/// (0.12.0) The recipes in the lab (SWORDSHIELD_SELFTEST=recipes for these checks alone): every recipe is a recipe
/// the game knows with the needs and the product of the weapon file, stands in the list of its game station, opens
/// with the game's recipe it copies; real crafts on stations of the game put up here (the game's own crafting code
/// makes the weapon, an ancestral one gets its rolled properties); a station that stood before gets the recipes.
/// A player's own list of open recipes is NOT looked at here (no player in this lab).
/// </summary>
internal static unsafe partial class SelfTest
{
    static string Pairs(Entity e, string buffer)
    {
        Raw.Comp c = Raw.Find(e, buffer);
        if (c.Data == null || !c.IsBuffer) return "none";
        var parts = new List<string>();
        for (int i = 0; i < c.Length; i++) parts.Add($"{Game.PrefabName(*(int*)(c.Data + (long)i * c.Size))} x{*(int*)(c.Data + (long)i * c.Size + 4)}");
        return string.Join(", ", parts);
    }

    static bool Lists(Entity e, string buffer, int guid)
    {
        Raw.Comp c = Raw.Find(e, buffer);
        for (int i = 0; c.Data != null && c.IsBuffer && i < c.Length; i++) if (*(int*)(c.Data + (long)i * c.Size) == guid) return true;
        return false;
    }

    /// <summary>A craft at the end of a station's queue with no player (mods/Blightworks SelfTest.Queue, castle-and-craft-facts).</summary>
    static string QueueCraft(Entity station, PrefabGUID recipe, int material, int amount)
    {
        byte* item = Tools.Append(station, "QueuedWorkstationCraftActionItems", out int itemSize, out int itemIndex);
        if (item == null || itemSize < 0x14) return "the station has no list of craft materials";
        *(int*)(item + 0xc) = material;
        *(int*)(item + 0x10) = amount;
        byte* entry = Tools.Append(station, "QueuedWorkstationCraftAction", out int size, out _);
        if (entry == null || size < 0x1c) return "the station has no craft queue";
        *(int*)(entry + 8) = recipe.GuidHash;
        *(int*)(entry + 0x14) = itemIndex;
        *(int*)(entry + 0x18) = 1;
        Raw.Comp owner = Raw.Find(station, "InventoryOwner", writable: true);
        if (owner.Data != null && owner.Size >= 2) owner.Data[1] = 1;
        return null;
    }

    static List<(int guid, int amount)> PairList(Entity e, string buffer)
    {
        var list = new List<(int, int)>();
        Raw.Comp c = Raw.Find(e, buffer);
        for (int i = 0; c.Data != null && c.IsBuffer && i < c.Length; i++) list.Add((*(int*)(c.Data + (long)i * c.Size), *(int*)(c.Data + (long)i * c.Size + 4)));
        return list;
    }

    static List<int> GuidList(Entity e, string buffer)
    {
        var list = new List<int>();
        Raw.Comp c = Raw.Find(e, buffer);
        for (int i = 0; c.Data != null && c.IsBuffer && i < c.Length; i++) list.Add(*(int*)(c.Data + (long)i * c.Size));
        return list;
    }

    static bool Flag(Entity e, string component, int offset)
    {
        Raw.Comp d = Raw.Find(e, component);
        return d.Data != null && d.Size > offset && d.Data[offset] != 0;
    }

    static bool RolledItem(Entity item)
    {
        Raw.Comp sets = Raw.Find(item, "LegendaryItemSpellModSetComponent");
        return sets.Data != null && sets.Size >= 0xd8 && sets.Data[0x44] > 0;
    }

    static IEnumerator RecipesStep()
    {
        Line("--- recipes");
        Recipes.Ensure();
        Line(Recipes.Last);
        var all = Recipes.All().ToList();
        Check(all.Count == 20, $"{all.Count} recipes of the weapon files (9 sword-and-shield, 11 throwing axes)");
        GameDataSystem data = Game.Data;
        var recipeMap = data.RecipeHashLookupMap;
        int right = 0, free = 0, byTech = 0;
        var wrong = new List<string>();
        foreach ((Copy copy, Pack.RecipeEntry e) in all)
        {
            Copy gives = Copies.Get(e.Gives);
            string wantNeeds = string.Join(", ", e.Needs.Select(n => $"{Game.PrefabName(n.Ours != null ? Copies.Get(n.Ours).Guid.GuidHash : n.Game)} x{n.Amount}"));
            string needs = Pairs(copy.Entity, "RecipeRequirementBuffer"), outs = Pairs(copy.Entity, "RecipeOutputBuffer");
            bool known = recipeMap.ContainsKey(copy.Guid);
            bool listed = e.Stations.All(s => Game.TryPrefab(s, out Entity st) && Lists(st, "WorkstationRecipesBuffer", copy.Guid.GuidHash));
            bool always = Flag(copy.Entity, "RecipeData", 0x14), sameFlag = always == Flag(copy.Source, "RecipeData", 0x14);
            int tech = Recipes.TechOf(copy.Guid.GuidHash);
            bool opens = always || tech != 0;
            if (always) free++; else if (tech != 0) byTech++;
            bool ok = gives != null && needs == wantNeeds && outs == $"{Game.PrefabName(gives.Guid.GuidHash)} x1" && known && listed && sameFlag && opens;
            if (ok) right++; else wrong.Add($"{copy.Name}: needs [{needs}] (file: [{wantNeeds}]), gives [{outs}], in the register {known}, in its stations {listed}, flag as the original {sameFlag}, opens {opens}");
            Line($"   {copy.Name} @ {string.Join(" + ", e.Stations.Select(s => Game.PrefabName(s)))}: {needs} -> {outs}; {(always ? "needs no unlock" : tech != 0 ? "opens with " + Game.PrefabName(tech) : "NO TECH")}");
        }
        Check(right == all.Count, $"{right} of {all.Count} recipes: needs and product as the file says, known to the game's recipe register, in the list of their game station, 'always unlocked' as the original; {free} need no unlock, {byTech} open with a game tech{(wrong.Count > 0 ? "; WRONG: " + string.Join(" | ", wrong) : "")}");

        // ---- real crafts on the game's own stations
        var crafts = new (string recipe, int station, float seconds)[]
        {
            ("SS_Recipe_SwordShield_T03", -1107784271, 30f), ("TA_Recipe_ThrowingAxes_T01", -1107784271, 4f), ("TA_Recipe_ThrowingAxes_T04", -1107784271, 4f),
            ("SS_Recipe_SwordShield_T06", -1840926436, 4f), ("TA_Recipe_ThrowingAxes_Ancestral_T06", -1840926436, 4f),
            ("SS_Recipe_SwordShield_Ancestral_T08", -437790980, 10f), ("TA_Recipe_ThrowingAxes_Unique_T08", -437790980, 10f),
        };
        var stations = new Dictionary<int, Entity>();
        int at = 0;
        foreach (int s in crafts.Select(c => c.station).Distinct())
        {
            stations[s] = Tools.Place(new PrefabGUID(s), Site + new float3(20f + 4f * at++, 0f, 12f));
        }
        yield return new WaitForSeconds(1f);
        foreach (KeyValuePair<int, Entity> s in stations) Tools.Wake(s.Value);
        foreach ((string name, int stationGuid, float seconds) in crafts)
        {
            Copy recipe = Copies.Get(name);
            Entity station = stations[stationGuid];
            if (recipe == null || !recipe.Ok || !Tools.TryInventory(station, out Entity inventory)) { Check(false, $"craft {name}: recipe made {recipe != null && recipe.Ok}, station {Game.PrefabName(stationGuid)} with an inventory {Tools.Exists(station)}"); continue; }
            List<(int guid, int amount)> needs = PairList(recipe.Entity, "RecipeRequirementBuffer");
            int first = needs.Count > 0 ? needs[0].guid : 0, firstAmount = needs.Count > 0 ? needs[0].amount : 0;
            string stock = null;
            foreach ((int guid, int n) in needs)
            {
                AddItemResponse r = Server.Manager.TryAddInventoryItem(inventory, new PrefabGUID(guid), n);
                if (r.Result != AddItemResult.Success_Complete) stock = $"{Game.PrefabName(guid)}: {r.Result}";
            }
            int product = Copies.Get(Catalog.TagOf(recipe).Entry.Recipe.Gives).Guid.GuidHash;
            bool listed = Lists(station, "WorkstationRecipesBuffer", recipe.Guid.GuidHash);
            string queued = QueueCraft(station, recipe.Guid, first, firstAmount);
            float waited = 0f;
            while (waited < seconds + 20f && Tools.Count(inventory, new PrefabGUID(product)) == 0) { yield return new WaitForSeconds(0.25f); waited += 0.25f; }
            List<Tools.Slot> made = Tools.Slots(inventory).Where(s => s.Item == product).ToList();
            string left = Tools.Contents(inventory);
            bool relic = name.Contains("Ancestral") || name.Contains("Unique");
            string rolled = "";
            bool rolledOk = true;
            if (relic && made.Count == 1 && Tools.Exists(made[0].Instance))
            {
                float w = 0f;
                while (w < 5f && !RolledItem(made[0].Instance)) { yield return new WaitForSeconds(0.25f); w += 0.25f; }
                rolledOk = RolledItem(made[0].Instance);
                rolled = $"; the game rolled its properties: {rolledOk} ({w:0.0} s after)";
            }
            Check(stock == null && queued == null && listed && made.Count == 1 && rolledOk,
                $"craft {name} on a {Game.PrefabName(stationGuid)} put up here (its list holds the recipe: {listed}): after {waited:0.0} s (recipe time {seconds:0} s) the station holds {left} (a craft queued with no player takes no materials: the game takes them when a player starts the craft){rolled}{(stock != null ? "; STOCK " + stock : "")}{(queued != null ? "; QUEUE " + queued : "")}");
            foreach (Tools.Slot s in Tools.Slots(inventory)) Server.Manager.TryRemoveInventoryItem(inventory, new PrefabGUID(s.Item), s.Amount);
        }

        // ---- a station that stood before the mod: its own list without ours gets them at the next look
        Entity bench = stations[-1107784271];
        List<int> whole = GuidList(bench, "WorkstationRecipesBuffer");
        List<int> keep = whole.Where(g => !Copies.IsOurs(g)).ToList();
        int before = whole.Count;
        Copies.SetGuids(bench, "WorkstationRecipesBuffer", keep);
        int stripped = keep.Count;
        int added = Recipes.Standing();
        int now = GuidList(bench, "WorkstationRecipesBuffer").Count;
        int wanted = all.Count(r => r.e.Stations.Contains(-1107784271));
        Check(before == stripped + wanted && added >= wanted && now == before,
            $"a simple workbench whose own list was cut back to the game's {stripped} recipes got ours again: {added} entries added, {now} now ({wanted} of ours belong there, {before} before the cut)");
        foreach (KeyValuePair<int, Entity> s in stations) if (Tools.Exists(s.Value)) ProjectM.Shared.DestroyUtility.Destroy(EM, s.Value, DestroyDebugReason.None, "", 0);
    }
}
