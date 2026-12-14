using System;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using ProjectM;
using Unity.Entities;
using UnityEngine;

namespace SwordShield;

/// <summary>
/// CLIENT side of «Меч и щит». The server's weapon and moves are copies of the game's prefabs under new GUIDs; a client
/// creates what the server sends from its OWN registry, so it needs the same copies (Shared/, the same code as the
/// server). Besides: names and icons (Names.cs), his animations on every vampire that holds the weapon and the shield
/// on its left arm (Anim/). Goes into the game client's BepInEx\plugins, never on the server; every player on a server
/// with the weapon needs it (the item numbers of the game's own items shift by ours, as with Blightworks).
/// The session handling is Blightworks' (SpellForgeClient's before it).
/// </summary>
[BepInPlugin("local.swordshield.client", "SwordShieldClient", ModInfo.VERSION)]
public class Plugin : BasePlugin
{
    internal static ConfigEntry<bool> Enabled, Animations, ShowShield, Stance;
    internal static ConfigEntry<float> ShieldSize, ShieldTurn, ShieldOut, ShieldAlong;
    internal static ConfigEntry<bool> StuckAxe;
    internal static ConfigEntry<float> StuckAxeHeight, StuckAxeOut, StuckAxeSide, StuckAxeTilt, StuckAxeSpin, StuckAxeBury, StuckAxeSize;
    internal static ConfigEntry<bool> StuckAxeBladeOut;
    internal static ConfigEntry<KeyCode> WorkshopKey;
    internal static ConfigFile Settings;
    Harmony _harmony;

