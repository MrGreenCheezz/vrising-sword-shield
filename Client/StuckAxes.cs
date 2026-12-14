using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime;
using ProjectM;
using ProjectM.Hybrid;
using Stunlock.Core;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;

namespace SwordShield;

/// <summary>
/// (0.11.1, his «Q не оставляет топор торчать в цели») The axe of «Зазубренный бросок» SEEN in the creature it sits
/// in. The server marks such a creature with the "stick" effect of the weapon file (a buff, sent to every client
/// near like any other); here every such effect in the session's world gets a model of the game's own axe, kept at
/// its creature's chest for as long as the effect is there.
///
/// The model is the game's: the weapon model the game hands to HybridEquipmentUser.AddAttachment for one of our
/// throwing axes (our prefix sees it for every character that holds them, the thrower first of all) - its first
/// renderer's mesh and material on a plain object of ours. Until an axe model has been seen nothing is shown.
/// </summary>
internal static unsafe class StuckAxes
{
    sealed class Shown { public Entity Buff, Target; public GameObject Object; public MeshFilter Filter; public MeshRenderer Renderer; public float3 Last; public Vector3 Spot; public float Born; public bool Told; }

    static readonly List<Shown> Live = new();
    static readonly HashSet<int> Sticks = new();
    static bool _defined;
    // (0.11.3) Every axe model seen, the newest last. The game unloads a weapon's model some time after nobody holds
    // it, and its mesh goes with it: in 0.11.1 the ONE model kept was that of the axes he had put away (the new pair
    // was not taken, the old one still being there at that moment), so nothing was shown until the next change of weapon.
    sealed class Model { public string Item; public Mesh Mesh; public Material Material; public Vector3 Scale; public int Layer; public Bounds Box; }
    static readonly List<Model> Models = new();
    static Mesh _mesh;
    static Material _material;
    static Vector3 _scale = Vector3.one;
    static int _layer;
    static Bounds _box;       // the mesh's own box: the axe lies along its Z, the blade at the far (+Z) end (his look at 0.11.2: «он был лезвием наружу» with +Z turned outward)

    /// <summary>The newest model whose mesh and material the game still holds becomes the one shown.</summary>
    static bool Pick()
    {
        if (_mesh != null && _material != null) return true;
        for (int i = Models.Count - 1; i >= 0; i--)
        {
            Model m = Models[i];
            if (m.Mesh == null || m.Material == null) { Models.RemoveAt(i); continue; }
            _mesh = m.Mesh; _material = m.Material; _scale = m.Scale; _layer = m.Layer; _box = m.Box;
            Game.Log.LogInfo($"SwordShieldClient: the axe shown in a creature is now that of {m.Item} (mesh '{m.Mesh.name}')");
            return true;
        }
        _mesh = null; _material = null;
        return false;
    }
    static float _nextScan;
    static World _world;
    public static int Made, Scans;
    static int _told, _seenTold, _lastOurs = -1;
    public static string LastScan = "no look yet";
    public static string Source = "no axe model seen yet";
    public static int Count => Live.Count;
    public static bool HasModel => _mesh != null && _material != null;

    static EntityManager EM => Game.EM;

