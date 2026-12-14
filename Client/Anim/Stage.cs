using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using ProjectM;
using ProjectM.Hybrid;
using Unity.Entities;
using UnityEngine;

namespace SwordShield;

/// <summary>
/// Who plays what: every player character (ours and others) that holds the weapon gets a Performer on its model.
///
/// What starts an animation: the character's ability bar (AbilityBar_Shared, the game's own synced state of a cast;
/// offsets from the game's metadata): CastStartTime @0x08, CastTime @0x10, CastStartedCounter @0x28,
/// CastAbilityPrefabGuid @0x58. A new cast of one of our cast copies starts its animation. Holding the weapon:
/// Equipment.WeaponSlot.SlotId @0x54 (the item's prefab GUID, synced to everyone).
/// Which model is whose: the Mecanim model standing where the character stands (within 1 m), looked up again when the
/// two part (a model is rebuilt when a player changes looks or comes back into view).
/// </summary>
internal static unsafe class Stage
{
    static readonly Dictionary<long, Performer> ByCharacter = new();
    static readonly Dictionary<IntPtr, Performer> ByAnimator = new();
    static float _nextScan;
    static int _scans, _binds, _starts, _problems;
    static string _logPath;
    static readonly StringBuilder Pending = new();
    static float _nextFlush;

    static long Key(Entity e) => ((long)e.Version << 32) | (uint)e.Index;

    public static void Clear()
    {
        ByCharacter.Clear();
        ByAnimator.Clear();
    }

    /// <summary>Update (before the Animator): the casts of the frame, and now and then who holds the weapon.</summary>
    public static void Tick()
    {
        if (!Client.Ready || !Game.HasWorld)
        {
            if (ByCharacter.Count > 0) Clear();
            return;
        }
        float now = Time.realtimeSinceStartup;
        if (now >= _nextScan)
        {
            _nextScan = now + 0.5f;
            try { Scan(); }
            catch (Exception ex) { Problem("looking for the weapon's holders", ex); }
        }
        foreach (Performer p in ByCharacter.Values)
        {
            try { ReadCast(p); }
            catch (Exception ex) { Problem("reading a cast", ex); }
        }
        Flush(false);
    }

    /// <summary>After the game's IK on a vampire model (Harmony postfix on VampireSecondaryAnimationHandler.LateUpdate).</summary>
    public static void AfterGameIK(VampireSecondaryAnimationHandler h)
    {
        if (ByAnimator.Count == 0 || h == null) return;
        Animator a = h._Animator;
        if (a == null || !ByAnimator.TryGetValue(a.Pointer, out Performer p) || !p.Alive) return;
        p.AfterIkFrame = Time.frameCount;
        if (Plugin.Animations.Value)
        {
            p.Pass();
            p.Mute(h);
        }
        else p.Shield.Rest();
    }

    /// <summary>Our own LateUpdate: for a model whose IK handler did not run (switched off, or none).</summary>
    public static void LateFix()
    {
        if (ByCharacter.Count == 0) return;
        foreach (Performer p in ByCharacter.Values)
        {
            if (!p.Alive || p.AfterIkFrame >= Time.frameCount - 1) continue;
            try
            {
                if (Plugin.Animations.Value) p.Pass(); else p.Shield.Rest();
            }
            catch (Exception ex) { Problem("posing", ex); }
        }
    }