    public override void Load()
    {
        Game.Log = Log;
        // (SWORDSHIELD_CLIENT_LAB=1 is for the lab only: the client part alone inside a test server, to see offline
        //  that the copies are made from the client's hooks and that the shield's mesh and paint can be built)
        bool lab = Environment.GetEnvironmentVariable("SWORDSHIELD_CLIENT_LAB") == "1";
        Game.Lab = lab && Application.productName == "VRisingServer";
        if (Application.productName == "VRisingServer" && !lab)
        {
            Log.LogInfo("SwordShieldClient: this is the client part and this is a dedicated server; staying idle.");
            return;
        }
        Enabled = Config.Bind("General", "Enabled", true,
            "Делать копии «Меча и щита» в каждой игровой сессии. Выключить, если игра ведёт себя странно; тогда на сервере с этим оружием его не будет видно.");
        Animations = Config.Bind("Look", "Animations", true,
            "Свои анимации ударов, парирования и удара щитом (у тебя и у других игроков с этим оружием). false — играются анимации меча самой игры.");
        Stance = Config.Bind("Look", "Stance", true,
            "Своя стойка левой руки со щитом, пока не идёт удар (стоя и на ходу): рука держит щит так же, как в твоих анимациях. false — рука как у игры с мечом. Меняется на ходу.");
        ShowShield = Config.Bind("Look", "Shield", true, "Щит у того, кто держит «Меч и щит»: часть модели оружия, игра сама вешает его на левую кисть. false — только меч.");
        // (0.3.0) the shield is a part of the weapon's model (WeaponModel); the file is read again while the game runs and
        // the shields on hands take a change within 2 s (a weapon put on later gets it anyway)
        ShieldSize = Config.Bind("Shield", "Size", 1.0f, "Размер щита: 1 — высотой в две длины предплечья (около 0,63 м). Меняется на ходу: сохрани файл, щит станет другим за 2 секунды.");
        ShieldTurn = Config.Bind("Shield", "Turn", 0f, "Повернуть щит вокруг его лицевой оси, в градусах (если верх щита смотрит не туда). Меняется на ходу.");
        ShieldOut = Config.Bind("Shield", "Out", 0f, "Сдвинуть щит от тыльной стороны кисти наружу (+) или к руке (-), в сантиметрах. Меняется на ходу.");
        ShieldAlong = Config.Bind("Shield", "Along", 0f, "Сдвинуть щит вдоль кисти: к пальцам (+) или к локтю (-), в сантиметрах. Меняется на ходу.");
        WorkshopKey = Config.Bind("Workshop", "Key", KeyCode.KeypadMultiply,
            "Открыть / закрыть мастерскую: выбрать щит, кость, сдвиг, поворот и высоту на своём персонаже и сохранить (Num * по умолчанию: игра не занимает клавиши цифрового блока). None — выключить.");
        // (0.11.1) the axe of «Зазубренный бросок» seen in the creature it sits in
        StuckAxe = Config.Bind("StuckAxe", "Show", true, "Показывать топор, застрявший в цели после «Зазубренного броска» (модель топора самой игры). Все числа ниже меняются на ходу: сохрани файл.");
        StuckAxeHeight = Config.Bind("StuckAxe", "Height", 125f, "Высота топора над землёй у цели, в сантиметрах.");
        StuckAxeOut = Config.Bind("StuckAxe", "Out", 25f, "Сдвиг топора вперёд от середины цели (туда, куда она смотрит), в сантиметрах.");
        StuckAxeSide = Config.Bind("StuckAxe", "Side", 0f, "Сдвиг топора вбок от середины цели, в сантиметрах.");
        StuckAxeTilt = Config.Bind("StuckAxe", "Tilt", 40f, "На сколько градусов рукоять задрана вверх (0 — торчит ровно вперёд).");
        StuckAxeSpin = Config.Bind("StuckAxe", "Spin", 0f, "Поворот топора вокруг собственной оси, в градусах.");
        StuckAxeBury = Config.Bind("StuckAxe", "Bury", 15f, "На сколько процентов длины топор утоплен лезвием в цель.");
        StuckAxeBladeOut = Config.Bind("StuckAxe", "BladeOut", false, "Развернуть топор другим концом (если в цели торчит лезвие, а не рукоять).");
        StuckAxeSize = Config.Bind("StuckAxe", "Size", 1f, "Размер топора в цели: 1 — как в руке.");
        Settings = Config;
        Placement.Bind(Config);
        if (!Enabled.Value)
        {
            Log.LogInfo("SwordShieldClient: switched off in the config.");
            return;
        }

        Catalog.Define();
        AddComponent<SwordShieldDriver>();
        _harmony = new Harmony("local.swordshield.client");
        string[] hooks = { nameof(PrefabsRegisteredPatch), nameof(SessionWorldPatch), nameof(FrameClockPatch), nameof(SessionEndPatch), nameof(VampireIkPatch), nameof(WeaponModelPatch), nameof(WorkshopClickPatch), nameof(WorkshopClickGameplayPatch) };
        int placed = 0;
        foreach (string name in hooks)
        {
            try
            {
                Type patch = Assembly.GetExecutingAssembly().GetType("SwordShield." + name, true);
                _harmony.CreateClassProcessor(patch).Patch();
                placed++;
            }
            catch (Exception ex)
            {
                Log.LogWarning($"SwordShieldClient: hook {name} could not be placed: {ex.GetType().Name}: {ex.Message}");
            }
        }
        Log.LogInfo($"SwordShieldClient {ModInfo.VERSION} loaded, {placed} of {hooks.Length} hooks placed; {Copies.Defs.Count} copies are built when a game session registers its prefabs; animations {(Animations.Value ? "on" : "off")}, shield {(ShowShield.Value ? "on" : "off")}.");
    }

    public override bool Unload()
    {
        _harmony?.UnpatchSelf();
        return true;
    }
}

/// <summary>Our own MonoBehaviour: Update before the Animators (casts), LateUpdate after them (a model whose IK handler did not run).</summary>
public class SwordShieldDriver : MonoBehaviour
{
    public SwordShieldDriver(IntPtr ptr) : base(ptr) { }

    float _nextLook;
    DateTime _seen;

    public void Update()
    {
        Reread();
        if (Lab.Pending != null && Time.frameCount >= Lab.PendingFrame) Lab.RunPending();
        try { Workshop.Tick(); }
        catch (Exception ex) { Game.Log.LogWarning($"SwordShieldClient: the workshop failed: {ex.Message}"); }
        if (!Plugin.Animations.Value) return;
        try { Stage.Tick(); }
        catch (Exception ex) { Game.Log.LogWarning($"SwordShieldClient: the frame's look failed: {ex.Message}"); }
    }

