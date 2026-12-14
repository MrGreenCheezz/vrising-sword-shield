using System;
using System.Collections.Generic;
using HarmonyLib;
using Il2CppInterop.Runtime;
using ProjectM;
using ProjectM.Hybrid;
using Stunlock.Sequencer;
using UnityEngine;

namespace SwordShield;

/// <summary>
/// (0.3.0) The shield is a part of the weapon's own model: the game itself puts it on the hand and draws it as it draws
/// a weapon. His order 2026-12-11: «модель щита по факту не часть персонажа как обычное оружие, то есть материалы и
/// эффекты не накладываются. Нужно это решить не костылями (приблизить к обычному оружию)». Until 0.2.0 the shield
/// was an object of ours moved to the hand every frame: the game's effects did not reach it, and the game's own
/// animations of abilities took the hand socket it hung on (Weapon02_JNT, a child of the ELBOW) away from the hand.
///
/// How the game shows a weapon (client code, decompiled 2026-12-11, analysis/client/out):
///   HybridEquipmentSystem.OnUpdate: AttachmentKey.EquipmentPrefabGUID (the item) -> the item's HybridEquipment
///   AssetGuid -> HybridEquipmentStreamingHandler.TryGetAsset&lt;GameObject&gt; -> its HybridEquipmentComponent, the
///   weapon's model -> HybridEquipmentUser.AddAttachment(key, prefab, ...), which instantiates the model under the
///   character's model; there HybridEquipmentComponent.Awake collects every HybridEquipmentAttachment below it and
///   HybridModelRendererComponent.Awake every renderer (each gets its own copy of its material). AddAttachment then
///   nests that renderer component into the character's (so the character's effects reach the weapon: fading, line
///   of sight, colours) and puts every attachment on its bone (TargetBone, from HybridModelBonesComponent.Bones) at
///   LocalTranslationOffset / Euler(LocalRotationOffset). RemoveAttachment destroys every attachment and the model.
///
/// Ours: when AddAttachment is called for one of our items, the model it is given is swapped (Harmony prefix) for a
/// copy of that same model with one more part: the shield, an attachment on the left WRIST (the hand itself, so no
/// animation can take it off the hand). Everything else is the game's own path. The copy is made once per model and
/// kept under an inactive object (so nothing of it wakes); only the shield's place is set again before each call,
/// from that character's own hand.
///
/// The shield's place, in the frame of the vampire's Left_Wrist_JNT (dump vampire-model-20261211-113050.json: the
/// knuckles Left_Index01_JNT / Left_Pinky01_JNT are its children; in its frame the fingers point along -X, the thumb
/// side is +Z, the back of the hand +Y, and the fingers curl towards -Y):
///   its face looks where the BACK of the hand looks (outwards; his screenshot of 0.2.0 showed the shield's back with
///   its straps turned outwards, "не с той стороны руки"), its top towards the thumb, the fist holds its handle;
///   the same rule as 0.2.0 drew, now fixed to the hand: in his parry clip the forearm lies across the chest, thumb up,
///   back of the hand forward, so the shield then faces forward and stands upright.
/// </summary>
internal static unsafe class WeaponModel
{
    public const string ShieldNode = "SS_Shield";
    public const float ForearmsTall = 2.0f;     // the shield is two forearms tall (the vampire's forearm 0.313 m: 0.63 m)
    public const float HandleBar = 0.012f;      // the fist sits this far (model metres) inside the handle's back
    public const float GripAt = 0.6f;           // where the fist holds it: this share of the way from the wrist to the knuckles
    const string Wrist = "Left_Wrist_JNT", Index = "Left_Index01_JNT", Pinky = "Left_Pinky01_JNT";

    static GameObject _holder;
    static readonly Dictionary<string, Template> Templates = new();
    static readonly List<HybridEquipmentUser> Users = new();
    static readonly Dictionary<IntPtr, Catalog.Weapon> Held = new();    // a model -> the variant it got last
    /// <summary>(0.4.0) The local player's model (AddAttachment's isLocalPlayer) and the variant it got last.</summary>
    public static HybridEquipmentUser LocalUser;
    public static Catalog.Weapon LocalWeapon;
    public static int Swaps, Skipped;
    public static string Status = "";