    static void Scan()
    {
        _scans++;
        EntityManager em = Game.EM;
        // (0.2.0) any of our weapons (Sanguine, copper); (0.3.0) the shield is a part of the weapon's model (WeaponModel)
        bool any = false;
        foreach (Catalog.Weapon w in Catalog.Weapons) if (Catalog.ItemOf(w) is Copy c && c.Ok) any = true;
        if (!any) return;
        var seen = new HashSet<long>();
        List<(Animator Animator, Vector3 Pos)> models = null;

        foreach (Entity character in Tools.Query(Il2CppType.Of<PlayerCharacter>()))
        {
            if (!em.Exists(character)) continue;
            long key = Key(character);
            Catalog.Weapon held = Raw.TryReadInt(character, "Equipment", 0x54, out int weapon) ? Catalog.WeaponOf(weapon) : null;
            // (0.10.0) a weapon of ours without a shield (throwing axes) plays the game's own animations: no model is bound
            bool holds = held != null && held.HasShield && Catalog.ItemOf(held) is Copy made && made.Ok;
            ByCharacter.TryGetValue(key, out Performer p);
            if (!holds)
            {
                if (p != null) Drop(key, p, "put the weapon away");
                continue;
            }
            seen.Add(key);
            if (!TryPosition(character, out Vector3 pos)) continue;
            if (p != null && (!p.Alive || Flat(p.Position - pos) > 1.5f)) { Drop(key, p, p.Alive ? "model moved away from the character" : "model gone"); p = null; }
            if (p == null)
            {
                models ??= Models();
                Animator best = null;
                float bestD = 1.0f;
                foreach (var m in models)
                {
                    float d = Flat(m.Pos - pos);
                    if (d < bestD && !ByAnimator.ContainsKey(m.Animator.Pointer)) { bestD = d; best = m.Animator; }
                }
                if (best == null) continue;
                p = new Performer(best) { Character = character };
                ByCharacter[key] = p;
                ByAnimator[p.AnimatorPointer] = p;
                _binds++;
                Log($"bound {Who(character)} to {p.Describe()}");
            }
            p.Character = character;
            p.Holds = true;
            string stanceWas = p.StanceFrom;
            p.SetStance(held.Stance);
            if (p.StanceFrom != stanceWas) Log($"{Who(character)}: stance of the left arm: {p.StanceFrom}{(Plugin.Stance.Value ? "" : " (switched off in the config)")}");
        }
        var gone = new List<long>();
        foreach (var kv in ByCharacter) if (!seen.Contains(kv.Key)) gone.Add(kv.Key);
        foreach (long k in gone) Drop(k, ByCharacter[k], "character gone or not holding the weapon");
    }

    static void Drop(long key, Performer p, string why)
    {
        try { p.Stop(); } catch (Exception) { }
        ByCharacter.Remove(key);
        ByAnimator.Remove(p.AnimatorPointer);
        Log($"let go of a model ({why}); it played {p.Played} of {p.Started} started animations; stance on {p.StanceFrames} frames{(p.StanceFailed > 0 ? $" (could not be set on {p.StanceFailed})" : "")}; shield corrected on {p.Shield.Frames} frames{(p.Shield.Problem.Length > 0 ? " (" + p.Shield.Problem + ")" : "")}");
    }

    /// <summary>
    /// (0.1.1) A cast is known by its START TIME (CastStartTime, the game's clock), never by a counter: 0.1.0 read
    /// CastStartedCounter @0x28, which the server does not sync, and his first test showed every A started twice and B
    /// and C 0.18 s apart whatever their casts. Two sources:
    ///   this client's own prediction of its character (AbilityBar_Client.SimulatedData @0x10, an AbilityBar_Shared):
    ///   the moment of the press, as the game's own animation;
    ///   the server's word (AbilityBar_Shared: CastStartTime @0x08 synced, CastTime @0x10, PostCastTime @0x14,
    ///   CastAbilityPrefabGuid @0x58): every other player's casts, started where they are by now (ServerTime.Time).
    /// The same cast told by both (the same ability, start times within 0.6 s) plays once; one older than the last
    /// started is not played.
    /// </summary>
    static void ReadCast(Performer p)
    {
        if (!Plugin.Animations.Value) return;
        Raw.Comp client = Raw.Find(p.Character, "AbilityBar_Client");
        if (client.Data != null && client.Size >= 0x10 + 0x5c)
        {
            byte* sim = client.Data + 0x10;
            Seen(p, p.Local, *(double*)(sim + 0x08), *(int*)(sim + 0x58), *(float*)(sim + 0x10), *(float*)(sim + 0x14), true);
        }
        Raw.Comp bar = Raw.Find(p.Character, "AbilityBar_Shared");
        if (bar.Data != null && bar.Size >= 0x5c)
            Seen(p, p.Shared, *(double*)(bar.Data + 0x08), *(int*)(bar.Data + 0x58), *(float*)(bar.Data + 0x10), *(float*)(bar.Data + 0x14), false);

        // (0.7.0) a cast of the GAME's own (a spell, a dash, a weapon skill of another weapon) running now: the left arm
        // is the game's until it ends (the stance steps aside)
        bool busy = false;
        int by = 0;
        double now = ServerNow();
        if (!double.IsNaN(now))
        {
            if (client.Data != null && client.Size >= 0x10 + 0x5c && Running(client.Data + 0x10, now)) { busy = true; by = *(int*)(client.Data + 0x10 + 0x58); }
            if (bar.Data != null && bar.Size >= 0x5c && Running(bar.Data, now)) { busy = true; by = *(int*)(bar.Data + 0x58); }
        }
        if (busy && !p.Busy && _busyLines++ < 40) Log($"{Who(p.Character)}: the stance steps aside for {Game.PrefabName(by)}");
        p.Busy = busy;
    }

