using System;
using System.Collections;
using System.Reflection;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using BepInEx.Unity.IL2CPP.Utils.Collections;
using HarmonyLib;
using ProjectM;
using ProjectM.Gameplay.WarEvents;
using ProjectM.Physics;
using ProjectM.Scripting;
using Unity.Entities;
using UnityEngine;
using VampireCommandFramework;

namespace SwordShield;

/// <summary>
/// SERVER side of «Меч и щит»: a new weapon made of copies of the game's own prefabs under new GUIDs (Shared/Catalog.cs):
/// LMB a three-hit sword combo timed to his own animations, Q a parry, E a shield strike with a barrier.
/// The game client needs SwordShieldClient.dll: it has to hold the same copies, and it plays the animations.
/// A world in which the weapon has existed needs this mod to load (the weapon is saved under our GUID).
/// The start-up is Blightworks' (built in front of the save load, registers, scripts, item numbers).
/// </summary>
[BepInPlugin("local.swordshield", ModInfo.NAME, ModInfo.VERSION)]
[BepInDependency("gg.deca.VampireCommandFramework")]
public class Plugin : BasePlugin
{
    Harmony _harmony;

    public override void Load()
    {
        Game.Log = Log;
        Game.IsServer = true;
        if (Application.productName != "VRisingServer")
        {
            Log.LogInfo($"{ModInfo.NAME}: this is the server part and this is not a dedicated server; staying idle.");
            return;
        }
        Catalog.Define();
        _harmony = new Harmony("local.swordshield");
        _harmony.PatchAll(Assembly.GetExecutingAssembly());
        CommandRegistry.RegisterAll();
        Log.LogInfo($"{ModInfo.NAME} {ModInfo.VERSION} (server) loaded: {Copies.Defs.Count} copies planned.");
    }

    public override bool Unload()
    {
        _harmony?.UnpatchSelf();
        return true;
    }
}

internal static class Server
{
    static ServerScriptMapper _scriptMapper;
    public static ServerGameManager Manager => _scriptMapper.GetServerGameManager();
    public static bool Ready { get; private set; }

    static bool _started;
    static MonoBehaviour _host;
    static int _earlyReported, _waitNotes;

    /// <summary>Builds the copies BEFORE the game reads the save (a weapon in a save is "an instance of our GUID").</summary>
    internal static void BuildEarly(World world)
    {
        if (Copies.Built || world == null || !world.IsCreated) return;
        try
        {
            if (!Game.HasWorld) Game.Attach(world);
            string waiting = Copies.NotReady();
            if (waiting != null)
            {
                if (_waitNotes++ % 600 == 0) Game.Say("waiting in front of the save load: " + waiting);
                return;
            }
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Copies.Build();
            int written = Registers.Ensure(out int known);
            int scripts = Scripts.Register(out int scripted, out string problem);
            ItemKeys.Ensure();
            try { Recipes.Ensure(); Game.Say(Recipes.Last); } catch (Exception ex) { Game.Log.LogError($"{ModInfo.NAME}: recipes: {ex}"); }
            Game.Say($"built before the save is read in {watch.ElapsedMilliseconds} ms; registers: {written} entered, {known} already known; scripts: {scripts} table entries for {scripted} copies{(problem != null ? "; PROBLEM: " + problem : "")}; {ItemKeys.Last}");
        }
        catch (Exception ex)
        {
            if (_earlyReported++ < 3) Game.Log.LogError($"{ModInfo.NAME}: building before the save is read failed: {ex}");
        }
    }

    internal static void TryInitialize()
    {
        if (_started) return;
        World world = WorldUtility.FindServerWorld(false);
        if (world == null || !world.IsCreated) return;
        _started = true;
        if (!Game.HasWorld) Game.Attach(world);
        _scriptMapper = world.GetExistingSystemManaged<ServerScriptMapper>();
        StartCoroutine(Run());
    }