    /// <summary>The game's model of a weapon of ours without a shield (the throwing axes), as AddAttachment gets it.</summary>
    public static void Remember(HybridEquipmentComponent prefab, string item)
    {
        if (prefab == null) return;
        Mesh mesh = null; Material material = null; Transform at = null;
        WeaponModel.Walk(prefab.transform, t =>
        {
            if (mesh != null) return;
            Renderer r = t.gameObject.GetComponent(Il2CppType.Of<Renderer>())?.TryCast<Renderer>();
            if (r == null || r.sharedMaterial == null) return;
            SkinnedMeshRenderer skinned = r.TryCast<SkinnedMeshRenderer>();
            Mesh m = skinned != null ? skinned.sharedMesh : t.gameObject.GetComponent(Il2CppType.Of<MeshFilter>())?.TryCast<MeshFilter>()?.sharedMesh;
            if (m == null) return;
            mesh = m; material = r.sharedMaterial; at = t;
        }, 0);
        if (mesh == null) { Source = $"the model of {item} has no mesh to show"; return; }
        for (int i = Models.Count - 1; i >= 0; i--) if (Models[i].Item == item || Models[i].Mesh == null || Models[i].Material == null) Models.RemoveAt(i);
        if (Models.Count >= 16) Models.RemoveAt(0);
        Models.Add(new Model { Item = item, Mesh = mesh, Material = material, Scale = at.lossyScale, Layer = at.gameObject.layer, Box = mesh.bounds });
        if (_mesh != null && _material != null && _mesh.GetInstanceID() == mesh.GetInstanceID()) return;
        _mesh = mesh; _material = material; _scale = at.lossyScale; _layer = at.gameObject.layer;
        Bounds b = mesh.bounds;
        _box = b;
        Source = $"mesh '{mesh.name}' of {item} ({b.size.x * _scale.x:0.00} x {b.size.y * _scale.y:0.00} x {b.size.z * _scale.z:0.00} m), material '{material.name}'";
        Game.Log.LogInfo($"SwordShieldClient: the axe shown in a creature: {Source}");
    }

    public static void Reset()
    {
        foreach (Shown s in Live) if (s.Object != null) UnityEngine.Object.Destroy(s.Object);
        Live.Clear();
        _defined = false; _world = null;
    }

    static void Define()
    {
        Sticks.Clear();
        foreach (KeyValuePair<string, Pack.ReturnEntry> kv in Catalog.Returning)
        {
            if (kv.Value.Stick == null) continue;
            Copy c = Copies.Get(kv.Value.Stick);
            if (c != null && c.Ok) Sticks.Add(c.Guid.GuidHash);
        }
        _defined = true;
    }

    /// <summary>Every frame, after the game has moved its models: new effects are looked for five times a second, the axes shown follow their creatures.</summary>
    public static void Tick(bool now = false)
    {
        if (!Game.HasWorld || !Copies.Built) { if (Live.Count > 0) Reset(); return; }
        if (_world != Game.World) { Reset(); _world = Game.World; }
        if (!_defined) Define();
        if (Sticks.Count == 0) return;
        if (now || Time.realtimeSinceStartup >= _nextScan)
        {
            _nextScan = Time.realtimeSinceStartup + 0.2f;
            Scan();
        }
        for (int i = Live.Count - 1; i >= 0; i--)
        {
            Shown s = Live[i];
            if (!EM.Exists(s.Buff) || s.Object == null) { Drop(i); continue; }
            if (s.Filter != null && (s.Filter.sharedMesh == null || s.Renderer.sharedMaterial == null))
            {
                if (!Pick()) { Drop(i); continue; }
                s.Filter.sharedMesh = _mesh; s.Renderer.sharedMaterial = _material; s.Object.layer = _layer;
            }
            Place(s);
            if (!s.Told && Time.realtimeSinceStartup - s.Born > 0.5f)
            {
                s.Told = true;
                if (_told < 24) { _told++; Game.Log.LogInfo($"SwordShieldClient: stuck axe on {Tools.NameOf(s.Target)} half a second on: {Where(s)}"); }
            }
        }
    }

    static void Drop(int i)
    {
        if (Live[i].Object != null) UnityEngine.Object.Destroy(Live[i].Object);
        Live.RemoveAt(i);
    }

