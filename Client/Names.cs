using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime;
using ProjectM;
using ProjectM.UI;
using Stunlock.Core;
using Stunlock.Localization;
using Unity.Entities;
using UnityEngine;

namespace SwordShield;

/// <summary>
/// Our names, descriptions and icons in the game's interface.
///   the weapons: a record in the managed data registry (ManagedItemData by prefab GUID), the original's with our texts
///               (Blightworks' Names.cs) and (0.2.0) his icons (Client/Assets, Assets.Sprite);
///   the moves:  the managed component AbilityTooltipData of each group copy, which the ability bar and its tooltip read
///               (SpellForge's Identity.cs). A copy shares the original's object, so each gets a fresh one first:
///               writing into the shared one would rename the sword's own Whirlwind.
/// Texts go into the game's localisation table under keys of our own. Tried again on the clock until all is done.
/// </summary>
internal static unsafe class Names
{
    static readonly List<object> Kept = new();
    static readonly HashSet<int> Done = new();
    static IntPtr _itemKeyType;

    public static void Reset()
    {
        Kept.Clear();
        Done.Clear();
        ModsDone.Clear();
        BuffsDone.Clear();
        BuffRecords = 0;
        GroupRecords = 0;
        _itemKeyType = IntPtr.Zero;
    }

    // (0.5.0) the groups' texts and icons come from the weapon file (Catalog.Groups), numbers filled in from it

    /// <summary>Enters what is not entered yet. Returns a line for the log.</summary>
    public static string Apply()
    {
        if (!Game.HasWorld || !Copies.Built) return "names: nothing built";
        int done = 0, wanted = 0;
        string problem = null;
        try
        {
            // the weapons (0.2.0: Sanguine and copper), each from its own sword's record, with his icon
            foreach (Catalog.Weapon w in Catalog.Weapons)
            {
                Copy item = Catalog.ItemOf(w);
                if (item == null || !item.Ok) continue;
                wanted++;
                if (Done.Contains(item.Guid.GuidHash)) { done++; continue; }
                IntPtr registry = Registry();
                if (registry == IntPtr.Zero) { problem ??= "no managed data registry"; continue; }
                if (_itemKeyType == IntPtr.Zero) _itemKeyType = ScanKeyType(registry, item.SourceGuid.GuidHash, "ManagedItemData");
                IntPtr type = _itemKeyType != IntPtr.Zero ? _itemKeyType : Il2CppType.Of<ManagedItemData>().Pointer;
                if (!TryGet(registry, item.SourceGuid.GuidHash, type, out IntPtr found) || found == IntPtr.Zero) { problem ??= $"the {Game.PrefabName(item.SourceGuid)} record is not in the registry yet"; continue; }
                var source = new ManagedItemData(found);
                var data = new ManagedItemData();
                Sprite own = w.Icon != null ? Assets.Sprite(w.Icon) : null;
                if (own == null && w.Icon != null) problem ??= $"{w.Icon}: {Assets.Problem} (the sword's own icon shown)";
                data.Icon = own ?? source.Icon;
                data.Name = new LocalizationKey(Put(item.Name + "/name", w.Name));
                LocalizedStringBuilderBase text = source.Description;
                text.Key = new LocalizationKey(Put(item.Name + "/description", w.Description));
                text.ParameterIndex = 0;
                text.ParameterCount = 0;
                data.Description = text;
                if (Set(registry, item.Guid.GuidHash, type, data.Pointer)) { Kept.Add(data); Done.Add(item.Guid.GuidHash); done++; }
                else problem ??= $"the {w.Name} record could not be written";
            }

            // the moves
            EntityManager em = Game.EM;
            ComponentType tooltip = new ComponentType(Il2CppType.Of<AbilityTooltipData>());
            foreach (Catalog.GroupText g in Catalog.Groups)
            {
                Copy group = Copies.Get(g.Group);
                if (group == null || !group.Ok) continue;
                wanted++;
                if (Done.Contains(group.Guid.GuidHash)) { done++; continue; }
                if (!em.HasComponent(group.Entity, tooltip)) { problem ??= $"{g.Group} has no tooltip record"; continue; }
                AbilityTooltipData own = em.GetComponentObject<AbilityTooltipData>(group.Entity, tooltip);
                AbilityTooltipData source = em.HasComponent(group.Source, tooltip) ? em.GetComponentObject<AbilityTooltipData>(group.Source, tooltip) : null;
                if (own == null && source == null) { problem ??= $"{g.Group}: no tooltip record to start from"; continue; }
                AbilityTooltipData from = own ?? source;
                var fresh = new AbilityTooltipData
                {
                    Name = from.Name,
                    Description = from.Description,
                    Icon = from.Icon,
                    AbilityTooltipTypes = from.AbilityTooltipTypes,
                    SpawnPrefabOnCast = from.SpawnPrefabOnCast
                };
                fresh.Name = new LocalizationKey(Put(g.Group + "/name", g.Name));
                LocalizedStringBuilderBase description = fresh.Description;
                description.Key = new LocalizationKey(Put(g.Group + "/description", g.Description));
                description.ParameterIndex = 0;
                description.ParameterCount = 0;
                fresh.Description = description;
                // (0.2.0) his icon; the game's stand-in (0.1.x) only when his cannot be read
                Sprite mine = g.Icon != null ? Assets.Sprite(g.Icon) : null;
                if (mine != null) fresh.Icon = mine;
                else
                {
                    if (g.Icon != null) problem ??= $"{g.Icon}: {Assets.Problem} (a game icon shown)";
                    if (g.IconFrom != 0 && Game.TryPrefab(g.IconFrom, out Entity iconPrefab) && em.HasComponent(iconPrefab, tooltip))
                    {
                        Sprite icon = em.GetComponentObject<AbilityTooltipData>(iconPrefab, tooltip)?.Icon;
                        if (icon != null) fresh.Icon = icon;
                    }
                }
                em.SetComponentObject(group.Entity, tooltip, fresh);
                Kept.Add(fresh);
                // (0.9.0) the item's tooltip names an ability by the registry's record of its group (FakeTooltip
                // .AddLegendaryItemSpellMod: ManagedAbilityGroupData by the group's GUID), not by the group's own
                // tooltip record: without ours it showed the sword's «Вихрь» over our parry's property
                try
                {
                    IntPtr registry = Registry();
                    if (registry != IntPtr.Zero)
                    {
                        if (_groupKeyType == IntPtr.Zero) _groupKeyType = ScanKeyType(registry, group.SourceGuid.GuidHash, "ManagedAbilityGroupData");
                        IntPtr type = _groupKeyType != IntPtr.Zero ? _groupKeyType : Il2CppType.Of<ManagedAbilityGroupData>().Pointer;
                        var record = new ManagedAbilityGroupData { Name = fresh.Name, Description = fresh.Description, Icon = fresh.Icon };
                        if (Set(registry, group.Guid.GuidHash, type, record.Pointer)) { Kept.Add(record); GroupRecords++; }
                        else problem ??= $"the registry record of {g.Group} could not be written";
                    }
                }
                catch (Exception ex) { problem ??= $"registry record of {g.Group}: {ex.GetType().Name}: {ex.Message}"; }
                Done.Add(group.Guid.GuidHash);
                done++;
            }
        }
        catch (Exception ex) { problem ??= ex.GetType().Name + ": " + ex.Message; }
        string bar = null;
        try { bar = Buffs(); } catch (Exception ex) { bar = $"effects: {ex.GetType().Name}: {ex.Message}"; }
        if (bar != null) problem = problem == null ? bar : bar + "; " + problem;
        string mods = null;
        try { mods = SpellMods(); } catch (Exception ex) { mods = $"properties: {ex.GetType().Name}: {ex.Message}"; }
        return $"names: {done} of {wanted}{(GroupRecords > 0 ? $", {GroupRecords} group records" : "")}{(mods != null ? "; " + mods : "")}{(problem != null ? "; " + problem : "")}";
    }

