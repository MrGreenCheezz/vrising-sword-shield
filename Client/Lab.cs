using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime;
using ProjectM;
using ProjectM.Hybrid;
using ProjectM.Transmog;
using Stunlock.Core;
using Stunlock.Sequencer;
using Unity.Entities;
using UnityEngine;

namespace SwordShield;

/// <summary>
/// (0.3.0) The lab's check of the weapon's model with the shield (SWORDSHIELD_CLIENT_LAB=1: the client part inside a
/// test server, whose binary has the same HybridEquipmentUser.AddAttachment as the client's). A made-up character
/// model with the vampire's hand (the joints' numbers from the dump) and a made-up sword model go through the GAME'S
/// OWN AddAttachment / RemoveAttachment, with our Harmony prefix in place: it shows offline that the hook runs, that
/// the game itself puts the shield on the wrist where we ask, that the shield's renderer is among the weapon's
/// renderers the game nests into the character's, and that the game's removal takes the shield away.
/// </summary>
internal static unsafe class Lab
{
    public static Action Pending;
    public static int PendingFrame;
    static int _ok, _bad;

    public static void Later(int frames, Action a) { Pending = a; PendingFrame = Time.frameCount + frames; }

    public static void RunPending()
    {
        Action a = Pending;
        Pending = null;
        try { a?.Invoke(); }
        catch (Exception ex) { _bad++; Line("FAILED later: " + ex); Line($"=== {_ok} ok, {_bad} failed (stopped)"); }
    }

    static void Line(string s) => Game.Log.LogInfo("SSTEST LAB weapon model: " + s);

    static void Check(bool good, string what)
    {
        if (good) _ok++; else _bad++;
        Line((good ? "ok   " : "FAIL ") + what);
    }

    static Transform Child(Transform parent, string name, Vector3 lp, Vector3 euler)
    {
        var go = new GameObject(name);
        Transform t = go.transform;
        t.SetParent(parent, false);
        t.localPosition = lp;
        t.localRotation = Quaternion.Euler(euler);
        return t;
    }

    /// <summary>HybridModelBonesComponent.Bones written in place (an array of HybridBone { Bone @0; Transform @8 }).</summary>
    static void SetBones(HybridModelBonesComponent c, params (HybridBoneEnum Bone, Transform T)[] bones)
    {
        IntPtr arr = IL2CPP.il2cpp_array_new(Il2CppClassPointerStore<HybridModelBonesComponent.HybridBone>.NativeClassPtr, (ulong)bones.Length);
        for (int i = 0; i < bones.Length; i++)
        {
            byte* e = (byte*)arr + 0x20 + i * 0x10;
            *(int*)e = (int)bones[i].Bone;
            IL2CPP.il2cpp_gc_wbarrier_set_field(arr, (IntPtr)(e + 8), bones[i].T.Pointer);
        }
        IntPtr obj = c.Pointer;
        IntPtr field = IL2CPP.GetIl2CppField(IL2CPP.il2cpp_object_get_class(obj), "Bones");
        IL2CPP.il2cpp_gc_wbarrier_set_field(obj, (IntPtr)((byte*)obj + IL2CPP.il2cpp_field_get_offset(field)), arr);
    }

    /// <summary>An empty array of the field's own type put in the field (what a real model has where we have nothing).</summary>
    static void EmptyArray(Il2CppSystem.Object obj, string fieldName)
    {
        IntPtr p = obj.Pointer;
        IntPtr field = IL2CPP.GetIl2CppField(IL2CPP.il2cpp_object_get_class(p), fieldName);
        IntPtr arrayClass = IL2CPP.il2cpp_class_from_type(IL2CPP.il2cpp_field_get_type(field));
        IntPtr arr = IL2CPP.il2cpp_array_new_specific(arrayClass, 0);
        IL2CPP.il2cpp_gc_wbarrier_set_field(p, (IntPtr)((byte*)p + IL2CPP.il2cpp_field_get_offset(field)), arr);
    }

    static int ArrayLength(Il2CppSystem.Object obj, string fieldName)
    {
        if (obj == null) return -1;
        IntPtr p = obj.Pointer;
        IntPtr field = IL2CPP.GetIl2CppField(IL2CPP.il2cpp_object_get_class(p), fieldName);
        if (field == IntPtr.Zero) return -2;
        IntPtr arr = *(IntPtr*)((byte*)p + IL2CPP.il2cpp_field_get_offset(field));
        return arr == IntPtr.Zero ? -1 : (int)*(long*)((byte*)arr + 0x18);
    }

    static Transform Find(Transform parent, string start)
    {
        for (int i = 0; i < parent.childCount; i++)
        {
            Transform c = parent.GetChild(i);
            if ((c.name ?? "").StartsWith(start, StringComparison.Ordinal)) return c;
        }
        return null;
    }