    static int _busyLines;

    /// <summary>An ability bar state (AbilityBar_Shared) whose cast is not one of ours and has not ended yet (cast + post).</summary>
    static bool Running(byte* bar, double now)
    {
        int ability = *(int*)(bar + 0x58);
        double start = *(double*)(bar + 0x08);
        if (ability == 0 || !(start > 0) || Catalog.MoveOfCast(ability) != null) return false;
        double since = now - start, length = Math.Clamp(*(float*)(bar + 0x10), 0f, 30f) + Math.Clamp(*(float*)(bar + 0x14), 0f, 30f) + 0.1;
        return since > -0.5 && since < length;
    }

    static int _twice, _stale, _skipLines;

    /// <summary>A cast told by one source: played when its start time or its ability changed (the two come in one struct).</summary>
    static void Seen(Performer p, Performer.CastSource src, double start, int ability, float castTime, float postTime, bool predicted)
    {
        if (double.IsNaN(src.Start)) { src.Start = start; src.Guid = ability; return; }   // a cast from before we looked is not played
        if (start == src.Start && ability == src.Guid) return;
        src.Start = start;
        src.Guid = ability;
        Move move = start > 0 ? Catalog.MoveOfCast(ability) : null;
        if (move == null) return;
        string from = predicted ? "predicted here" : "from the server";
        foreach (var r in p.Recent)
            if (r.Guid == ability && Math.Abs(r.Start - start) < 0.6)
            {
                _twice++;
                if (_skipLines++ < 80) Log($"{Who(p.Character)}: {move.Title} ({from}) already played, its start {start - r.Start:+0.000;-0.000} s from that one");
                return;
            }
        if (p.LastCastStart > 0 && start < p.LastCastStart - 0.05)
        {
            _stale++;
            if (_skipLines++ < 80) Log($"{Who(p.Character)}: {move.Title} ({from}) not played: it started {p.LastCastStart - start:0.000} s before the last one played");
            return;
        }
        double now = ServerNow();
        double late = double.IsNaN(now) ? double.NaN : now - start;
        double gap = p.LastCastStart > 0 ? start - p.LastCastStart : 0;
        p.LastCastStart = start;
        p.Recent.Add((ability, start));
        if (p.Recent.Count > 6) p.Recent.RemoveAt(0);
        string how = p.Start(move, castTime, predicted || double.IsNaN(late) ? 0 : late);
        _starts++;
        if (_starts <= 120 || _starts % 50 == 0)
            Log($"{Who(p.Character)}: {move.Title} ({from}), cast {castTime:0.000} + post {postTime:0.000} s, {gap:0.000} s after the last start, seen {late:0.000} s after its start; {how}");
    }