    /// <summary>(0.2.0) The config file read again when it changed on disk (the shield's size and turn, while playing).</summary>
    void Reread()
    {
        float now = Time.realtimeSinceStartup;
        if (now < _nextLook || Plugin.Settings == null) return;
        _nextLook = now + 2f;
        try
        {
            DateTime at = System.IO.File.GetLastWriteTimeUtc(Plugin.Settings.ConfigFilePath);
            if (_seen == default) { _seen = at; return; }
            if (at == _seen) return;
            _seen = at;
            Plugin.Settings.Reload();
            WeaponModel.Refresh();
            Workshop.ConfigRead();
            Stage.Log($"config read again: shield size {Plugin.ShieldSize.Value}, turn {Plugin.ShieldTurn.Value}, out {Plugin.ShieldOut.Value} cm, along {Plugin.ShieldAlong.Value} cm; animations {Plugin.Animations.Value}, stance {Plugin.Stance.Value}, shield {Plugin.ShowShield.Value}");
        }
        catch (Exception ex) { Game.Log.LogWarning($"SwordShieldClient: reading the config again failed: {ex.Message}"); }
    }

    /// <summary>(0.4.0) The workshop's window (Unity's immediate GUI).</summary>
    public void OnGUI()
    {
        try { Workshop.Draw(); }
        catch (Exception ex) { Game.Log.LogWarning($"SwordShieldClient: the workshop window failed: {ex.Message}"); }
    }

    public void LateUpdate()
    {
        try { StuckAxes.Tick(); }
        catch (Exception ex) { Game.Log.LogWarning($"SwordShieldClient: showing an axe in a creature failed: {ex.Message}"); }
        if (!Plugin.Animations.Value) return;
        try { Stage.LateFix(); }
        catch (Exception ex) { Game.Log.LogWarning($"SwordShieldClient: posing failed: {ex.Message}"); }
    }
}

internal static class Client
{
    static bool _done, _seen, _numbered;
    static int _reported, _notes, _after;
    static float _waitingSince = -1f, _nextNote, _nextTick, _builtAt;
    static string _lastState;
    static readonly float[] Again = { 0.5f, 1.5f, 3f, 6f, 12f, 25f, 45f, 90f };

    public static bool Ready => _done && Copies.Built;

    public static void Tick(World world, bool registry, string from)
    {
        try
        {
            Adopt(world, registry);
            Number();
            if (_done || !Game.HasWorld) return;
            if (!_seen)
            {
                _seen = true;
                Game.Log.LogInfo($"SwordShieldClient: game session found (world '{Game.World.Name}', seen from {from}).");
            }
            float now = Time.realtimeSinceStartup;
            string waiting = Copies.NotReady();
            if (waiting != null)
            {
                if (_waitingSince < 0f) { _waitingSince = now; _nextNote = now + 5f; _notes = 0; }
                if (now >= _nextNote && _notes < 6)
                {
                    _notes++;
                    _nextNote = now + 30f;
                    Game.Log.LogWarning($"SwordShieldClient: still waiting after {now - _waitingSince:0} s: {waiting}");
                }
                return;
            }
            _done = true;
            _builtAt = now;
            _after = 0;
            _lastState = null;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Copies.Reset();
            Names.Reset();
            Registers.Reset();
            Recipes.Reset();
            Catalog.SequenceNotes.Clear();
            int ok = Copies.Build();
            foreach (string note in Catalog.SequenceNotes) { Game.Log.LogInfo("SwordShieldClient: " + note); Stage.Log(note); }
            Game.Log.LogInfo($"SwordShieldClient: {ok} of {Copies.Defs.Count} copies ready in world '{Game.World.Name}', built from {from} in {watch.ElapsedMilliseconds} ms"
                + (_waitingSince >= 0f ? $" after waiting {now - _waitingSince:0.0} s for the game's prefabs" : "") + ".");
            Number();
            Follow("at the build");
            if (Game.Lab) LabReport();
        }
        catch (Exception ex)
        {
            _done = true;
            if (_reported++ < 3) Game.Log.LogError($"SwordShieldClient: building the copies failed: {ex}");
        }
    }