    static void Scan()
    {
        Scans++;
        int buffs = 0, ours = 0, lost = 0;
        bool show = Pick() && Plugin.StuckAxe.Value;
        if (!show) for (int i = Live.Count - 1; i >= 0; i--) Drop(i);
        // switched-off entities too: an effect on a creature far from every player is made switched off (the lab's is)
        foreach (Entity e in Tools.Query(Il2CppType.Of<Buff>(), Il2CppType.Of<PrefabGUID>()))
        {
            buffs++;
            if (!Sticks.Contains(EM.GetComponentData<PrefabGUID>(e).GuidHash)) continue;
            ours++;
            if (!show) continue;
            bool known = false;
            foreach (Shown s in Live) if (s.Buff == e) { known = true; break; }
            if (known || Live.Count >= 32) continue;
            Entity target = TargetOf(e);
            if (target == Entity.Null) { lost++; continue; }
            var go = new GameObject("SS_StuckAxe");
            go.layer = _layer;
            MeshFilter mf = go.AddComponent(Il2CppType.Of<MeshFilter>()).Cast<MeshFilter>();
            mf.sharedMesh = _mesh;
            MeshRenderer mr = go.AddComponent(Il2CppType.Of<MeshRenderer>()).Cast<MeshRenderer>();
            mr.sharedMaterial = _material;
            mr.renderingLayerMask = 0x2001;   // what the game gives a weapon's renderers (HybridModelRendererComponent.Awake)
            var shown = new Shown { Buff = e, Target = target, Object = go, Filter = mf, Renderer = mr, Born = Time.realtimeSinceStartup };
            Live.Add(shown);
            Made++;
            Place(shown);
            if (_told < 12) { _told++; Game.Log.LogInfo($"SwordShieldClient: stuck axe {Made} made for the effect {e.Index} on {Tools.NameOf(target)}: {Where(shown)}"); }
        }
        LastScan = $"{buffs} effects in the world, {ours} of ours ({Sticks.Count} kinds), {lost} with no creature";
        // (0.11.2, his "the axe model in the enemy: not seen") what the client itself sees, each time the number changes
        if (ours != _lastOurs && _seenTold < 40)
        {
            _lastOurs = ours; _seenTold++;
            Game.Log.LogInfo($"SwordShieldClient: stuck axes: {LastScan}; shown {Live.Count}; the axe model: {(_mesh != null ? "known" : "NOT known yet")}, showing {(Plugin.StuckAxe.Value ? "on" : "OFF in the settings")}");
        }
    }

    /// <summary>The creature an effect is on: what it is attached to (Attach: Parent @0), else the Buff's own Target.</summary>
    static Entity TargetOf(Entity buff)
    {
        Raw.Comp a = Raw.Find(buff, "Attach");
        if (a.Data != null && a.Size >= 8) { Entity p = *(Entity*)a.Data; if (p != Entity.Null && EM.Exists(p)) return p; }
        Entity t = EM.GetComponentData<Buff>(buff).Target;
        return t != Entity.Null && EM.Exists(t) ? t : Entity.Null;
    }

    static void Place(Shown s)
    {
        float3 at; quaternion turn;
        if (!EM.Exists(s.Target)) { at = s.Last; turn = quaternion.identity; }
        else if (EM.HasComponent<LocalToWorld>(s.Target))
        {
            LocalToWorld m = EM.GetComponentData<LocalToWorld>(s.Target);
            at = m.Position; turn = m.Rotation;
        }
        else
        {
            at = EM.HasComponent<Translation>(s.Target) ? EM.GetComponentData<Translation>(s.Target).Value : s.Last;
            turn = EM.HasComponent<Rotation>(s.Target) ? EM.GetComponentData<Rotation>(s.Target).Value : quaternion.identity;
        }
        s.Last = at;
        var q = new Quaternion(turn.value.x, turn.value.y, turn.value.z, turn.value.w);
        Transform t = s.Object.transform;
        float size = Mathf.Clamp(Plugin.StuckAxeSize.Value, 0.2f, 5f);
        // (0.12.0, his «он был лезвием наружу») the blade end goes INTO the creature, the handle sticks out and up:
        // the mesh's +Z (the blade end) is turned inward and down, and the point of the axe that lies 'Bury' of its
        // length from the blade end is put on the spot at the creature's chest.
        bool bladeOut = Plugin.StuckAxeBladeOut.Value;
        float tilt = Plugin.StuckAxeTilt.Value;
        Quaternion turn2 = q * (bladeOut ? Quaternion.Euler(-tilt, 0f, 0f) : Quaternion.Euler(tilt, 180f, 0f)) * Quaternion.Euler(0f, 0f, Plugin.StuckAxeSpin.Value);
        Vector3 scale = _scale * size;
        float bury = Mathf.Clamp(Plugin.StuckAxeBury.Value, 0f, 100f) * 0.01f;
        Vector3 bite = new Vector3(_box.center.x, _box.center.y, bladeOut ? _box.min.z + bury * _box.size.z : _box.max.z - bury * _box.size.z);
        Vector3 spot = new Vector3(at.x, at.y, at.z) + q * new Vector3(Plugin.StuckAxeSide.Value * 0.01f, Plugin.StuckAxeHeight.Value * 0.01f, Plugin.StuckAxeOut.Value * 0.01f);
        t.rotation = turn2;
        t.localScale = scale;
        t.position = spot - turn2 * Vector3.Scale(bite, scale);
        s.Spot = spot;
    }