    sealed class Template
    {
        public IntPtr Source;
        public string Kind;
        public GameObject Root;
        public HybridEquipmentComponent Component;
        public Transform Shield;
        public HybridEquipmentAttachment Attachment;
        public Assets.ShieldData Data;
        public Renderer SourceRenderer;      // the sword's renderer in OUR copy (its mesh and material are the game's)
        public string About;
        public bool Alive => Root != null && !Root.WasCollected && Shield != null && !Shield.WasCollected && Data != null && Data.Alive
            && (SourceRenderer == null || (!SourceRenderer.WasCollected && SourceRenderer.sharedMaterial != null));
    }

    /// <summary>A character model's left hand, as the game names its bones.</summary>
    internal sealed class Hand
    {
        public Transform Wrist, Elbow;
        public int Bone;                    // the game's HybridBoneEnum value whose transform is the left wrist
        public Vector3 Index, Pinky;        // the knuckles, in the wrist's own frame
        public float Forearm;               // world metres, elbow to wrist
        public float Scale;                 // the wrist's world scale (world metres per unit of its frame)
    }

    public static void Reset()
    {
        foreach (Template t in Templates.Values) Destroy(t);
        Templates.Clear();
        Materials.Clear();
        GameMaterialOf.Clear();
        MapsOf.Clear();
        Users.Clear();
        Held.Clear();
        LocalUser = null;
        LocalWeapon = null;
        try { if (_holder != null && !_holder.WasCollected) UnityEngine.Object.Destroy(_holder); } catch (Exception) { }
        _holder = null;
        Swaps = 0;
        Skipped = 0;
        Status = "";
    }

    static void Destroy(Template t)
    {
        try { if (t?.Root != null && !t.Root.WasCollected) UnityEngine.Object.Destroy(t.Root); } catch (Exception) { }
    }

    /// <summary>The Harmony prefix's work: for our items, the model with the shield instead of the bare one.</summary>
    public static void Swap(HybridEquipmentUser user, AttachmentKey key, ref HybridEquipmentComponent prefab, bool isLocalPlayer)
    {
        Catalog.Weapon w = Catalog.WeaponOf(key.EquipmentPrefabGUID.GuidHash);
        // (0.11.1) the throwing axes: their model is the game's own and stays so; it is remembered for the axe shown in a creature
        if (w != null && !w.HasShield && prefab != null) StuckAxes.Remember(prefab, w.Item);
        if (w == null || !w.HasShield || prefab == null || user == null) return;
        if (!Plugin.ShowShield.Value) { Note($"{w.Item}: the shield is switched off in the config ([Look] Shield)"); return; }
        // (0.4.0) what the workshop holds now (unsaved), else the config's [Place Txx]
        Placement p = Workshop.Current(w) ?? Placement.Of(w);
        string why;
        Template t = TemplateFor(p.Model, prefab, out why);
        if (t == null && p.Model != w.Shield)
        {
            Note($"{w.Item}: the shield model '{p.Model}' could not be used ({why}); the built-in '{w.Shield}' instead");
            p = p.Clone();
            p.Model = w.Shield;
            t = TemplateFor(p.Model, prefab, out why);
        }
        if (t == null) { Skipped++; Note($"{w.Item} on '{Name(user)}': NO SHIELD, {why}"); return; }
        string where;
        Transform bone = p.Manual ? BoneOf(user, p.Bone) : null;
        if (bone != null)
        {
            PlaceManual(t, p, user);
            where = $"{(p.From == "file" ? "from the weapon file (his web page)" : "set by hand in the workshop")}: bone {(HybridBoneEnum)p.Bone} = {bone.name}";
        }
        else
        {
            Hand hand = HandOf(user, out why);
            if (hand == null) { Skipped++; Note($"{w.Item} on '{Name(user)}': NO SHIELD, {why}"); return; }
            Place(t, hand, user);
            where = (p.Manual ? $"the bone {(HybridBoneEnum)p.Bone} it was set on is not in this model, so " : "") + $"worked out from the hand: bone {(HybridBoneEnum)hand.Bone} = {hand.Wrist.name}, forearm {hand.Forearm:0.000} m";
        }
        prefab = t.Component;
        Swaps++;
        if (!Users.Contains(user)) Users.Add(user);
        Held[user.Pointer] = w;
        if (isLocalPlayer) { LocalUser = user; LocalWeapon = w; }
        Vector3 pp = t.Attachment.LocalTranslationOffset, r = t.Attachment.LocalRotationOffset;
        Note($"{w.Item} on '{Name(user)}'{(isLocalPlayer ? " (you)" : "")}: the game gets the model '{t.Root.name}' (the sword's own parts and the shield '{p.Model}'); "
            + $"{where}; at {pp.x:0.000} {pp.y:0.000} {pp.z:0.000}, turned {r.x:0} {r.y:0} {r.z:0}, "
            + $"{t.Shield.localScale.x * t.Data.Height * Math.Abs(user.transform.lossyScale.x * t.Root.transform.localScale.x):0.00} m tall; {t.About}");
    }