    static int Count(Transform parent, string start)
    {
        int n = 0;
        for (int i = 0; i < parent.childCount; i++) if ((parent.GetChild(i).name ?? "").StartsWith(start, StringComparison.Ordinal)) n++;
        return n;
    }

    static float Angle(Vector3 a, Vector3 b)
    {
        float[] x = Vf.Norm(Vf.Of(a)), y = Vf.Norm(Vf.Of(b));
        return MathF.Acos(Math.Clamp(Vf.Dot(x, y), -1f, 1f)) * 180f / MathF.PI;
    }

    static AttachmentKey Key(int item) => new AttachmentKey
    {
        EquipmentPrefabGUID = new PrefabGUID(item), EquipmentType = EquipmentType.Weapon, IsEquipment = true, TransmogIndex = 255,
    };

    public static void Weapons()
    {
        try { Run(); }
        catch (Exception ex) { _bad++; Line("FAILED: " + ex); Line($"=== {_ok} ok, {_bad} failed (stopped)"); }
    }

    static void Run()
    {
        // a made-up vampire: its root scaled (as a model may be), the left arm turned, the hand's joints as in the dump
        var model = new GameObject("SSLAB vampire model");
        model.SetActive(false);
        Transform root = model.transform;
        root.localScale = new Vector3(1.1f, 1.1f, 1.1f);
        Transform rootBone = Child(root, "Root_JNT", new Vector3(0, 1, 0), Vector3.zero);
        Transform elbow = Child(rootBone, "Left_Elbow_JNT", new Vector3(-0.35f, 0.1f, 0.1f), new Vector3(10, 20, 30));
        Transform wrist = Child(elbow, "Left_Wrist_JNT", new Vector3(-0.313119f, 0, 0), new Vector3(5, -15, 40));
        Transform index = Child(wrist, "Left_Index01_JNT", new Vector3(-0.117765f, 0.001497f, 0.048426f), Vector3.zero);
        Transform pinky = Child(wrist, "Left_Pinky01_JNT", new Vector3(-0.108505f, -0.003118f, -0.038637f), Vector3.zero);
        Transform weapon1 = Child(rootBone, "Weapon01_JNT", new Vector3(0.3f, 0, 0), Vector3.zero);
        model.AddComponent(Il2CppType.Of<HybridModelRendererComponent>());
        HybridModelBonesComponent bones = model.AddComponent(Il2CppType.Of<HybridModelBonesComponent>()).Cast<HybridModelBonesComponent>();
        HybridEquipmentUser user = model.AddComponent(Il2CppType.Of<HybridEquipmentUser>()).Cast<HybridEquipmentUser>();
        user.RootBone = rootBone;
        user.CollarColliderUsers = -1;
        // (the game's RemoveAttachment walks the cloak's colliders of every model: a vampire has the list)
        EmptyArray(user, "CloakColliders");
        EmptyArray(user, "CollarColliders");
        EmptyArray(user, "CloakBoneClothList");   // RemoveAttachment walks it with no null check
        SetBones(bones, (HybridBoneEnum.LeftHand, wrist), (HybridBoneEnum.LeftElbow, elbow), (HybridBoneEnum.Weapon01_RightUsually, weapon1));
        model.SetActive(true);
        Check(user._HybridModelBonesComponent != null && user._HybridModelRendererComponent != null, "the made-up model woke: the game's Awake found its bones and renderer components");

        // 1. the hand, as the shield's place needs it
        WeaponModel.Hand hand = WeaponModel.HandOf(user, out string why);
        Check(hand != null && hand.Bone == (int)HybridBoneEnum.LeftHand, $"the left wrist among the game's bones: {(hand != null ? ((HybridBoneEnum)hand.Bone).ToString() : why)}");
        if (hand == null) return;
        Check(Math.Abs(hand.Forearm - 0.313119f * 1.1f) < 0.002f, $"forearm {hand.Forearm:0.0000} m (0.313 x the model's 1.1)");

        // 2. a made-up sword model: root with the game's components, a blade on the right hand's weapon bone
        var prefabs = new GameObject("SSLAB prefabs");
        prefabs.SetActive(false);
        var sword = new GameObject("SSLAB sword model");
        sword.transform.SetParent(prefabs.transform, false);
        HybridEquipmentComponent swordComp = sword.AddComponent(Il2CppType.Of<HybridEquipmentComponent>()).Cast<HybridEquipmentComponent>();
        Prefab = swordComp;
        sword.AddComponent(Il2CppType.Of<HybridModelRendererComponent>());
        var blade = new GameObject("Sword_GEO");
        blade.transform.SetParent(sword.transform, false);
        Assets.ShieldData d = Assets.Shield("t03");
        blade.AddComponent(Il2CppType.Of<MeshFilter>()).Cast<MeshFilter>().sharedMesh = d?.Mesh;
        MeshRenderer bladeR = blade.AddComponent(Il2CppType.Of<MeshRenderer>()).Cast<MeshRenderer>();
        Shader any = Shader.Find("Hidden/InternalErrorShader") ?? Shader.Find("Standard");
        if (any != null) bladeR.sharedMaterial = new Material(any) { name = "SSLAB sword material" };
        Line($"the made-up sword's material: {(any != null ? "made with shader '" + any.name + "'" : "none (this server has no shader)")}");
        blade.AddComponent(Il2CppType.Of<HybridEquipmentAttachment>()).Cast<HybridEquipmentAttachment>().TargetBone = HybridBoneEnum.Weapon01_RightUsually;

        // 3. the game's own AddAttachment for OUR copper item: the prefix must hand it the model with the shield
        // (0.8.0) every weapon of the file now carries his place from the page: the steps below look at the place the mod
        // works out itself, so the file's place is put aside for the lab (ShieldMoves checks the file's place on its own)
        PackShield.Place filePlace = Catalog.Copper.ShieldPlace;
        Catalog.Copper.ShieldPlace = null;
        int before = WeaponModel.Swaps;
        AttachmentKey ours = Key(Catalog.Copper.Guid);
        user.AddAttachment(ours, swordComp, true, true, new TransmogColors());
        Check(WeaponModel.Swaps == before + 1, $"our prefix ran inside the game's AddAttachment and swapped the model ({WeaponModel.Status})");
        Transform shield = Find(wrist, WeaponModel.ShieldNode + "_t03");
        Check(shield != null, "the GAME put the shield on the left wrist");
        Check(Find(weapon1, "Sword_GEO") != null, "the game put the sword's own blade on the right hand's weapon bone");
        if (shield != null)
        {
            WeaponModel.PoseOf(hand, d, out Vector3 pos, out Quaternion rot, out float k);
            Vector3 lp = shield.localPosition;
            Check(Vf.Len(Vf.Sub(lp, pos)) < 1e-4f, $"at the place we asked: {lp.x:0.0000} {lp.y:0.0000} {lp.z:0.0000}");
            // its face looks where the back of the hand looks: Cross(towards the knuckles, the thumb's side), in the world
            Vector3 mid = (index.position + pinky.position) * 0.5f;
            float[] f = Vf.Norm(Vf.Sub(mid, wrist.position));
            float[] t0 = Vf.Sub(index.position, pinky.position);
            float[] t = Vf.Norm(Vf.Add(t0, Vf.Mul(f, -Vf.Dot(t0, f))));
            Vector3 back = Vf.To(Vf.Cross(f, t));
            Vector3 face = shield.rotation * Vector3.forward, top = shield.rotation * Vector3.up;
            Check(Angle(face, back) < 1f, $"its face looks where the back of the hand looks ({Angle(face, back):0.0} deg off)");
            Check(Angle(top, Vf.To(t)) < 1f + Math.Abs(Plugin.ShieldTurn.Value), $"its top towards the thumb ({Angle(top, Vf.To(t)):0.0} deg off)");
            float tall = shield.lossyScale.x * d.Height;
            Check(Math.Abs(tall - hand.Forearm * WeaponModel.ForearmsTall * Plugin.ShieldSize.Value) < 0.005f, $"{tall:0.000} m tall in the world (two forearms x size {Plugin.ShieldSize.Value})");
            // the fist inside the handle: the hand's bone line is on the shield's back side, near the handle
            float[] rel = Vf.Sub(shield.position, mid);
            Check(Vf.Dot(rel, Vf.Of(back)) > 0.01f, $"the shield stands {Vf.Dot(rel, Vf.Of(back)):0.000} m out from the hand, on the back of the hand's side");
        }
        HybridModelRendererComponent own = user._HybridModelRendererComponent;
        int nested = own._NestedRenderers != null ? own._NestedRenderers.Count : -1;
        Check(nested == 1, $"the game nested the weapon's renderer component into the character's ({nested})");
        Transform instance = Find(root, "SSLAB sword model");
        HybridModelRendererComponent weaponRenderers = instance != null ? instance.gameObject.GetComponent(Il2CppType.Of<HybridModelRendererComponent>())?.TryCast<HybridModelRendererComponent>() : null;
        int data = ArrayLength(weaponRenderers, "_RendererData");
        Check(data == 2, $"the weapon's renderer component holds the blade AND the shield ({data} renderers), so the character's effects reach the shield");
        int attachments = instance != null ? ArrayLength(instance.gameObject.GetComponent(Il2CppType.Of<HybridEquipmentComponent>()), "Attachments") : -1;
        Check(attachments == 2, $"the weapon's model lists {attachments} attachments (blade, shield)");

        // 4. the game's copper sword itself (another item): no shield
        AttachmentKey game = Key(Catalog.CopperSwordItem);
        user.AddAttachment(game, swordComp, true, true, new TransmogColors());
        Check(Count(wrist, WeaponModel.ShieldNode) == 1 && Count(weapon1, "Sword_GEO") == 2, "the game's own copper sword got no shield");

        // 5. the game's RemoveAttachment for ours: the shield goes with the weapon (destroyed at the frame's end)
        user.RemoveAttachment(ours);
        Later(3, () =>
        {
            Check(Count(wrist, WeaponModel.ShieldNode) == 0, "the game's RemoveAttachment took the shield away");
            Check(Count(weapon1, "Sword_GEO") == 1, "and only our weapon's blade (the game's sword stays)");
            int left = own._NestedRenderers != null ? own._NestedRenderers.Count : -1;
            Check(left == 1, $"one weapon renderer component left nested ({left})");
            // 6. ours again: the kept copy of the model is used, the shield comes back
            int made = WeaponModel.Swaps;
            user.AddAttachment(ours, swordComp, true, true, new TransmogColors());
            Check(WeaponModel.Swaps == made + 1 && Count(wrist, WeaponModel.ShieldNode) == 1, "put on again: the shield is back");
            Workshop(user, root, wrist, elbow, ours, d, () => ShieldMoves(user, wrist, elbow, ours, d, () =>
            {
                user.RemoveAttachment(ours);
                user.RemoveAttachment(game);
                Later(3, () =>
                {
                    Check(Count(wrist, WeaponModel.ShieldNode) == 0 && Count(elbow, WeaponModel.ShieldNode) == 0 && Count(weapon1, "Sword_GEO") == 0, "both taken off: nothing left on the hands");
                    StuckAxeLab(swordComp);
                    UnityEngine.Object.Destroy(model);
                    UnityEngine.Object.Destroy(prefabs);
                    Catalog.Copper.ShieldPlace = filePlace;
                    Line($"=== {_ok} ok, {_bad} failed");
                });
            }));
        });
    }

