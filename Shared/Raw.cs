using System;
using System.Collections.Generic;
using Stunlock.Core;
using Unity.Collections;
using Unity.Entities;

namespace SwordShield;

/// <summary>
/// Reads and edits an entity's component data as plain bytes, at the sizes the GAME keeps.
///
/// Why not the generated C# structs: several of them are shorter than the game's (see the notes in
/// ServantWorkers/Ecs.cs), and a spell prefab has dozens of component types we never listed. Taking the
/// size of every type from the game's own table makes any component readable, known to us or not.
///
/// The table access is what Unity.Entities.TypeManager.GetTypeInfo does in this build (decompiled):
///   GetTypeInfoPointer() + (typeIndex &amp; 0x3fff) * 0x60, and a buffer type has bit 0x4000000 set.
/// Inside a record: TypeIndex at 0x00, SizeInChunk 0x04, ElementSize 0x08, Category 0x2c, TypeSize 0x58.
/// Every use checks that the record found carries the type index asked for.
/// </summary>
internal static unsafe class Raw
{
    const int RecordSize = 0x60;
    const int IndexMask = 0x3fff;
    const int BufferFlag = 0x4000000;

    internal struct Comp
    {
        public TypeIndex Type;
        public string Name;
        public bool IsBuffer;
        public int Size;      // bytes of the component, or of one buffer element
        public int Length;    // buffer length; 1 for a component
        public byte* Data;    // null when there is nothing to read (tags, shared and managed components)
        public string Note;   // why Data is null

        public int Bytes => Data == null ? 0 : Size * Length;
    }

    static EntityManager EM => Game.EM;

    /// <summary>Every component of an entity with a pointer to its data. The pointers are valid until the next structural change.</summary>
    public static List<Comp> Components(Entity entity, bool writable = false)
    {
        var list = new List<Comp>();
        // (an entity that is gone has no components; asking the game for them would throw)
        if (entity.Index == 0 || !EM.Exists(entity)) return list;
        NativeArray<ComponentType> types = EM.GetComponentTypes(entity, Allocator.Temp);
        byte* table = (byte*)TypeManager.GetTypeInfoPointer();
        try
        {
            for (int i = 0; i < types.Length; i++)
            {
                TypeIndex type = types[i].TypeIndex;
                int value = type.Value;
                byte* record = table + (long)(value & IndexMask) * RecordSize;
                var c = new Comp { Type = type, IsBuffer = (value & BufferFlag) != 0, Name = TypeName(type) };

                if (*(int*)record != value) { c.Note = $"type table mismatch ({*(int*)record:X8} for {value:X8})"; list.Add(c); continue; }
                if (TypeManager.IsSharedComponentType(type)) { c.Note = "shared"; list.Add(c); continue; }
                if (TypeManager.IsManagedComponent(type)) { c.Note = "managed"; list.Add(c); continue; }
                if (TypeManager.IsChunkComponent(type)) { c.Note = "chunk"; list.Add(c); continue; }

                if (c.IsBuffer)
                {
                    c.Size = *(int*)(record + 0x08);
                    c.Length = EM.GetBufferLength(entity, type);
                    if (c.Length > 0 && c.Size > 0)
                        c.Data = (byte*)(writable ? EM.GetBufferRawRW(entity, type) : EM.GetBufferRawRO(entity, type));
                    else c.Note = "empty";
                }
                else
                {
                    c.Size = *(int*)(record + 0x58);
                    c.Length = 1;
                    if (TypeManager.IsZeroSized(type) || c.Size <= 0) { c.Note = "tag"; c.Size = 0; }
                    else c.Data = (byte*)(writable ? EM.GetComponentDataRawRW(entity, type) : EM.GetComponentDataRawRO(entity, type));
                }
                list.Add(c);
            }
        }
        finally { types.Dispose(); }
        return list;
    }

    /// <summary>Bytes of a component, or of one element of a buffer, as the game's type table holds it; 0 when the table does not agree.</summary>
    public static int SizeOf(TypeIndex type)
    {
        int value = type.Value;
        byte* record = (byte*)TypeManager.GetTypeInfoPointer() + (long)(value & IndexMask) * RecordSize;
        if (*(int*)record != value) return 0;
        return (value & BufferFlag) != 0 ? *(int*)(record + 0x08) : *(int*)(record + 0x58);
    }

    static readonly Dictionary<int, string> _names = new();

    public static string TypeName(TypeIndex type)
    {
        if (_names.TryGetValue(type.Value, out string known)) return known;
        string name = $"type {type.Value:X8}";
        try
        {
            Il2CppSystem.Type t = TypeManager.GetType(type);
            if (t != null) name = t.Name;
        }
        catch (Exception) { /* keep the numeric form */ }
        _names[type.Value] = name;
        return name;
    }