    /// <summary>Our item's number in the game's item list must be in place before the server's first word about an inventory.</summary>
    static void Number()
    {
        if (_numbered || !_done || !Copies.Built || !Game.HasWorld) return;
        if (ItemKeys.Ensure() < 0) return;
        _numbered = true;
        Game.Log.LogInfo($"SwordShieldClient: {ItemKeys.Last} ({Time.realtimeSinceStartup - _builtAt:0.00} s after the build).");
    }

    static void Follow(string when)
    {
        try
        {
            int written = Registers.Ensure(out int known);
            int scripts = Scripts.Register(out int scripted, out string problem);
            int headers = Copies.FixAnnouncements();
            string names = Names.Apply();
            ItemKeys.Ensure();
            int recipes = Recipes.Ensure();
            if (recipes > 0) Game.Log.LogInfo($"SwordShieldClient: {when}: {Recipes.Last}; {recipes} entries written now");
            string state = $"registers {(written < 0 ? "not there yet" : $"{written + known} known")}, {names}";
            if (state != _lastState || written > 0 || headers > 0)
            {
                _lastState = state;
                Game.Log.LogInfo($"SwordShieldClient: {when}: {state}{(written > 0 ? $"; {written} register entries written now" : "")}{(headers > 0 ? $"; {headers} snapshot headers set to our GUIDs now" : "")}{(problem != null ? "; scripts: " + problem : "")}");
            }
        }
        catch (Exception ex)
        {
            if (_reported++ < 6) Game.Log.LogError($"SwordShieldClient: follow-up ({when}) failed: {ex}");
        }
    }

    static System.Threading.Timer _labEnd;

    static void LabReport()
    {
        int ok = 0;
        foreach (Copy c in Copies.All) if (c.Ok) ok++;
        var items = new System.Collections.Generic.List<string>();
        foreach (Catalog.Weapon w in Catalog.Weapons) { Copy c = Catalog.ItemOf(w); items.Add($"{w.Key} {(c != null && c.Ok ? c.Guid.GuidHash.ToString() : "MISSING")}"); }
        Game.Log.LogInfo($"SSTEST LAB client part: {ok} of {Copies.Defs.Count} copies ok; items {string.Join(", ", items)}; {ItemKeys.Last}");
        // (0.2.0) what the client carries inside: his icons and the copper shield, built here as in the game
        try
        {
            var icons = new System.Collections.Generic.List<string>();
            var names = new System.Collections.Generic.List<string> { "icon_parry.png", "icon_bash.png" };
            foreach (Catalog.Weapon w in Catalog.Weapons) if (w.Icon != null && !names.Contains(w.Icon)) names.Add(w.Icon);
            foreach (Catalog.GroupText g in Catalog.Groups) if (g.Icon != null && !names.Contains(g.Icon)) names.Add(g.Icon);
            foreach (Catalog.GroupText g in Catalog.Buffs) if (g.Icon != null && !names.Contains(g.Icon)) names.Add(g.Icon);
            int iconsBad = 0;
            foreach (string name in names)
            {
                bool fine = Assets.Sprite(name) != null;
                if (!fine) iconsBad++;
                icons.Add($"{name} {(fine ? "ok" : "FAILED (" + Assets.Problem + ")")}");
            }
            Game.Log.LogInfo($"SSTEST LAB icons{(iconsBad > 0 ? " FAIL" : "")} ({names.Count - iconsBad} of {names.Count}): " + string.Join(", ", icons));
            // (0.8.0) every weapon's shield is inside the DLL
            foreach (Catalog.Weapon w in Catalog.Weapons)
            {
                if (!w.HasShield) continue;
                Assets.ShieldData d = Assets.Shield(w.Shield);
                Game.Log.LogInfo(d == null ? $"SSTEST LAB own shield {w.Key} '{w.Shield}' FAILED: " + Assets.Problem
                    : $"SSTEST LAB own shield {w.Key} '{w.Shield}': {d.Vertices} vertices, {d.Triangles} triangles, {d.Height:0.000} x {d.Width:0.000} m, back {d.Back:0.000} front {d.Front:0.000}");
            }
        }
        catch (Exception ex) { Game.Log.LogWarning("SSTEST LAB own assets FAILED: " + ex); }
        Lab.Weapons();
        _labEnd = new System.Threading.Timer(_ =>
        {
            try
            {
                Game.Log.LogInfo($"SSTEST LAB client part: a minute after the build: follow-ups {_after}, last state: {_lastState}; stage: {Stage.Summary}");
                Game.Log.LogInfo("SSTEST === end");
            }
            catch (Exception) { }
        }, null, 60000, System.Threading.Timeout.Infinite);
    }