    /// <summary>
    /// (0.4.0) The workshop's ground: a shield model from a folder, a placement by hand written to the config and taken
    /// by the shield on the model (the «Сохранить» path) and by the game's next AddAttachment, the bone switch's math.
    /// </summary>
    static void Workshop(HybridEquipmentUser user, Transform root, Transform wrist, Transform elbow, AttachmentKey ours, Assets.ShieldData d, Action then)
    {
        const string temp = "sslab_t03copy";
        string dir = System.IO.Path.Combine(Assets.ModelsFolder, temp);
        bool madeModels = !System.IO.Directory.Exists(Assets.ModelsFolder);
        System.IO.Directory.CreateDirectory(dir);
        foreach (var (inDll, file) in new[] { ("shield_t03.vtx", "part0.vtx"), ("shield_t03.idx", "part0.idx"), ("shield_t03_bc.png", "shield_bc.png"), ("shield_t03_mask.png", "shield_mask.png"), ("shield_t03_n_game.png", "shield_n_game.png") })
            System.IO.File.WriteAllBytes(System.IO.Path.Combine(dir, file), Assets.Bytes(inDll));
        Placement auto = new Placement { Model = Catalog.Copper.Shield };
        Action restore = () =>
        {
            Placement.Write(Catalog.Copper, auto, Plugin.Settings);
            try { System.IO.Directory.Delete(dir, true); if (madeModels) System.IO.Directory.Delete(Assets.ModelsFolder, false); } catch (Exception ex) { Line("could not remove the made-up model folder: " + ex.Message); }
        };
        try
        {
            // 7. a model from a folder of BepInEx\SwordShield\models
            List<string> names = Assets.ModelNames();
            Check(names.Count >= 2 && names.Contains("t03") && names.Contains("u08") && names.Contains(temp), $"the models there are: {string.Join(", ", names)}");
            Assets.ShieldData f = Assets.Shield(temp);
            Check(f != null && f.Vertices == d.Vertices && f.Triangles == d.Triangles && f.Color != null && f.Mask != null && f.Normal != null, $"the folder's model read: {(f != null ? f.Vertices + " vertices, " + f.Triangles + " triangles" : Assets.Problem)}");
            Check(Assets.Shield("no_such_shield") == null, $"a model that is not there: no model ({Assets.Problem})");

            Transform live = Find(wrist, WeaponModel.ShieldNode + "_t03");
            MeshRenderer lr = live != null ? live.gameObject.GetComponent(Il2CppType.Of<MeshRenderer>())?.TryCast<MeshRenderer>() : null;
            Material before = lr != null ? lr.sharedMaterial : null;
            string beforeName = before != null ? before.name : "?";
            string problem = live != null ? WeaponModel.ApplyLive(user, live, new Placement { Model = temp }) : "no live shield";
            MeshFilter mf = live != null ? live.gameObject.GetComponent(Il2CppType.Of<MeshFilter>())?.TryCast<MeshFilter>() : null;
            Check(problem == null && live.name == WeaponModel.ShieldNode + "_" + temp && mf != null && f != null && mf.sharedMesh.Pointer == f.Mesh.Pointer, $"the shield on the hand took the folder's model at once ({problem ?? live.name})");
            Material after = lr != null ? lr.sharedMaterial : null;
            Check(before != null && after != null && after.Pointer != before.Pointer && before.name == beforeName && after.name.EndsWith(temp, StringComparison.Ordinal), $"in a material of its own ('{(after != null ? after.name : "?")}'), the kept model's '{beforeName}' untouched");
            // the same name imported again while the game runs (the import script over the folder): read anew
            System.IO.File.SetLastWriteTimeUtc(System.IO.Path.Combine(dir, "part0.vtx"), DateTime.UtcNow.AddSeconds(5));
            Assets.ShieldData f2 = Assets.Shield(temp);
            problem = WeaponModel.ApplyLive(user, live, new Placement { Model = temp });
            Check(problem == null && f2 != null && f2 != f && mf.sharedMesh.Pointer == f2.Mesh.Pointer && lr.sharedMaterial.Pointer == after.Pointer && Assets.Shield(temp) == f2,
                $"imported anew under the same name: read anew once, the shield took the new mesh in the same material ({problem ?? "ok"})");
            f = f2;

            // 8. a placement by hand, saved: on the elbow, 1 2 3 cm, turned 10 20 30, 0.5 m tall
            var hand = new Placement { Model = temp, Manual = true, Bone = (int)HybridBoneEnum.LeftElbow, Position = new Vector3(0.01f, 0.02f, 0.03f), Rotation = new Vector3(10f, 20f, 30f), Height = 0.5f };
            Placement.Write(Catalog.Copper, hand, Plugin.Settings);
            Placement back = Placement.Of(Catalog.Copper);
            Check(back.Manual && back.Model == temp && back.Bone == hand.Bone && Vf.Len(Vf.Sub(back.Position, hand.Position)) < 1e-6f && Vf.Len(Vf.Sub(back.Rotation, hand.Rotation)) < 1e-4f && Math.Abs(back.Height - 0.5f) < 1e-6f,
                $"written to the config and read back: {back.Model}, {(HybridBoneEnum)back.Bone}, {Placement.Format(back.Position)}, {Placement.Format(back.Rotation)}, {back.Height}");
            WeaponModel.Refresh();
            CheckPlaced(elbow, temp, f, "after «Сохранить» the shield on the model moved");

            // 9. the bone switch keeps the shield where it is in the world
            Transform probe = Child(wrist, "SSLAB probe", new Vector3(0.05f, -0.02f, 0.11f), new Vector3(33, -71, 12));
            SwordShield.Workshop.Rebase(wrist, elbow, probe.localPosition, Q.From(probe.localRotation), out Vector3 np, out Q nr);
            Transform probe2 = Child(elbow, "SSLAB probe 2", np, Vector3.zero);
            probe2.localRotation = nr.ToUnity();
            float dp = Vf.Len(Vf.Sub(probe.position, probe2.position));
            double dr = (Q.From(probe.rotation).Inverse * Q.From(probe2.rotation)).AngleDeg;
            Check(dp < 1e-4f && dr < 0.05, $"a bone switch keeps the world pose: {dp * 1000:0.000} mm, {dr:0.000} deg off");
            UnityEngine.Object.Destroy(probe.gameObject);
            UnityEngine.Object.Destroy(probe2.gameObject);
        }
        catch (Exception) { restore(); throw; }

        // 10. the game's next AddAttachment takes the saved placement
        user.RemoveAttachment(ours);
        Later(3, () =>
        {
            try
            {
                Check(Count(wrist, WeaponModel.ShieldNode) == 0 && Count(elbow, WeaponModel.ShieldNode) == 0, "taken off: no shield on the wrist or the elbow");
                int made = WeaponModel.Swaps;
                user.AddAttachment(ours, Prefab, true, true, new TransmogColors());
                Check(WeaponModel.Swaps == made + 1, $"put on again ({WeaponModel.Status})");
                CheckPlaced(elbow, temp, Assets.Shield(temp), "the GAME hung it by the saved placement");
                Check(Count(wrist, WeaponModel.ShieldNode) == 0, "and not on the wrist");
            }
            finally { restore(); }
            Placement now = Placement.Of(Catalog.Copper);
            Check(!now.Manual && now.Model == Catalog.Copper.Shield, $"the config back to auto ({now.Model}, by hand {now.Manual})");
            WeaponModel.Refresh();
            Check(Count(wrist, WeaponModel.ShieldNode) == 1 && Count(elbow, WeaponModel.ShieldNode) == 0, "back to auto: the shield on the model went back to the wrist");
            then();
        });
    }

