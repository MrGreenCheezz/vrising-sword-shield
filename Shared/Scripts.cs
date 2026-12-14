using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using ProjectM.Scripting;

namespace SwordShield;

/// <summary>
/// Gives every copy the SCRIPTS of its original.
///
/// Much of what a prefab does is data, and that comes along with a copy. The rest is script code: what happens
/// when the thing appears, every frame, when it goes, on a gameplay event, at the stages of a cast. The game
/// finds those functions BY PREFAB GUID (ServerScriptMapper.CallSpawnFuncs(Entity, PrefabGUID) and its siblings
/// look the GUID up in GameFunction._SortedFunctions), and it fills those tables once, for its own prefabs, when
/// they are loaded (RegisterBaseClasses). A copy has a new GUID, so nothing was ever called for it: the illusion a
/// dash leaves never went away (seen in the self-test of 2026-11-22, the dummy was still there after 5 s), and
/// whatever else those 44 scripted prefabs do in code did not happen.
///
/// The tables are plain dictionaries "prefab GUID -> functions", so the entry of the original is entered again
/// under the copy's GUID. The script mapper has about fifteen such tables of different generic types; they are
/// walked with the runtime's own reflection, which does not care about the type arguments:
///   mapper fields of class GameFunction`1            -> its _SortedFunctions
///   mapper fields of class GenericGameFunction`1     -> _GameFunctions (function hash -> GameFunction`1) -> each one's _SortedFunctions
/// The same code serves the server's mapper and the client's.
/// </summary>
internal static unsafe class Scripts
{
    const int FieldIsStatic = 0x10;

    /// <summary>Registers the scripts for all copies built so far. Returns how many table entries were made (or were there already).</summary>
    public static int Register(out int scripted, out string problem)
    {
        scripted = 0;
        problem = null;
        var pairs = new List<(int Source, int Copy)>();
        foreach (Copy copy in Copies.All)
            if (copy.Ok) pairs.Add((copy.SourceGuid.GuidHash, copy.Guid.GuidHash));
        if (pairs.Count == 0 || !Game.HasWorld) return 0;

        var withScripts = new HashSet<int>();
        int entries = 0;
        try
        {
            foreach (IntPtr mapper in Mappers())
                foreach (IntPtr table in Tables(mapper))
                    foreach ((int source, int copy) in pairs)
                    {
                        if (!TryGet(table, source, out IntPtr functions) || functions == IntPtr.Zero) continue;
                        if (!Set(table, copy, functions)) { problem ??= "an entry could not be written"; continue; }
                        withScripts.Add(copy);
                        entries++;
                    }
        }
        catch (Exception ex) { problem = ex.Message; }
        scripted = withScripts.Count;
        return entries;
    }

    /// <summary>For the self-test: of the given copy and its source, how many tables know the source, and how many of those also know the copy.</summary>
    public static void Compare(int source, int copy, out int known, out int same)
    {
        known = same = 0;
        foreach (IntPtr mapper in Mappers())
            foreach (IntPtr table in Tables(mapper))
            {
                if (!TryGet(table, source, out IntPtr a) || a == IntPtr.Zero) continue;
                known++;
                if (TryGet(table, copy, out IntPtr b) && b == a) same++;
            }
    }

    static List<IntPtr> Mappers()
    {
        var mappers = new List<IntPtr>();
        ServerScriptMapper server = Game.World.GetExistingSystemManaged<ServerScriptMapper>();
        if (server != null) mappers.Add(server.Pointer);
        ClientScriptMapper client = Game.World.GetExistingSystemManaged<ClientScriptMapper>();
        if (client != null) mappers.Add(client.Pointer);
        return mappers;
    }

