using System;
using BepInEx.Logging;
using ProjectM;
using Stunlock.Core;
using Unity.Entities;

namespace SwordShield;

internal static class ModInfo
{
    public const string NAME = "SwordShield";
    public const string VERSION = "0.12.0";
}

/// <summary>The world the mod works in (the server's world, or on a client the world of the current session) and its prefab registry.</summary>
internal static class Game
{
    public static ManualLogSource Log;
    /// <summary>True in the server part.</summary>
    public static bool IsServer;
    /// <summary>True when the client part runs inside a test server (the lab).</summary>
    public static bool Lab;
    /// <summary>Lab, with the server part in the same test server: the client part makes nothing and only watches (tools/run-test.ps1 -ClientWatch).</summary>
    public static bool LabWatch;
    public static World World { get; private set; }
    public static EntityManager EM => World.EntityManager;
    public static PrefabCollectionSystem Prefabs { get; private set; }
    public static PrefabLookupMap Lookup => Prefabs._PrefabLookupMap;
    public static bool HasWorld => World != null && World.IsCreated && Prefabs != null;

    /// <summary>The game's own registers of items, recipes and blueprints (null until the world has the system).</summary>
    public static GameDataSystem Data
    {
        get
        {
            try { return HasWorld ? World.GetExistingSystemManaged<GameDataSystem>() : null; }
            catch (Exception) { return null; }
        }
    }

    public static void Attach(World world)
    {
        World = world;
        Prefabs = world.GetExistingSystemManaged<PrefabCollectionSystem>();
    }

    public static void Detach()
    {
        World = null;
        Prefabs = null;
    }

    public static void Say(string line) => Log.LogInfo(ModInfo.NAME + ": " + line);

    public static string PrefabName(PrefabGUID guid)
    {
        try
        {
            if (Lookup.TryGetName(guid, out string name) && !string.IsNullOrEmpty(name)) return name;
        }
        catch (Exception) { /* fall through to the numeric form */ }
        return $"Prefab({guid.GuidHash})";
    }

    public static string PrefabName(int guid) => guid == 0 ? "-" : PrefabName(new PrefabGUID(guid));

    public static bool TryPrefab(PrefabGUID guid, out Entity prefab)
    {
        prefab = Entity.Null;
        return guid.GuidHash != 0 && Lookup.TryGetValueWithoutLogging(guid, out prefab);
    }

    public static bool TryPrefab(int guid, out Entity prefab) => TryPrefab(new PrefabGUID(guid), out prefab);
}