    static string Name(Component c) { try { return c.gameObject.name; } catch (Exception) { return "?"; } }

    static string _lastNote = "";
    static void Note(string line)
    {
        Status = line;
        if (line == _lastNote) return;
        _lastNote = line;
        Stage.Log("weapon model: " + line);
    }

    // ------------------------------------------------------------------ the hand

    /// <summary>The left wrist among the game's bones of this model, with what the shield's place needs.</summary>
    public static Hand HandOf(HybridEquipmentUser user, out string why)
    {
        why = null;
        HybridModelBonesComponent bones = user._HybridModelBonesComponent;
        if (bones == null) { why = "the model has no HybridModelBonesComponent"; return null; }
        var list = BonesOf(bones);
        var h = new Hand { Bone = -1 };
        var names = new List<string>();
        foreach (var (bone, t) in list)
        {
            string n = t == null ? "none" : t.name;
            if (names.Count < 32) names.Add($"{(HybridBoneEnum)bone}={n}");
            if (h.Bone < 0 && n == Wrist) { h.Bone = bone; h.Wrist = t; }
        }
        if (h.Bone < 0) { why = $"no bone the game knows is {Wrist} ({string.Join(", ", names)})"; return null; }
        Transform index = h.Wrist.Find(Index), pinky = h.Wrist.Find(Pinky);
        h.Elbow = h.Wrist.parent;
        if (index == null || pinky == null || h.Elbow == null) { why = $"{Wrist} has no {(index == null ? Index : pinky == null ? Pinky : "parent")}"; return null; }
        h.Index = index.localPosition;
        h.Pinky = pinky.localPosition;
        h.Forearm = Vf.Len(Vf.Sub(h.Wrist.position, h.Elbow.position));
        h.Scale = Math.Abs(h.Wrist.lossyScale.x);
        if (h.Scale < 1e-5f) h.Scale = 1f;
        if (h.Forearm < 0.05f || h.Forearm > 3f) { why = $"its forearm is {h.Forearm:0.000} m long"; return null; }
        return h;
    }

    /// <summary>HybridModelBonesComponent.Bones read in place: HybridBone { HybridBoneEnum Bone @0; Transform @8 }, 16 bytes each.</summary>
    public static List<(int Bone, Transform T)> BonesOf(HybridModelBonesComponent c)
    {
        var list = new List<(int, Transform)>();
        IntPtr obj = c.Pointer;
        IntPtr field = IL2CPP.GetIl2CppField(IL2CPP.il2cpp_object_get_class(obj), "Bones");
        if (field == IntPtr.Zero) return list;
        IntPtr arr = *(IntPtr*)((byte*)obj + IL2CPP.il2cpp_field_get_offset(field));
        if (arr == IntPtr.Zero) return list;
        long n = *(long*)((byte*)arr + 0x18);
        for (int i = 0; i < n && i < 64; i++)
        {
            byte* e = (byte*)arr + 0x20 + i * 0x10;
            IntPtr tp = *(IntPtr*)(e + 8);
            list.Add((*(int*)e, tp == IntPtr.Zero ? null : new Transform(tp)));
        }
        return list;
    }

