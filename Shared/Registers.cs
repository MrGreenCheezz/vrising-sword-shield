using System;
using System.Collections.Generic;
using ProjectM;
using Stunlock.Core;

namespace SwordShield;

/// <summary>
/// The game keeps its own registers of items, recipes, blueprints and drop tables (hash maps of GameDataSystem),
/// filled once from the prefabs it loaded; RegisterItems() and its siblings do NOT pick up a copy made later.
/// Measured in the lab (mods/CraftLab, 2026-11-23): without an entry the game's item code answers "item does not
/// exist", a queued craft of an unknown recipe makes the crafting system throw every frame, and Bloodcraft fails
/// to start because GameDataSystem.RegisterRecipes reads a second table, _OriginalRecipeDurations, for every
/// recipe it knows. So every copy is entered by hand, the way the game enters its own (the maps' set_Item).
///
/// The interop structs are a few bytes shorter than the game's (ItemData 44 of 48, RecipeData 23 of 24,
/// BlueprintData 61 of 64); the missing tails are padding, the by-value write worked in the lab.
/// </summary>
internal static unsafe class Registers
{
    enum Kind : byte { Unknown, None, Item, Recipe, Blueprint, Drops }
    static readonly Dictionary<Copy, Kind> Kinds = new();
    public static string LastCounts { get; private set; } = "";

    /// <summary>Which register a copy belongs in is told by what it carries; looked at once per copy.</summary>
    static Kind KindOf(Copy c)
    {
        if (Kinds.TryGetValue(c, out Kind known)) return known;
        Kind kind = Kind.None;
        foreach (Raw.Comp comp in Raw.Components(c.Entity))
        {
            if (comp.Name == "ItemData") { kind = Kind.Item; break; }
            if (comp.Name == "RecipeData") { kind = Kind.Recipe; break; }
            if (comp.Name == "BlueprintData") { kind = Kind.Blueprint; break; }
            if (comp.Name == "DropTableData") { kind = Kind.Drops; break; }
        }
        Kinds[c] = kind;
        return kind;
    }

    public static void Reset() => Kinds.Clear();

    /// <summary>Enters every copy that is missing. Returns how many were written; -1 when the registers are not there yet.</summary>
    public static int Ensure(out int known)
    {
        known = 0;
        GameDataSystem data = Game.Data;
        if (data == null || !Copies.Built) return -1;
        int written = 0, items = 0, recipes = 0, blueprints = 0, drops = 0;
        const int Padding = 256;
        byte* scratch = stackalloc byte[Padding];
        var itemMap = data.ItemHashLookupMap;
        var recipeMap = data.RecipeHashLookupMap;
        var blueprintMap = data.BlueprintHashLookupMap;
        var dropMap = data.DropTableDataHashLookupMap;
        if (!itemMap.IsCreated || !recipeMap.IsCreated || !blueprintMap.IsCreated || !dropMap.IsCreated) return -1;

        foreach (Copy c in Copies.All)
        {
            if (!c.Ok) continue;
            new Span<byte>(scratch, Padding).Clear();
            switch (KindOf(c))
            {
                case Kind.Item:
                    items++;
                    if (itemMap.TryGetValue(c.Guid, out *(ItemData*)scratch)) { known++; break; }
                    if (Take(c, "ItemData", scratch, sizeof(ItemData))) { itemMap[c.Guid] = *(ItemData*)scratch; written++; }
                    break;
                case Kind.Recipe:
                    recipes++;
                    if (recipeMap.TryGetValue(c.Guid, out *(RecipeData*)scratch)) { known++; break; }
                    if (Take(c, "RecipeData", scratch, sizeof(RecipeData)))
                    {
                        recipeMap[c.Guid] = *(RecipeData*)scratch;
                        Durations(data, c.Guid, *(float*)(scratch + 0xc));
                        written++;
                    }
                    break;
                case Kind.Blueprint:
                    blueprints++;
                    if (blueprintMap.TryGetValue(c.Guid, out *(BlueprintData*)scratch)) { known++; break; }
                    if (Take(c, "BlueprintData", scratch, sizeof(BlueprintData))) { blueprintMap[c.Guid] = *(BlueprintData*)scratch; written++; }
                    break;
                case Kind.Drops:
                    drops++;
                    if (dropMap.TryGetValue(c.Guid, out *(DropTableData*)scratch)) { known++; break; }
                    if (Take(c, "DropTableData", scratch, sizeof(DropTableData))) { dropMap[c.Guid] = *(DropTableData*)scratch; written++; }
                    break;
            }
        }
        LastCounts = $"{items} items, {recipes} recipes, {blueprints} blueprints, {drops} drop tables";
        return written;
    }

    /// <summary>How many of our copies belong in one of the registers.</summary>
    public static int Wanted()
    {
        int n = 0;
        foreach (Copy c in Copies.All)
            if (c.Ok && KindOf(c) != Kind.None) n++;
        return n;
    }

    static bool Take(Copy c, string component, byte* into, int size)
    {
        Raw.Comp from = Raw.Find(c.Entity, component);
        if (from.Data == null) return false;
        Buffer.MemoryCopy(from.Data, into, size, Math.Min(size, from.Size));
        return true;
    }

    static void Durations(GameDataSystem data, PrefabGUID recipe, float seconds)
    {
        try
        {
            var durations = data._OriginalRecipeDurations;
            if (durations.IsCreated) durations[recipe] = seconds;
        }
        catch (Exception) { /* a client has no use for this table */ }
    }
}