    static void Adopt(World world, bool registry)
    {
        if (world == null || !world.IsCreated) return;
        bool alive = Game.World != null && Game.World.IsCreated;
        if (alive && Game.World.Pointer == world.Pointer) return;
        if (alive && (_done || !registry)) return;
        Game.Attach(world);
        Copies.Reset();
        Names.Reset();
        WeaponModel.Reset();
        Stage.Clear();
        _numbered = false;
        _done = false;
        _seen = false;
        _waitingSince = -1f;
    }

    public static void FrameTick()
    {
        if (Game.World == null) return;
        if (!_numbered && Game.World.IsCreated) Number();
        float now = Time.realtimeSinceStartup;
        if (now < _nextTick) return;
        _nextTick = now + 0.2f;
        if (!Game.World.IsCreated) { OnSessionEnd(); return; }
        if (_done)
        {
            if (!Copies.Built) return;
            if (_after < Again.Length && now >= _builtAt + Again[_after])
            {
                _after++;
                Follow($"{Again[_after - 1]:0.#} s after the build");
            }
            else if (_after >= Again.Length && now >= _builtAt + Again[Again.Length - 1] + 60f * (_after - Again.Length + 1))
            {
                _after++;
                Follow("on the minute");
            }
            return;
        }
        Tick(null, false, "the frame clock");
    }

    public static void OnSessionEnd()
    {
        StuckAxes.Reset();
        if (_done) Stage.Log("session ended: " + Stage.Summary);
        Stage.Flush(true);
        Stage.Clear();
        _done = false;
        _seen = false;
        _waitingSince = -1f;
        _numbered = false;
        Copies.Reset();
        Names.Reset();
        WeaponModel.Reset();
        Game.Detach();
    }
}

/// <summary>The earliest moment: the prefab registry's own update (a function of its own, checked for SpellForge).</summary>
[HarmonyPatch(typeof(PrefabCollectionSystem), nameof(PrefabCollectionSystem.OnUpdate))]
internal static class PrefabsRegisteredPatch
{
    [HarmonyPostfix]
    static void Postfix(PrefabCollectionSystem __instance)
    {
        try { Client.Tick(__instance.World, true, "the prefab registration"); }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(GameDataManager), nameof(GameDataManager.OnUpdate))]
internal static class SessionWorldPatch
{
    [HarmonyPostfix]
    static void Postfix(GameDataManager __instance)
    {
        try
        {
            if (!__instance.GameDataInitialized) return;
            Client.Tick(__instance.World, false, "the game data manager");
        }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(InputActionSystem), nameof(InputActionSystem.OnUpdate))]
internal static class FrameClockPatch
{
    [HarmonyPostfix]
    static void Postfix()
    {
        try { Client.FrameTick(); }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(ClientBootstrapSystem), nameof(ClientBootstrapSystem.OnDestroy))]
internal static class SessionEndPatch
{
    [HarmonyPrefix]
    static void Prefix()
    {
        try { Client.OnSessionEnd(); }
        catch (Exception) { }
    }
}

/// <summary>
/// After the game's vampire IK (it turns spine, chest, head and arms after the Animator): our pose goes on top
/// (AnimLab 0.4.2 found the IK turning the chest up to 175 deg after a pose set before it). Checked with methodaddr:
/// a function of its own (0x8109EB0, 6480 bytes), shared with no other method.
/// </summary>
[HarmonyPatch(typeof(VampireSecondaryAnimationHandler), nameof(VampireSecondaryAnimationHandler.LateUpdate))]
internal static class VampireIkPatch
{
    [HarmonyPostfix]
    static void Postfix(VampireSecondaryAnimationHandler __instance)
    {
        if (!Plugin.Animations.Value) return;
        try { Stage.AfterGameIK(__instance); }
        catch (Exception) { }
    }
}