    /// <summary>
    /// The shield's place in the wrist's frame (the frame the game puts an attachment in): position, turn, and its
    /// size as a scale of the mesh in world metres per model metre.
    /// </summary>
    public static void PoseOf(Hand h, Assets.ShieldData d, out Vector3 position, out Quaternion rotation, out float k)
    {
        float[] mid = Vf.Mul(Vf.Add(Vf.Of(h.Index), Vf.Of(h.Pinky)), 0.5f);
        float[] f = Vf.Norm(mid);                                           // towards the knuckles
        float[] t0 = Vf.Sub(h.Index, h.Pinky);
        float[] t = Vf.Norm(Vf.Add(t0, Vf.Mul(f, -Vf.Dot(t0, f))));         // the thumb's side
        float[] b = Vf.Norm(Vf.Cross(f, t));                               // the back of the (left) hand
        float turn = Plugin.ShieldTurn.Value * MathF.PI / 180f;
        if (turn != 0f) t = Vf.Norm(Vf.Add(Vf.Mul(t, MathF.Cos(turn)), Vf.Mul(Vf.Cross(b, t), MathF.Sin(turn))));
        float height = h.Forearm * ForearmsTall * Math.Max(0.2f, Plugin.ShieldSize.Value);
        k = height / Math.Max(0.05f, d.Height);
        float outwards = -(d.Back + HandleBar) * k + Plugin.ShieldOut.Value * 0.01f;      // world metres along the back of the hand
        float along = Plugin.ShieldAlong.Value * 0.01f;                                 // world metres towards the knuckles
        float[] p = Vf.Add(Vf.Mul(mid, GripAt), Vf.Add(Vf.Mul(b, outwards / h.Scale), Vf.Mul(f, along / h.Scale)));
        position = Vf.To(p);
        rotation = Quaternion.LookRotation(Vf.To(b), Vf.To(t));
    }

    static void Place(Template t, Hand hand, HybridEquipmentUser user)
    {
        PoseOf(hand, t.Data, out Vector3 pos, out Quaternion rot, out float k);
        t.Attachment.TargetBone = (HybridBoneEnum)hand.Bone;
        t.Attachment.LocalTranslationOffset = pos;
        t.Attachment.LocalRotationOffset = rot.eulerAngles;
        // the game parents the part keeping its world size: the model is made under the character's model, so the
        // shield's world size is that model's scale x the copy's root scale x this
        float above = Math.Abs(user.transform.lossyScale.x * t.Root.transform.localScale.x);
        if (above < 1e-5f) above = 1f;
        t.Shield.localScale = Vector3.one * (k / above);
    }

    static void PlaceManual(Template t, Placement p, HybridEquipmentUser user)
    {
        t.Attachment.TargetBone = (HybridBoneEnum)p.Bone;
        t.Attachment.LocalTranslationOffset = p.Position;
        t.Attachment.LocalRotationOffset = p.Rotation;
        float above = Math.Abs(user.transform.lossyScale.x * t.Root.transform.localScale.x);
        if (above < 1e-5f) above = 1f;
        t.Shield.localScale = Vector3.one * (p.Height / Math.Max(0.05f, t.Data.Height) / above);
    }

    /// <summary>The transform of one of the game's bones (HybridBoneEnum) of this model, or null.</summary>
    public static Transform BoneOf(HybridEquipmentUser user, int bone)
    {
        HybridModelBonesComponent c = user?._HybridModelBonesComponent;
        if (c == null) return null;
        foreach (var (b, t) in BonesOf(c)) if (b == bone && t != null) return t;
        return null;
    }

    /// <summary>Any model now wearing one of our shields (the workshop's fallback when the game never said "local").</summary>
    public static HybridEquipmentUser AnyHolder(out Catalog.Weapon w)
    {
        w = null;
        foreach (HybridEquipmentUser u in Users)
            if (u != null && !u.WasCollected && Held.TryGetValue(u.Pointer, out w) && LiveShields(u).Count > 0) return u;
        w = null;
        return null;
    }