    public static int BuffRecords;
    static readonly HashSet<int> BuffsDone = new();

    /// <summary>
    /// (0.10.3, his "если навестись на бафф курсором, то не будет описания") Name and description of our effects on
    /// the effect bar. The bar and its tooltip (BuffBarParentSystem, UpdateBottomBarTooltipSystem, decompiled) read
    /// the effect's managed ShowOnBuffBarData: an entry with UseParentNameAndDescription takes name, text and icon
    /// from the AbilityTooltipData of the effect's AbilityOwner - the ability that gave it. Ours is given by the
    /// server with no ability behind it, so that road ends in nothing. Each of our effects gets a record of its own
    /// (a copy shares the original's object) whose entries carry our texts themselves.
    /// </summary>
    static string Buffs()
    {
        int wanted = 0;
        string problem = null;
        EntityManager em = Game.EM;
        ComponentType bar = new ComponentType(Il2CppType.Of<ShowOnBuffBarData>());
        ComponentType tooltip = new ComponentType(Il2CppType.Of<AbilityTooltipData>());
        foreach (Catalog.GroupText g in Catalog.Buffs)
        {
            Copy buff = Copies.Get(g.Group);
            if (buff == null || !buff.Ok) continue;
            wanted++;
            if (BuffsDone.Contains(buff.Guid.GuidHash)) continue;
            if (!em.HasComponent(buff.Entity, bar)) { problem ??= $"{g.Group} has no effect bar record"; continue; }
            ShowOnBuffBarData from = em.GetComponentObject<ShowOnBuffBarData>(buff.Entity, bar);
            if (from == null || from.Entries == null || from.Entries.Count == 0) { problem ??= $"{g.Group}: its effect bar record is empty"; continue; }
            Sprite icon = g.Icon != null ? Assets.Sprite(g.Icon) : null;
            if (icon == null && g.Icon != null) problem ??= $"{g.Icon}: {Assets.Problem} (a game icon shown)";
            if (icon == null && g.IconFrom != 0 && Game.TryPrefab(g.IconFrom, out Entity iconPrefab) && em.HasComponent(iconPrefab, tooltip))
                icon = em.GetComponentObject<AbilityTooltipData>(iconPrefab, tooltip)?.Icon;
            var name = new LocalizationKey(Put(g.Group + "/name", g.Name));
            AssetGuid text = Put(g.Group + "/description", g.Description ?? "");
            var entries = new Il2CppSystem.Collections.Generic.List<ShowOnBuffBarData.Entry>();
            for (int i = 0; i < from.Entries.Count; i++)
            {
                ShowOnBuffBarData.Entry e = from.Entries[i];
                LocalizedStringBuilderBase description = e.Description;
                description.Key = new LocalizationKey(text);
                description.ParameterIndex = 0;
                description.ParameterCount = 0;
                var entry = new ShowOnBuffBarData.Entry
                {
                    Header = name,
                    Description = description,
                    Icon = icon ?? e.Icon,
                    UseParentNameAndDescription = false,
                    HideStacks = e.HideStacks,
                    DisplayLifetime = e.DisplayLifetime,
                    HideLifetimeText = e.HideLifetimeText
                };
                // the entry's Condition (a BlobAssetReference: one pointer) is copied as bytes: the interop's
                // property of that generic struct type cannot be compiled in the game (JitCheck)
                IntPtr field = IL2CPP.GetIl2CppField(IL2CPP.il2cpp_object_get_class(e.Pointer), "Condition");
                if (field != IntPtr.Zero)
                {
                    int at = (int)IL2CPP.il2cpp_field_get_offset(field);
                    *(IntPtr*)((byte*)entry.Pointer + at) = *(IntPtr*)((byte*)e.Pointer + at);
                }
                else problem ??= $"{g.Group}: the entry's Condition field was not found (shown always)";
                entries.Add(entry);
            }
            var fresh = new ShowOnBuffBarData { Entries = entries };
            em.SetComponentObject(buff.Entity, bar, fresh);
            Kept.Add(fresh);
            Kept.Add(entries);
            BuffsDone.Add(buff.Guid.GuidHash);
            BuffRecords++;
        }
        if (wanted == 0) return null;
        return $"effects: {BuffsDone.Count} of {wanted}{(problem != null ? " (" + problem + ")" : "")}";
    }