    static HybridEquipmentComponent Prefab;

    /// <summary>
    /// (0.6.0) The weapon file's shield fields (his web page): the place «shieldPlace» taken by the shield on the model
    /// and by the game's next AddAttachment; a move's corrections «shieldKeys» computed number for number as the page
    /// does (the page's own numbers for the same keys, 2026-12-12), laid on the shield and taken off exactly.
    /// </summary>
    static void ShieldMoves(HybridEquipmentUser user, Transform wrist, Transform elbow, AttachmentKey ours, Assets.ShieldData d, Action then)
    {
        // 11. the math against the page (web/shield.js eulerQ / correctionAt, read from the page in the browser)
        (double[] E, double[] Q4)[] euler =
        {
            (new[] { 10.0, 20, 30 }, new[] { 0.127679, 0.144878, 0.239298, 0.951549 }),
            (new[] { -86.86, -170.02, -7.51 }, new[] { -0.012289, -0.725825, -0.687529, 0.018180 }),
            (new[] { -45.0, 0, 0 }, new[] { -0.382683, 0, 0, 0.923880 }),
        };
        double worst = 0, worstUnity = 0;
        foreach (var (e, q4) in euler)
        {
            Q ours4 = Q.Euler(e[0], e[1], e[2]);
            worst = Math.Max(worst, Math.Abs(ours4.X - q4[0]) + Math.Abs(ours4.Y - q4[1]) + Math.Abs(ours4.Z - q4[2]) + Math.Abs(ours4.W - q4[3]));
            worstUnity = Math.Max(worstUnity, (ours4.Inverse * Q.From(Quaternion.Euler((float)e[0], (float)e[1], (float)e[2]))).AngleDeg);
        }
        Check(worst < 1e-5 && worstUnity < 0.01, $"own Euler turns = the page's ({worst:0.0e0} off) = the game's Quaternion.Euler ({worstUnity:0.0000} deg off)");

        var keys = new List<PackShield.Key>
        {
            new PackShield.Key { T = 0.5f, Position = new[] { -2.8f, 8.8f, 1.4f }, Rotation = new[] { -25.69f, -25.6f, 11.74f } },
            new PackShield.Key { T = 0.2917f, Position = new[] { -4.5f, 14.1f, 2.2f }, Rotation = new[] { -45f, 0f, 0f } },
        };
        double[][] page =
        {
            new[] { 0, 0.000000, 0.000000, 0.000000, 0.000000, 0.000000, 0.000000, 1.000000 },
            new[] { 0.1, -0.012240, 0.038351, 0.005984, -0.106609, 0.000000, 0.000000, 0.994301 },
            new[] { 0.2917, -0.045000, 0.141000, 0.022000, -0.382683, 0.000000, 0.000000, 0.923880 },
            new[] { 0.4, -0.035992, 0.112917, 0.017761, -0.308265, -0.102863, 0.025750, 0.945372 },
            new[] { 0.5, -0.028000, 0.088000, 0.014000, -0.237744, -0.192700, 0.048239, 0.950798 },
            new[] { 0.75, -0.014000, 0.044000, 0.007000, -0.120362, -0.097558, 0.024422, 0.987623 },
            new[] { 1.0, 0.000000, 0.000000, 0.000000, 0.000000, 0.000000, 0.000000, 1.000000 },
        };
        ShieldMotion.Key[] prepared = ShieldMotion.Prepare(keys, 1.0);
        double posOff = 0, turnOff = 0;
        foreach (double[] row in page)
        {
            ShieldMotion.At(prepared, row[0], out V cp, out Q cr);
            posOff = Math.Max(posOff, (cp - new V(row[1], row[2], row[3])).Length);
            turnOff = Math.Max(turnOff, (cr.Inverse * new Q(row[4], row[5], row[6], row[7]).Normalized).AngleDeg);
        }
        Check(prepared.Length == 4 && posOff < 2e-6 && turnOff < 0.01, $"a move's correction at 7 moments = the page's: {posOff * 1000:0.0000} mm, {turnOff:0.0000} deg off ({prepared.Length} keys with the empty ones at 0 and 1 s)");

        // 12. the weapon file's place: on the elbow, 1 2 3 cm, turned 10 20 30, 0.5 m tall (the config says auto)
        Catalog.Weapon w = Catalog.Copper;
        PackShield.Place original = w.ShieldPlace;
        Action restore = () => { w.ShieldPlace = original; WeaponModel.Refresh(); };
        try
        {
            w.ShieldPlace = new PackShield.Place { Bone = "LeftElbow", Position = new[] { 1f, 2f, 3f }, Rotation = new[] { 10f, 20f, 30f }, Height = 0.5f };
            Placement p = Placement.Of(w);
            Check(p.Manual && p.From == "file" && p.Bone == (int)HybridBoneEnum.LeftElbow && Math.Abs(p.Height - 0.5f) < 1e-6f, $"the config auto, the file has a place: it is taken ({p.From}, {(HybridBoneEnum)p.Bone}, {Placement.Format(p.Position)} m, {Placement.Format(p.Rotation)}, {p.Height} m)");
            WeaponModel.Refresh();
            CheckPlaced(elbow, "t03", d, "the shield on the model moved to the file's place");
        }
        catch (Exception) { restore(); throw; }

        // 13. the game's next AddAttachment hangs it by the file's place
        user.RemoveAttachment(ours);
        Later(3, () =>
        {
            try
            {
                int made = WeaponModel.Swaps;
                user.AddAttachment(ours, Prefab, true, true, new TransmogColors());
                Check(WeaponModel.Swaps == made + 1 && WeaponModel.Status.Contains("from the weapon file"), $"put on again: «{WeaponModel.Status}»");
                CheckPlaced(elbow, "t03", d, "the GAME hung it by the file's place");
                Transform shield = Find(elbow, WeaponModel.ShieldNode + "_t03");
                if (shield == null) { Check(false, "no shield on the elbow for the corrections"); return; }
                Vector3 basePos = shield.localPosition;
                Q baseRot = Q.From(shield.localRotation);

                // 14. a move's corrections laid on that shield (ShieldMotion, as Performer drives it once a frame)
                var joints = new Dictionary<string, Transform> { ["Left_Wrist_JNT"] = wrist, ["Left_Elbow_JNT"] = elbow };
                var m = new ShieldMotion(joints);
                m.Start(keys, 1.0, 0.1);
                m.Update(0, 1, 1.0);
                Check(Vf.Len(Vf.Sub(shield.localPosition, basePos)) < 1e-6f && m.Frames == 0, "at the move's start the shield is on its place, nothing laid on");
                m.Update(0.2917, 1, 0.016);
                V want = V.From(basePos) + baseRot.Rotate(new V(-0.045, 0.141, 0.022));
                double dp = (V.From(shield.localPosition) - want).Length, turn = (baseRot.Inverse * Q.From(shield.localRotation)).AngleDeg;
                Check(dp < 1e-5 && Math.Abs(turn - 45) < 0.01 && m.Frames == 1, $"at the key (0.2917 s): {(V.From(shield.localPosition) - V.From(basePos)).Length * 100:0.00} cm from its place in the bone's units (the page: 14.96), turned {turn:0.00} deg (45)");
                m.Update(0.2917, 0.5, 0.016);
                double half = (V.From(shield.localPosition) - V.From(basePos)).Length * 100;
                Check(Math.Abs(half - 7.48) < 0.01, $"our animation half on the model: half the shift ({half:0.00} cm)");
                m.Update(0.2917, 1, 0.016);
                m.Start(null, 1.0, 0.1);           // another move cuts it: from the correction of the moment, over its fade
                m.Update(0.0, 1, 0.05);
                double faded = (V.From(shield.localPosition) - V.From(basePos)).Length * 100;
                Check(Math.Abs(faded - 7.48) < 0.01, $"a move with no keys cuts it: halfway back after half its fade ({faded:0.00} cm)");
                m.Update(0.1, 1, 0.05);
                double back = Vf.Len(Vf.Sub(shield.localPosition, basePos)) * 1000, backTurn = (baseRot.Inverse * Q.From(shield.localRotation)).AngleDeg;
                Check(back < 1e-3 && backTurn < 1e-3, $"and on its place at the fade's end: {back:0.0000} mm, {backTurn:0.0000} deg off");

                m.Start(keys, 1.0, 0.1);
                m.Update(0.2917, 1, 1.0);
                m.Stop();
                Check(Vf.Len(Vf.Sub(shield.localPosition, basePos)) < 1e-6f, "the model let go mid-correction (Stop): the shield back on its place at once");

                // the workshop moves the shield while a correction is on: its new place is kept, not ours put back
                m.Start(keys, 1.0, 0.1);
                m.Update(0.2917, 1, 1.0);
                string problem = WeaponModel.ApplyLive(user, shield, new Placement { Model = "t03" });
                Vector3 moved = shield.localPosition;
                m.Update(-1, 0, 1.0);
                Check(problem == null && shield.parent != null && shield.parent.Pointer == wrist.Pointer && Vf.Len(Vf.Sub(shield.localPosition, moved)) < 1e-6f, $"the workshop moved it mid-correction: the new place kept ({problem ?? "on " + shield.parent.name})");
                Check(m.Problem.Length == 0, $"no trouble in the corrections ({(m.Problem.Length > 0 ? m.Problem : "none")})");
            }
            finally { restore(); }
            Placement now = Placement.Of(w);
            Check(now.From == "auto" && !now.Manual && Count(wrist, WeaponModel.ShieldNode) == 1 && Count(elbow, WeaponModel.ShieldNode) == 0, $"the file's place taken away: the shield back to the mod's own place on the wrist ({now.From})");
            then();
        });
    }