    /// <summary>(0.11.2) Everything that decides whether an axe of ours is drawn, in one line for the log.</summary>
    static string Where(Shown s)
    {
        try
        {
            Transform t = s.Object.transform;
            MeshRenderer r = s.Renderer;
            Material m = r != null ? r.sharedMaterial : null;
            Mesh mesh = _mesh;
            string text = $"at {t.position.x:0.0} / {t.position.y:0.0} / {t.position.z:0.0}, size {t.lossyScale.x:0.00}";
            text += mesh != null ? $", mesh '{mesh.name}' ({mesh.vertexCount} points, {mesh.subMeshCount} part(s))" : ", MESH GONE";
            text += m != null ? $", material '{m.name}' (shader '{(m.shader != null ? m.shader.name : "none")}', queue {m.renderQueue})" : ", MATERIAL GONE";
            if (r != null)
            {
                Bounds b = r.bounds;
                text += $", drawn by a camera now: {(r.isVisible ? "yes" : "NO")}, switched on: {r.enabled && s.Object.activeInHierarchy}, box {b.size.x:0.00} x {b.size.y:0.00} x {b.size.z:0.00} m around {b.center.x:0.0} / {b.center.y:0.0} / {b.center.z:0.0}";
            }
            text += $", layer {s.Object.layer}";
            Camera c = Camera.main;
            if (c != null)
            {
                Vector3 cp = c.transform.position;
                Vector3 v = c.WorldToViewportPoint(t.position);
                text += $"; camera '{c.name}' at {cp.x:0.0} / {cp.y:0.0} / {cp.z:0.0} ({(cp - t.position).magnitude:0.0} m away), draws this layer: {((c.cullingMask & (1 << s.Object.layer)) != 0 ? "yes" : "NO")}, on screen at {v.x:0.00} / {v.y:0.00} (0..1 is inside), depth {v.z:0.0}";
            }
            else text += "; no main camera";
            if (EM.Exists(s.Target) && EM.HasComponent<LocalToWorld>(s.Target))
            {
                float3 p = EM.GetComponentData<LocalToWorld>(s.Target).Position;
                text += $"; the creature at {p.x:0.0} / {p.y:0.0} / {p.z:0.0}";
            }
            return text;
        }
        catch (Exception ex) { return "could not be described: " + ex.Message; }
    }

    /// <summary>Lab: the place of the first axe shown.</summary>
    public static bool First(out Vector3 at, out string about)
    {
        at = default; about = "none";
        if (Live.Count == 0 || Live[0].Object == null) return false;
        GameObject go = Live[0].Object;
        at = Live[0].Spot;       // (0.12.0) the spot at the chest the axe bites into; the model's own origin lies off it
        Vector3 handle = go.transform.TransformPoint(new Vector3(_box.center.x, _box.center.y, Plugin.StuckAxeBladeOut.Value ? _box.max.z : _box.min.z)) - at;
        MeshFilter mf = go.GetComponent(Il2CppType.Of<MeshFilter>())?.TryCast<MeshFilter>();
        MeshRenderer mr = go.GetComponent(Il2CppType.Of<MeshRenderer>())?.TryCast<MeshRenderer>();
        about = $"the handle end {handle.z:0.00} m out and {handle.y:0.00} m up from the spot, mesh {(mf != null && mf.sharedMesh != null ? mf.sharedMesh.name : "NONE")}, material {(mr != null && mr.sharedMaterial != null ? mr.sharedMaterial.name : "NONE")}";
        return mf != null && mf.sharedMesh != null && mr != null && mr.sharedMaterial != null;
    }
}