    public static int GroupRecords;
    static IntPtr _groupKeyType;
    static readonly HashSet<int> ModsDone = new();

    /// <summary>
    /// (0.9.0) Our properties in the client's list of property texts (SpellModCollectionSystem_UI: PrefabGUID ->
    /// SpellModBlob_UI { values, UI values, DescriptionKey @0x10, IsStatic @0x20 }): a copy of the record of the game
    /// property ours starts from, with our text's key in it. The item tooltip (FakeTooltip.AddLegendaryItemSpellMod)
    /// skips a property it does not find here.
    /// </summary>
    static string SpellMods()
    {
        int wanted = 0;
        foreach (Catalog.SpellModDef _ in Catalog.SpellMods) wanted++;
        if (wanted == 0) return null;
        if (ModsDone.Count >= wanted) return $"properties: {ModsDone.Count} of {wanted}";
        var system = Game.World.GetExistingSystemManaged<ProjectM.Shared.SpellModCollectionSystem_UI>();
        if (system == null) return "properties: no SpellModCollectionSystem_UI here";
        var list = system.SpellModCollection;
        foreach (Catalog.SpellModDef m in Catalog.SpellMods)
        {
            if (ModsDone.Contains(m.Guid)) continue;
            if (list.TryGetSpellMod(new PrefabGUID(m.Guid), out _)) { ModsDone.Add(m.Guid); continue; }
            if (!list.TryGetSpellMod(new PrefabGUID(m.From), out var record)) return $"properties: {ModsDone.Count} of {wanted}; the game's list has no {m.From} yet";
            byte* source = *(byte**)&record;
            if (source == null) return $"properties: the record of {m.From} is empty";
            byte* blob = Catalog.CloneBlob(source, out int length);
            if (length < 0x24) return $"properties: the record of {m.From} is {length} bytes";
            AssetGuid key = Put(m.Name + "/text", m.Text);
            *(AssetGuid*)(blob + 0x10) = key;
            *(byte**)&record = blob;
            list.Register(new PrefabGUID(m.Guid), record);
            ModsDone.Add(m.Guid);
        }
        return $"properties: {ModsDone.Count} of {wanted}";
    }