    /// <summary>One component by its type name, or a Comp with Data == null.</summary>
    public static Comp Find(Entity entity, string typeName, bool writable = false)
    {
        // Write access is asked for the ONE component wanted, not for all of them: asking marks a component as
        // changed for every entity of the same chunk, and the game has systems that react to such marks.
        foreach (Comp c in Components(entity, false))
        {
            if (c.Name != typeName) continue;
            if (!writable || c.Data == null) return c;
            Comp w = c;
            w.Data = c.IsBuffer ? (byte*)EM.GetBufferRawRW(entity, c.Type) : (byte*)EM.GetComponentDataRawRW(entity, c.Type);
            return w;
        }
        return default;
    }

    /// <summary>The hash codes of every registered prefab GUID, for telling a GUID from any other number.</summary>
    public static HashSet<int> AllPrefabGuids()
    {
        var set = new HashSet<int>();
        NativeArray<PrefabGUID> keys = Game.Lookup.GuidToEntityMap.GetKeyArray(Allocator.Temp);
        try
        {
            int* p = (int*)keys.m_Buffer;
            for (int i = 0; i < keys.Length; i++) set.Add(p[i]);
        }
        finally { keys.Dispose(); }
        set.Remove(0);
        return set;
    }

    internal struct Ref
    {
        public string Component;
        public int Index;     // buffer element, 0 for a component
        public int Offset;    // inside the component / element
        public int Guid;
    }

    /// <summary>
    /// Every 4-byte value in the entity's data that equals a registered prefab GUID. GUIDs are 32-bit hashes, so
    /// another number matching one by chance is rare (about one in 200 000 values scanned), but not impossible:
    /// the result is a lead to read, not a proof. The entity's own PrefabGUID component is left out.
    /// </summary>
    public static List<Ref> PrefabReferences(Entity entity, HashSet<int> known)
    {
        var refs = new List<Ref>();
        foreach (Comp c in Components(entity))
        {
            if (c.Data == null || c.Name == "PrefabGUID") continue;
            for (int e = 0; e < c.Length; e++)
            {
                byte* element = c.Data + (long)e * c.Size;
                for (int o = 0; o + 4 <= c.Size; o += 4)
                {
                    int v = *(int*)(element + o);
                    if (v != 0 && known.Contains(v)) refs.Add(new Ref { Component = c.Name, Index = e, Offset = o, Guid = v });
                }
            }
        }
        return refs;
    }

    /// <summary>Replaces every 4-byte value found in <paramref name="map"/> (old GUID -> new GUID) in the entity's data. Returns what was changed.</summary>
    public static List<Ref> ReplaceGuids(Entity entity, Dictionary<int, int> map)
    {
        var changed = new List<Ref>();
        foreach (Comp c in Components(entity, writable: true))
        {
            if (c.Data == null || c.Name == "PrefabGUID") continue;
            for (int e = 0; e < c.Length; e++)
            {
                byte* element = c.Data + (long)e * c.Size;
                for (int o = 0; o + 4 <= c.Size; o += 4)
                {
                    int* slot = (int*)(element + o);
                    if (*slot != 0 && map.TryGetValue(*slot, out int replacement))
                    {
                        changed.Add(new Ref { Component = c.Name, Index = e, Offset = o, Guid = *slot });
                        *slot = replacement;
                    }
                }
            }
        }
        return changed;
    }

    /// <summary>A checksum of all readable data of an entity, to see afterwards that nothing in it was touched.</summary>
    public static ulong Checksum(Entity entity)
    {
        ulong h = 1469598103934665603UL;
        foreach (Comp c in Components(entity))
        {
            foreach (char ch in c.Name) { h ^= ch; h *= 1099511628211UL; }
            int n = c.Bytes;
            for (int i = 0; i < n; i++) { h ^= c.Data[i]; h *= 1099511628211UL; }
        }
        return h;
    }

    public static bool TryReadInt(Entity entity, string typeName, int offset, out int value, int element = 0)
    {
        value = 0;
        Comp c = Find(entity, typeName);
        if (c.Data == null || element >= c.Length || offset + 4 > c.Size) return false;
        value = *(int*)(c.Data + (long)element * c.Size + offset);
        return true;
    }

    public static bool TryReadFloat(Entity entity, string typeName, int offset, out float value, int element = 0)
    {
        value = 0f;
        Comp c = Find(entity, typeName);
        if (c.Data == null || element >= c.Length || offset + 4 > c.Size) return false;
        value = *(float*)(c.Data + (long)element * c.Size + offset);
        return true;
    }

    public static bool TryWriteInt(Entity entity, string typeName, int offset, int value, int element = 0)
    {
        Comp c = Find(entity, typeName, writable: true);
        if (c.Data == null || element >= c.Length || offset + 4 > c.Size) return false;
        *(int*)(c.Data + (long)element * c.Size + offset) = value;
        return true;
    }

    public static bool TryWriteFloat(Entity entity, string typeName, int offset, float value, int element = 0)
    {
        Comp c = Find(entity, typeName, writable: true);
        if (c.Data == null || element >= c.Length || offset + 4 > c.Size) return false;
        *(float*)(c.Data + (long)element * c.Size + offset) = value;
        return true;
    }
}