    static double _serverNow = double.NaN;
    static int _serverFrame = -1;
    static Entity _serverTime;

    /// <summary>The game's clock (ServerTime.Time, the clock CastStartTime is in), once a frame.</summary>
    static double ServerNow()
    {
        if (_serverFrame == Time.frameCount) return _serverNow;
        _serverFrame = Time.frameCount;
        _serverNow = double.NaN;
        try
        {
            if (_serverTime == Entity.Null || !Game.EM.Exists(_serverTime))
            {
                List<Entity> found = Tools.Query(Il2CppType.Of<ServerTime>());
                _serverTime = found.Count > 0 ? found[0] : Entity.Null;
            }
            if (_serverTime == Entity.Null) return _serverNow;
            Raw.Comp c = Raw.Find(_serverTime, "ServerTime");
            if (c.Data != null && c.Size >= 8) _serverNow = *(double*)c.Data;
        }
        catch (Exception) { }
        return _serverNow;
    }

    static float Flat(Vector3 d) => MathF.Sqrt(d.x * d.x + d.z * d.z);

    static bool TryPosition(Entity e, out Vector3 pos)
    {
        pos = default;
        Raw.Comp lt = Raw.Find(e, "LocalTransform");
        if (lt.Data == null) lt = Raw.Find(e, "Translation");
        if (lt.Data == null || lt.Size < 12) return false;
        pos = new Vector3(*(float*)lt.Data, *(float*)(lt.Data + 4), *(float*)(lt.Data + 8));
        return true;
    }

    static List<(Animator, Vector3)> Models()
    {
        var list = new List<(Animator, Vector3)>();
        Il2CppReferenceArray<UnityEngine.Object> found = UnityEngine.Object.FindObjectsOfType(Il2CppType.Of<HybridModelAnimationComponent>(), false);
        if (found == null) return list;
        foreach (UnityEngine.Object o in found)
        {
            HybridModelAnimationComponent c = o?.TryCast<HybridModelAnimationComponent>();
            Animator a = c != null ? c.Animator : null;
            if (a == null) continue;
            list.Add((a, a.transform.position));
        }
        return list;
    }

    static string Who(Entity character)
    {
        Raw.Comp pc = Raw.Find(character, "PlayerCharacter");
        if (pc.Data == null) return $"character {character.Index}";
        // FixedString64Bytes: ushort length @0, UTF-8 bytes from @2
        int len = *(ushort*)pc.Data;
        if (len <= 0 || len > 61) return $"character {character.Index}";
        return Encoding.UTF8.GetString(pc.Data + 2, len);
    }

    // ------------------------------------------------------------------ the log (BepInEx/SwordShield/anim-*.txt)

    public static string Summary => $"{ByCharacter.Count} holder(s) now; scans {_scans}, models bound {_binds}, animations started {_starts} (the same cast told twice {_twice}, too old {_stale}); weapon models with the shield given {WeaponModel.Swaps}, without it {WeaponModel.Skipped}; {WeaponModel.Status}";

    internal static void Problem(string what, Exception ex)
    {
        if (_problems++ < 8) Game.Log.LogWarning($"SwordShieldClient: {what} failed: {ex}");
    }

    public static void Log(string line)
    {
        Pending.Append($"{DateTime.Now:HH:mm:ss.fff} {line}{Environment.NewLine}");
        Flush(false);
    }

    public static void Flush(bool now)
    {
        if (Pending.Length == 0 || (!now && Time.realtimeSinceStartup < _nextFlush)) return;
        _nextFlush = Time.realtimeSinceStartup + 2f;
        try
        {
            if (_logPath == null)
            {
                string dir = Path.Combine(Paths.BepInExRootPath, "SwordShield");
                Directory.CreateDirectory(dir);
                _logPath = Path.Combine(dir, $"anim-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            }
            File.AppendAllText(_logPath, Pending.ToString());
        }
        catch (Exception) { }
        Pending.Clear();
    }
}