    public static bool AllDone => Done.Count >= Catalog.Weapons.Length + System.Linq.Enumerable.Count(Catalog.Groups);

    // ------------------------------------------------------------------ localisation

    static AssetGuid Put(string id, string text)
    {
        var parts = new int[4];
        for (int i = 0; i < 4; i++)
        {
            uint h = 2166136261;
            foreach (char c in "SwordShield/" + i + "/" + id) { h ^= c; h *= 16777619; }
            parts[i] = (int)h;
        }
        var key = new AssetGuid(parts[0], parts[1], parts[2], parts[3]);
        var strings = Localization._LocalizedStrings;
        if (strings != null)
        {
            if (strings.ContainsKey(key)) strings[key] = text;
            else strings.Add(key, text);
        }
        return key;
    }

    // ------------------------------------------------------------------ the registry (Blightworks / SpellForge access)

    static IntPtr Registry()
    {
        ManagedDataSystem system = Game.World.GetExistingSystemManaged<ManagedDataSystem>();
        if (system == null) return IntPtr.Zero;
        IntPtr field = IL2CPP.GetIl2CppField(IL2CPP.il2cpp_object_get_class(system.Pointer), "_ManagedDataLookupMap");
        return field == IntPtr.Zero ? IntPtr.Zero : *(IntPtr*)((byte*)system.Pointer + IL2CPP.il2cpp_field_get_offset(field));
    }

    static bool TryGet(IntPtr dictionary, int guid, IntPtr type, out IntPtr value)
    {
        value = IntPtr.Zero;
        IntPtr method = IL2CPP.il2cpp_class_get_method_from_name(IL2CPP.il2cpp_object_get_class(dictionary), "TryGetValue", 2);
        if (method == IntPtr.Zero) return false;
        byte* key = stackalloc byte[16];
        *(long*)key = 0;
        *(int*)key = guid;
        *(IntPtr*)(key + 8) = type;
        IntPtr found = IntPtr.Zero, exception = IntPtr.Zero;
        void** arguments = stackalloc void*[2];
        arguments[0] = key;
        arguments[1] = &found;
        IntPtr result = IL2CPP.il2cpp_runtime_invoke(method, dictionary, arguments, ref exception);
        if (exception != IntPtr.Zero || result == IntPtr.Zero) return false;
        value = found;
        return *(bool*)IL2CPP.il2cpp_object_unbox(result);
    }

    static bool Set(IntPtr dictionary, int guid, IntPtr type, IntPtr value)
    {
        IntPtr method = IL2CPP.il2cpp_class_get_method_from_name(IL2CPP.il2cpp_object_get_class(dictionary), "set_Item", 2);
        if (method == IntPtr.Zero) return false;
        byte* key = stackalloc byte[16];
        *(long*)key = 0;
        *(int*)key = guid;
        *(IntPtr*)(key + 8) = type;
        IntPtr exception = IntPtr.Zero;
        void** arguments = stackalloc void*[2];
        arguments[0] = key;
        arguments[1] = (void*)value;
        IL2CPP.il2cpp_runtime_invoke(method, dictionary, arguments, ref exception);
        return exception == IntPtr.Zero;
    }

    static IntPtr ScanKeyType(IntPtr registry, int guid, string className)
    {
        try
        {
            IntPtr klass = IL2CPP.il2cpp_object_get_class(registry);
            IntPtr entriesField = IL2CPP.GetIl2CppField(klass, "_entries"), countField = IL2CPP.GetIl2CppField(klass, "_count");
            if (entriesField == IntPtr.Zero || countField == IntPtr.Zero) return IntPtr.Zero;
            IntPtr entries = *(IntPtr*)((byte*)registry + IL2CPP.il2cpp_field_get_offset(entriesField));
            int count = *(int*)((byte*)registry + IL2CPP.il2cpp_field_get_offset(countField));
            long length = entries == IntPtr.Zero ? 0 : *(long*)((byte*)entries + 0x18);
            if (entries == IntPtr.Zero || count <= 0 || count > length || count >= 2000000) return IntPtr.Zero;
            byte* first = (byte*)entries + 0x20;
            for (int i = 0; i < count; i++)
            {
                byte* e = first + (long)i * 0x20;
                if (*(int*)e < 0 || *(int*)(e + 8) != guid) continue;
                IntPtr keyType = *(IntPtr*)(e + 0x10), value = *(IntPtr*)(e + 0x18);
                if (keyType == IntPtr.Zero || value == IntPtr.Zero) continue;
                string name = System.Runtime.InteropServices.Marshal.PtrToStringAnsi(IL2CPP.il2cpp_class_get_name(IL2CPP.il2cpp_object_get_class(value)));
                if (name == className) return keyType;
            }
        }
        catch (Exception) { }
        return IntPtr.Zero;
    }
}