    static IEnumerator Run()
    {
        float waited = 0f;
        while (!Copies.Built && Copies.NotReady() != null && waited < 300f)
        {
            waited += Time.deltaTime;
            yield return null;
        }

        bool ok = false;
        try
        {
            if (!Copies.Built && Copies.NotReady() != null) Game.Log.LogError($"{ModInfo.NAME}: nothing built: {Copies.NotReady()}");
            else
            {
                if (!Copies.Built) { Copies.Build(); Game.Log.LogWarning($"{ModInfo.NAME}: the copies were built AFTER the world was up (the hook in front of the save load did not run)."); }
                int written = Registers.Ensure(out int known);
                int scripts = Scripts.Register(out int scripted, out string problem);
                int numbered = ItemKeys.Ensure();
                if (numbered > 0) Game.Log.LogWarning($"{ModInfo.NAME}: {numbered} item numbers had to be entered AFTER the save was read.");
                var made = new System.Collections.Generic.List<string>();
                foreach (Catalog.Weapon w in Catalog.Weapons) { Copy c = Catalog.ItemOf(w); made.Add($"{w.Key} {(c != null && c.Ok ? "ready" : "NOT made")}"); ok |= c != null && c.Ok; }
                try { int r = Recipes.Ensure(); Game.Say($"{Recipes.Last}{(r > 0 ? $"; {r} entries written at world up" : "")}"); } catch (Exception ex) { Game.Log.LogError($"{ModInfo.NAME}: recipes: {ex}"); }
                string mods = null;
                try { mods = Catalog.RegisterSpellMods(); } catch (Exception ex) { mods = $"properties: PROBLEM {ex.GetType().Name}: {ex.Message}"; }
                if (mods != null) Game.Say(mods);
                Game.Say($"world up: registers {written} entered now, {known} were still known; scripts {scripts} table entries for {scripted} copies{(problem != null ? "; PROBLEM: " + problem : "")}; weapons: {string.Join(", ", made)}.");
            }
        }
        catch (Exception ex) { Game.Log.LogError($"{ModInfo.NAME}: start-up failed: {ex}"); }
        Ready = ok;
        if (!ok) yield break;

        try { ItemMods.Ensure(); Game.Say(ItemMods.Last); } catch (Exception ex) { Game.Log.LogError($"{ModInfo.NAME}: fixed properties of items: {ex}"); }
        Reflect.Define();
        StartCoroutine(Reflect.Loop());
        Game.Say($"projectiles are sent back by {Reflect.EffectCount} effects of the weapon file");
        Returns.Define();
        StartCoroutine(Returns.Loop());
        Game.Say($"{Returns.RuleCount} projectiles of the weapon files come back to their thrower after a hit");
        string test = Environment.GetEnvironmentVariable("SWORDSHIELD_SELFTEST");
        Reflect.Lab = !string.IsNullOrEmpty(test);
        Returns.Lab = Reflect.Lab;
        if (!string.IsNullOrEmpty(test)) StartCoroutine(Guarded(SelfTest.Run(test)));

        // the clock: the game's registers and item list are looked at now and then (a late refill drops our entries)
        while (true)
        {
            yield return new WaitForSeconds(10f);
            try
            {
                int written = Registers.Ensure(out _);
                if (written > 0) Game.Log.LogWarning($"{ModInfo.NAME}: {written} of our entries had left the game's registers and were entered again.");
                if (ItemMods.Ensure() > 0) Game.Say(ItemMods.Last);
                Recipes.Ensure();
                if (ItemKeys.Ensure() > 0) Game.Log.LogWarning($"{ModInfo.NAME}: {ItemKeys.Last} (they had left the game's list while the server ran).");
            }
            catch (Exception ex)
            {
                if (_earlyReported++ < 10) Game.Log.LogError($"{ModInfo.NAME}: the clock threw: {ex}");
            }
        }
    }

    static IEnumerator Guarded(IEnumerator steps)
    {
        while (true)
        {
            bool more;
            try { more = steps.MoveNext(); }
            catch (Exception ex) { Game.Log.LogError($"SSTEST threw: {ex}"); break; }
            if (!more) break;
            yield return steps.Current;
        }
        Game.Log.LogInfo("SSTEST === end");
    }

    public static Coroutine StartCoroutine(IEnumerator routine)
    {
        if (_host == null)
        {
            var go = new GameObject(ModInfo.NAME);
            _host = go.AddComponent<IgnorePhysicsDebugSystem>();
            UnityEngine.Object.DontDestroyOnLoad(go);
        }
        return _host.StartCoroutine(routine.WrapToIl2Cpp());
    }
}

/// <summary>In front of the system that reads the save (a function of its own; the hook SpellForge and Blightworks use).</summary>
[HarmonyPatch(typeof(LoadPersistenceSystemV2), nameof(LoadPersistenceSystemV2.OnUpdate))]
internal static class BeforeSaveLoadPatch
{
    [HarmonyPrefix]
    static void Prefix(LoadPersistenceSystemV2 __instance)
    {
        if (Copies.Built) return;
        try { Server.BuildEarly(__instance.World); }
        catch (Exception) { /* reported inside */ }
    }
}

/// <summary>The server world exists once the game registers its war events; that is the cue for the rest.</summary>
[HarmonyPatch]
internal static class InitializationPatch
{
    [HarmonyPatch(typeof(WarEventRegistrySystem), nameof(WarEventRegistrySystem.RegisterWarEventEntities))]
    [HarmonyPostfix]
    static void Postfix()
    {
        try { Server.TryInitialize(); }
        catch (Exception ex) { Game.Log.LogError($"{ModInfo.NAME}: initialization failed: {ex}"); }
    }
}