    /// <summary>Our shields now on this model (under any of its bones).</summary>
    public static List<Transform> LiveShields(HybridEquipmentUser user)
    {
        var found = new List<Transform>();
        HybridModelBonesComponent c = user?._HybridModelBonesComponent;
        if (c == null) return found;
        var seen = new HashSet<IntPtr>();
        foreach (var (_, bone) in BonesOf(c))
        {
            if (bone == null || !seen.Add(bone.Pointer)) continue;
            for (int i = 0; i < bone.childCount; i++)
            {
                Transform s = bone.GetChild(i);
                if ((s.name ?? "").StartsWith(ShieldNode + "_", StringComparison.Ordinal)) found.Add(s);
            }
        }
        return found;
    }

    /// <summary>
    /// A shield already on a model takes a placement now: its model (mesh and maps in its own copy of the material),
    /// its bone, place, turn and height. The game's attachment stays what it is: the same object, only moved.
    /// </summary>
    public static string ApplyLive(HybridEquipmentUser user, Transform shield, Placement p)
    {
        ShieldMotion.Version++;     // (0.6.0) a move's correction on this shield starts again from the new place
        Assets.ShieldData d = Assets.Shield(p.Model);
        if (d == null) return $"model '{p.Model}': {Assets.Problem}";
        string kind = (shield.name ?? "").Substring(Math.Min((shield.name ?? "").Length, ShieldNode.Length + 1));
        MeshFilter mf = shield.gameObject.GetComponent(Il2CppType.Of<MeshFilter>())?.TryCast<MeshFilter>();
        if (kind != p.Model || (mf != null && (mf.sharedMesh == null || mf.sharedMesh.Pointer != d.Mesh.Pointer)))
        {
            MeshRenderer mr = shield.gameObject.GetComponent(Il2CppType.Of<MeshRenderer>())?.TryCast<MeshRenderer>();
            if (mf != null) mf.sharedMesh = d.Mesh;
            // the material is shared with the kept copy of the model (and every shield of that model): another copy for
            // the new maps, made from the same sword material, never the shared one changed in place
            Material m = mr != null ? mr.sharedMaterial : null;
            if (m != null) mr.sharedMaterial = MaterialFor(m, p.Model, d);
            shield.gameObject.name = ShieldNode + "_" + p.Model;
        }
        Transform bone = p.Manual ? BoneOf(user, p.Bone) : null;
        if (bone != null)
        {
            if (shield.parent == null || shield.parent.Pointer != bone.Pointer) shield.SetParent(bone, false);
            shield.localPosition = p.Position;
            shield.localRotation = Quaternion.Euler(p.Rotation.x, p.Rotation.y, p.Rotation.z);
            float bs = Math.Abs(bone.lossyScale.x);
            shield.localScale = Vector3.one * (p.Height / Math.Max(0.05f, d.Height) / (bs < 1e-5f ? 1f : bs));
            return null;
        }
        Hand hand = HandOf(user, out string why);
        if (hand == null) return why;
        if (shield.parent == null || shield.parent.Pointer != hand.Wrist.Pointer) shield.SetParent(hand.Wrist, false);
        PoseOf(hand, d, out Vector3 pos, out Quaternion rot, out float k);
        shield.localPosition = pos;
        shield.localRotation = rot;
        shield.localScale = Vector3.one * (k / hand.Scale);
        return null;
    }

    /// <summary>The automatic place (0.3.0's, from the hand) written out as a placement by hand: the workshop's start.</summary>
    public static Placement AutoAsManual(HybridEquipmentUser user, string model, out string why)
    {
        why = null;
        Assets.ShieldData d = Assets.Shield(model);
        if (d == null) { why = Assets.Problem; return null; }
        Hand hand = HandOf(user, out why);
        if (hand == null) return null;
        PoseOf(hand, d, out Vector3 pos, out Quaternion rot, out float k);
        return new Placement { Model = model, Manual = true, Bone = hand.Bone, Position = pos, Rotation = rot.eulerAngles, Height = k * d.Height };
    }