    /// <summary>Every "prefab GUID -> functions" dictionary of a script mapper.</summary>
    static List<IntPtr> Tables(IntPtr mapper)
    {
        var tables = new List<IntPtr>();
        IntPtr klass = IL2CPP.il2cpp_object_get_class(mapper);
        IntPtr iterator = IntPtr.Zero;
        IntPtr field;
        while ((field = IL2CPP.il2cpp_class_get_fields(klass, ref iterator)) != IntPtr.Zero)
        {
            if ((IL2CPP.il2cpp_field_get_flags(field) & FieldIsStatic) != 0) continue;
            IntPtr fieldClass = IL2CPP.il2cpp_class_from_type(IL2CPP.il2cpp_field_get_type(field));
            if (fieldClass == IntPtr.Zero) continue;
            string name = Marshal.PtrToStringAnsi(IL2CPP.il2cpp_class_get_name(fieldClass));
            if (name != "GameFunction`1" && name != "GenericGameFunction`1") continue;
            IntPtr value = *(IntPtr*)((byte*)mapper + IL2CPP.il2cpp_field_get_offset(field));
            if (value == IntPtr.Zero) continue;

            if (name == "GameFunction`1") AddSorted(value, tables);
            else
                foreach (IntPtr inner in Values(FieldObject(value, "_GameFunctions"))) AddSorted(inner, tables);
        }
        return tables;
    }

    static void AddSorted(IntPtr gameFunction, List<IntPtr> tables)
    {
        IntPtr sorted = FieldObject(gameFunction, "_SortedFunctions");
        if (sorted != IntPtr.Zero) tables.Add(sorted);
    }

    static IntPtr FieldObject(IntPtr obj, string fieldName)
    {
        if (obj == IntPtr.Zero) return IntPtr.Zero;
        IntPtr field = IL2CPP.GetIl2CppField(IL2CPP.il2cpp_object_get_class(obj), fieldName);
        return field == IntPtr.Zero ? IntPtr.Zero : *(IntPtr*)((byte*)obj + IL2CPP.il2cpp_field_get_offset(field));
    }

    /// <summary>
    /// The values of a Dictionary&lt;int, reference&gt;, read from its entries array
    /// (entry: int hashCode, int next, int key, reference value at 0x10; 0x18 bytes; a free entry has hashCode -1).
    /// </summary>
    static List<IntPtr> Values(IntPtr dictionary)
    {
        var values = new List<IntPtr>();
        if (dictionary == IntPtr.Zero) return values;
        IntPtr klass = IL2CPP.il2cpp_object_get_class(dictionary);
        IntPtr entriesField = IL2CPP.GetIl2CppField(klass, "_entries"), countField = IL2CPP.GetIl2CppField(klass, "_count");
        if (entriesField == IntPtr.Zero || countField == IntPtr.Zero) return values;
        IntPtr entries = *(IntPtr*)((byte*)dictionary + IL2CPP.il2cpp_field_get_offset(entriesField));
        int count = *(int*)((byte*)dictionary + IL2CPP.il2cpp_field_get_offset(countField));
        if (entries == IntPtr.Zero || count <= 0) return values;
        long length = *(long*)((byte*)entries + 0x18);
        if (count > length || count > 100000) return values;
        byte* first = (byte*)entries + 0x20;
        for (int i = 0; i < count; i++)
        {
            byte* entry = first + (long)i * 0x18;
            if (*(int*)entry < 0) continue;
            IntPtr value = *(IntPtr*)(entry + 0x10);
            if (value != IntPtr.Zero) values.Add(value);
        }
        return values;
    }

    static bool TryGet(IntPtr dictionary, int key, out IntPtr value)
    {
        value = IntPtr.Zero;
        IntPtr method = IL2CPP.il2cpp_class_get_method_from_name(IL2CPP.il2cpp_object_get_class(dictionary), "TryGetValue", 2);
        if (method == IntPtr.Zero) return false;
        IntPtr found = IntPtr.Zero, exception = IntPtr.Zero;
        void** arguments = stackalloc void*[2];
        arguments[0] = &key;
        arguments[1] = &found;
        IntPtr result = IL2CPP.il2cpp_runtime_invoke(method, dictionary, arguments, ref exception);
        if (exception != IntPtr.Zero || result == IntPtr.Zero) return false;
        value = found;
        return *(bool*)IL2CPP.il2cpp_object_unbox(result);
    }

    static bool Set(IntPtr dictionary, int key, IntPtr value)
    {
        IntPtr method = IL2CPP.il2cpp_class_get_method_from_name(IL2CPP.il2cpp_object_get_class(dictionary), "set_Item", 2);
        if (method == IntPtr.Zero) return false;
        IntPtr exception = IntPtr.Zero;
        void** arguments = stackalloc void*[2];
        arguments[0] = &key;
        arguments[1] = (void*)value;        // a reference is passed as the object itself
        IL2CPP.il2cpp_runtime_invoke(method, dictionary, arguments, ref exception);
        return exception == IntPtr.Zero;
    }
}