    /// <summary>
    /// (0.11.1) The axe shown in a creature: a model the game would hand over is remembered (the lab's sword stands in
    /// for the axe), an instance of our "stick" effect attached to something in the world gets it at that thing's
    /// chest, and loses it when the effect is gone.
    /// </summary>
    static void StuckAxeLab(HybridEquipmentComponent weapon)
    {
        try
        {
            StuckAxes.Tick(true);
            int before = StuckAxes.Count;
            StuckAxes.Remember(weapon, "the lab's sword");
            Copy stick = Copies.Get("TA_Stuck_Buff");
            Entity target = Entity.Null;
            foreach (Entity e in Tools.QueryWith(EntityQueryOptions.Default, Il2CppType.Of<Unity.Transforms.LocalToWorld>(), Il2CppType.Of<Unity.Transforms.Translation>(), Il2CppType.Of<Stunlock.Core.PrefabGUID>())) { target = e; break; }
            if (stick == null || !stick.Ok || target == Entity.Null) { Check(false, $"the stuck axe lab: the effect copy {(stick != null && stick.Ok ? "is there" : "is MISSING")}, something to put it on {(target != Entity.Null ? "found" : "NOT found")}"); return; }
            Entity buff = Game.EM.Instantiate(stick.Entity);
            Raw.Comp a = Raw.Find(buff, "Attach", true);
            if (a.Data != null && a.Size >= 8) *(Entity*)a.Data = target;
            // a just made entity carries SpawnTag until the game has taken it in, and a query that does not name
            // SpawnTag does not see it (measured 0.11.1: Buff alone 0 found, SpawnTag + Buff 1); a live effect has none
            if (Game.EM.HasComponent<SpawnTag>(buff)) Game.EM.RemoveComponent<SpawnTag>(buff);
            StuckAxes.Tick(true);
            Unity.Mathematics.float3 tp = Game.EM.GetComponentData<Unity.Transforms.LocalToWorld>(target).Position;
            bool whole = StuckAxes.First(out Vector3 at, out string about);
            float gap = Vf.Len(Vf.Sub(at, new Vector3(tp.x, tp.y, tp.z)));
            Check(before == 0 && StuckAxes.HasModel && StuckAxes.Count == 1 && whole && Math.Abs(gap - 1.275f) < 0.02f,
                $"an axe is shown in a creature that has our stick effect: {StuckAxes.Count} shown ({about}), {gap:0.000} m from the creature's feet (1.25 m up, 0.25 m out); the model: {StuckAxes.Source}; the look: {StuckAxes.LastScan}");
            Game.EM.DestroyEntity(buff);
            StuckAxes.Tick(true);
            Check(StuckAxes.Count == 0, $"the effect gone: {StuckAxes.Count} axe(s) shown");
        }
        catch (Exception ex) { Check(false, "the stuck axe lab threw: " + ex); }
    }

    static void CheckPlaced(Transform bone, string model, Assets.ShieldData f, string what)
    {
        Transform s = Find(bone, WeaponModel.ShieldNode + "_" + model);
        if (s == null || f == null) { Check(false, what + ": no shield '" + model + "' under " + bone.name); return; }
        Vector3 lp = s.localPosition;
        double turn = (Q.From(s.localRotation).Inverse * Q.From(Quaternion.Euler(10f, 20f, 30f))).AngleDeg;
        float tall = s.lossyScale.x * f.Height;
        Check(Vf.Len(Vf.Sub(lp, new Vector3(0.01f, 0.02f, 0.03f))) < 1e-4f && turn < 0.05 && Math.Abs(tall - 0.5f) < 0.002f,
            $"{what}: under {bone.name} at {lp.x * 100:0.00} {lp.y * 100:0.00} {lp.z * 100:0.00} cm, turned {turn:0.000} deg off 10 20 30, {tall:0.000} m tall");
    }
}