    /// <summary>(config read again) the shields on the models now take their variant's placement.</summary>
    public static void Refresh()
    {
        int moved = 0;
        var problems = new List<string>();
        foreach (HybridEquipmentUser user in Users.ToArray())
        {
            if (user == null || user.WasCollected) { Users.Remove(user); continue; }
            if (!Held.TryGetValue(user.Pointer, out Catalog.Weapon w)) continue;
            Placement p = Workshop.Current(w) ?? Placement.Of(w);
            foreach (Transform s in LiveShields(user))
            {
                string problem = ApplyLive(user, s, p);
                if (problem == null) moved++; else problems.Add(problem);
            }
        }
        Note($"config read again: {moved} shield(s) on models placed anew"
            + (problems.Count > 0 ? "; problems: " + string.Join("; ", problems) : "")
            + $" (auto place: size {Plugin.ShieldSize.Value}, turn {Plugin.ShieldTurn.Value}, out {Plugin.ShieldOut.Value} cm, along {Plugin.ShieldAlong.Value} cm)");
    }

    // ------------------------------------------------------------------ the copy of the weapon's model

    static Template TemplateFor(string kind, HybridEquipmentComponent source, out string why)
    {
        why = null;
        string key = kind + "|" + source.Pointer.ToInt64();
        if (Templates.TryGetValue(key, out Template have))
        {
            if (have.Alive && have.Data == Assets.Shield(kind)) return have;     // (a model imported anew: made anew)
            Destroy(have);
            Templates.Remove(key);
        }
        Assets.ShieldData d = Assets.Shield(kind);
        if (d == null) { why = Assets.Problem; return null; }
        if (_holder == null || _holder.WasCollected)
        {
            _holder = new GameObject("SwordShield weapon models");
            _holder.SetActive(false);                           // nothing below it ever wakes: the game's copies do
            UnityEngine.Object.DontDestroyOnLoad(_holder);
        }
        GameObject src = source.gameObject;
        // the non-generic Instantiate (a generic instance may be missing from the game's binary)
        GameObject root = UnityEngine.Object.Instantiate((UnityEngine.Object)src, _holder.transform, false)?.TryCast<GameObject>();
        if (root == null) { why = $"the model '{src.name}' could not be copied"; return null; }
        root.name = src.name + " + SwordShield " + kind;
        HybridEquipmentComponent comp = root.GetComponent(Il2CppType.Of<HybridEquipmentComponent>())?.TryCast<HybridEquipmentComponent>();
        if (comp == null) { UnityEngine.Object.Destroy(root); why = $"the copy of '{src.name}' has no HybridEquipmentComponent"; return null; }

        Renderer sword = FirstRenderer(root.transform);
        var go = new GameObject(ShieldNode + "_" + kind);
        Transform shield = go.transform;
        shield.SetParent(root.transform, false);
        if (sword != null) go.layer = sword.gameObject.layer;
        go.AddComponent(Il2CppType.Of<MeshFilter>()).Cast<MeshFilter>().sharedMesh = d.Mesh;
        MeshRenderer mr = go.AddComponent(Il2CppType.Of<MeshRenderer>()).Cast<MeshRenderer>();
        string about = MaterialInto(mr, sword, d, kind);
        if (sword != null)
        {
            mr.shadowCastingMode = sword.shadowCastingMode;
            mr.receiveShadows = sword.receiveShadows;
        }
        // the sword's renderer tag (what the game's renderer component sorts its renderers by), so the shield is
        // treated as the sword is
        RendererTagAsset tag = TagOf(sword != null ? sword.transform : null, root.transform);
        if (tag != null) go.AddComponent(Il2CppType.Of<RendererTagComponent>()).Cast<RendererTagComponent>().RendererTag = tag;
        HybridEquipmentAttachment att = go.AddComponent(Il2CppType.Of<HybridEquipmentAttachment>()).Cast<HybridEquipmentAttachment>();

        var t = new Template { Source = source.Pointer, Kind = kind, Root = root, Component = comp, Shield = shield, Attachment = att, Data = d, SourceRenderer = sword };
        t.About = $"{about}; renderer tag {(tag != null ? "'" + tag.name + "'" : "none (the model's default)")}";
        Templates[key] = t;
        Stage.Log($"weapon model: made '{root.name}': {Parts(root.transform)}; the shield {d.Vertices} vertices, {d.Triangles} triangles; {t.About}");
        return t;
    }

    /// <summary>The sword's first renderer (its blade), walked by hand: the client has no GetComponentsInChildren.</summary>
    static Renderer FirstRenderer(Transform root)
    {
        Renderer found = null;
        Walk(root, t =>
        {
            if (found != null) return;
            Renderer r = t.gameObject.GetComponent(Il2CppType.Of<Renderer>())?.TryCast<Renderer>();
            if (r != null && r.sharedMaterial != null) found = r;
        }, 0);
        return found;
    }

    static RendererTagAsset TagOf(Transform from, Transform root)
    {
        for (Transform t = from; t != null; t = t.parent)
        {
            RendererTagComponent c = t.gameObject.GetComponent(Il2CppType.Of<RendererTagComponent>())?.TryCast<RendererTagComponent>();
            if (c != null && c.RendererTag != null) return c.RendererTag;
            if (t == root) break;
        }
        HybridModelRendererComponent rc = root.gameObject.GetComponent(Il2CppType.Of<HybridModelRendererComponent>())?.TryCast<HybridModelRendererComponent>();
        return rc != null ? rc.DefaultRendererTag : null;
    }

    static readonly Dictionary<string, Material> Materials = new();
    internal static readonly string[] Maps = { "_BaseColorMap", "_MaskMap", "_NormalMap" };

    /// <summary>
    /// A copy of the sword's own material (the game's shader for weapons) with our maps, as the bandit's material took
    /// them in 0.2.0: _BaseColorMap, _MaskMap (R metallic, G occlusion, B smoothness), _NormalMap. What the shader has
    /// and has not is written to the log, so a shader with other names shows at once.
    /// </summary>
    static string MaterialInto(MeshRenderer mr, Renderer sword, Assets.ShieldData d, string kind)
    {
        Material game = sword != null ? sword.sharedMaterial : null;
        if (game == null) return "NO MATERIAL: the weapon's model has no renderer with a material";
        mr.sharedMaterial = MaterialFor(game, kind, d);
        var have = new List<string>();
        var lack = new List<string>();
        foreach (string p in Maps) (game.HasProperty(p) ? have : lack).Add(p);
        string shader = game.shader != null ? game.shader.name : "?";
        string text = $"material: a copy of the sword's '{game.name}' (shader '{shader}') with our maps {string.Join(", ", have)}";
        if (lack.Count > 0) text += $"; NOT IN THIS SHADER: {string.Join(", ", lack)} (its textures: {Textures(game.shader)})";
        try { string[] kw = game.shaderKeywords; if (kw != null) text += $"; the sword's keywords: {string.Join(" ", kw)}"; } catch (Exception) { }
        return text;
    }

    static readonly Dictionary<IntPtr, Material> GameMaterialOf = new();     // our copy -> the sword's material it came from
    static readonly Dictionary<IntPtr, Assets.ShieldData> MapsOf = new();     // our copy -> whose maps it carries

    /// <summary>Our copy of the sword's material with one shield's maps (one per shield model and sword material).</summary>
    static Material MaterialFor(Material game, string kind, Assets.ShieldData d)
    {
        if (GameMaterialOf.TryGetValue(game.Pointer, out Material first) && first != null && !first.WasCollected) game = first;
        string key = kind + "|" + game.Pointer.ToInt64();
        if (!Materials.TryGetValue(key, out Material m) || m == null || m.WasCollected)
        {
            m = new Material(game);
            m.name = "SwordShield shield " + kind;
            m.hideFlags = HideFlags.DontUnloadUnusedAsset;
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", Color.white);
            if (m.HasProperty("_NormalMap")) m.EnableKeyword("_NORMALMAP");
            if (m.HasProperty("_MaskMap")) m.EnableKeyword("_MASKMAP");
            Materials[key] = m;
            GameMaterialOf[m.Pointer] = game;
        }
        if (!MapsOf.TryGetValue(m.Pointer, out Assets.ShieldData had) || had != d)     // new, or the model imported anew
        {
            Texture2D[] maps = { d.Color, d.Mask, d.Normal };
            for (int i = 0; i < Maps.Length; i++) if (m.HasProperty(Maps[i])) m.SetTexture(Maps[i], maps[i]);
            MapsOf[m.Pointer] = d;
        }
        return m;
    }

    static string Textures(Shader s)
    {
        if (s == null) return "?";
        var names = new List<string>();
        int n = s.GetPropertyCount();
        for (int i = 0; i < n && names.Count < 24; i++)
            if ((int)s.GetPropertyType(i) == 4) names.Add(s.GetPropertyName(i));       // 4 = Texture
        return string.Join(", ", names);
    }

    static string Parts(Transform root)
    {
        var parts = new List<string>();
        Walk(root, t =>
        {
            if (parts.Count >= 12) return;
            HybridEquipmentAttachment a = t.gameObject.GetComponent(Il2CppType.Of<HybridEquipmentAttachment>())?.TryCast<HybridEquipmentAttachment>();
            if (a != null) parts.Add($"{t.name} on {a.TargetBone}");
        }, 0);
        return parts.Count == 0 ? "no attachments" : "attachments " + string.Join(", ", parts);
    }

    /// <summary>Every transform under t (the game's binary has no GetComponentsInChildren: walked by hand).</summary>
    public static void Walk(Transform t, Action<Transform> visit, int depth)
    {
        if (t == null || depth > 24) return;
        visit(t);
        for (int i = 0; i < t.childCount; i++) Walk(t.GetChild(i), visit, depth + 1);
    }
}

/// <summary>
/// The game's own call that puts a part of a character's look on it (a weapon's model among them). Checked with
/// methodaddr (2026-12-11): a function of its own in the client (0x7D790E0, 11264 bytes) and in the server
/// (0x7E3D770), shared with no other method; its parameters are classes, bools and one plain struct (AttachmentKey,
/// 24 bytes, all its fields in the interop copy), no generic struct.
/// </summary>
[HarmonyPatch(typeof(HybridEquipmentUser), nameof(HybridEquipmentUser.AddAttachment))]
internal static class WeaponModelPatch
{
    [HarmonyPrefix]
    static void Prefix(HybridEquipmentUser __instance, AttachmentKey attachmentKey, ref HybridEquipmentComponent prefab, bool isLocalPlayer)
    {
        try { WeaponModel.Swap(__instance, attachmentKey, ref prefab, isLocalPlayer); }
        catch (Exception ex) { Stage.Problem("giving the weapon's model its shield", ex); }
    }
}

/// <summary>Plain float vector math (no engine call beyond reading positions), for the shield's frame.</summary>
internal static class Vf
{
    public static float[] Of(Vector3 v) => new[] { v.x, v.y, v.z };
    public static Vector3 To(float[] a) => new Vector3(a[0], a[1], a[2]);
    public static float[] Sub(Vector3 a, Vector3 b) => new[] { a.x - b.x, a.y - b.y, a.z - b.z };
    public static float[] Add(float[] a, float[] b) => new[] { a[0] + b[0], a[1] + b[1], a[2] + b[2] };
    public static float[] Mul(float[] a, float k) => new[] { a[0] * k, a[1] * k, a[2] * k };
    public static float Dot(float[] a, float[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
    public static float Len(float[] a) => MathF.Sqrt(Dot(a, a));
    public static float[] Norm(float[] a) { float l = Len(a); return l < 1e-6f ? new[] { 0f, 0f, 1f } : Mul(a, 1f / l); }
    public static float[] Cross(float[] a, float[] b) => new[] { a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0] };
}
