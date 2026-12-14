using System;
using System.Collections.Generic;
using HarmonyLib;
using ProjectM;
using Stunlock.Sequencer;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;

namespace SwordShield;

/// <summary>
/// (0.4.0) The workshop: he places the shield himself, on his own character, in the game. His words 2026-12-11:
/// «может реально сделать инструмент чтобы упростить импорты моделей, анимаций, привязок, ты буквально гадаешь а я бы
/// мог попробовать, повертеть и найти места куда привязать и в какой виде и размере». Stage 1: the shield's model, the
/// bone it hangs on, its place, turn and height; the shield on his hand changes at once; «Сохранить» writes the numbers
/// into the config ([Place Txx], Placement.cs), which every later weapon of that variant takes.
///
/// Opened and closed with [Workshop] Key (Num * by default: the game binds no key of the number pad). The window is
/// Unity's own immediate GUI (IMGUI: present in the client, unity default resources carry its look); a click on it is
/// kept from the game (WorkshopClickPatch). Keys while it is open (NumLock on; plain keys, no modifier: Shift with
/// the number pad turns its keys into arrows in Windows, Ctrl / Alt / Shift are the game's):
///   Num 4 / 6, 8 / 2, 7 / 9   along the screen: left / right, down / up, towards / away from the camera;
///   Num 0                     moving or turning (turning: around the same screen axes);
///   Num + / -                 bigger / smaller;  Num 5  the step (fine, middle, coarse);
///   Num Enter                 save;  Num .  back to the saved numbers.
/// The window's buttons move and turn along the shield's OWN axes (its right, its top, its face).
/// </summary>
internal static class Workshop
{
    public static bool Open { get; private set; }

    static Catalog.Weapon _weapon;
    static HybridEquipmentUser _user;
    static Transform _shield;
    static Placement _edit;          // bone-local numbers, as the game puts an attachment
    static Q _rot;                   // _edit.Rotation as a quaternion (no drift from going through Euler angles)
    static bool _dirty, _fromAuto, _turning;
    static int _step = 1;
    static string _status = "", _saved = "";
    static float _nextFind, _x = 24f, _y = 160f, _w = 470f, _h = 100f;
    static List<string> _models = new();
    static List<(int Bone, Transform T)> _bones = new();

    static readonly string[] StepNames = { "мелкий", "средний", "крупный" };
    static readonly float[] StepCm = { 0.25f, 1f, 5f }, StepDeg = { 1f, 5f, 15f }, StepHeight = { 0.01f, 0.05f, 0.1f };
    static readonly float[] SpeedCm = { 3f, 12f, 40f }, SpeedDeg = { 20f, 60f, 180f }, SpeedSize = { 0.15f, 0.4f, 1f };

    /// <summary>What the workshop holds for this variant now, while it holds unsaved changes (else null: the config).</summary>
    public static Placement Current(Catalog.Weapon w) => Open && _dirty && _edit != null && w == _weapon ? _edit : null;

    /// <summary>True while the cursor is over the window (clicks there are kept from the game).</summary>
    public static bool CursorOver
    {
        get
        {
            if (!Open) return false;
            float s = Scale;
            Vector3 m = Input.mousePosition;
            float mx = m.x / s, my = (Screen.height - m.y) / s;
            return mx >= _x && mx <= _x + _w && my >= _y && my <= _y + _h;
        }
    }

    static float Scale => Math.Max(1f, Screen.height / 1080f);

    // ------------------------------------------------------------------ every frame (Update)

    public static void Tick()
    {
        KeyCode key = Plugin.WorkshopKey.Value;
        if (key != KeyCode.None && Input.GetKeyDown(key))
        {
            Open = !Open;
            Stage.Log($"workshop {(Open ? "opened" : "closed")}{(Open ? "" : _dirty ? " with UNSAVED changes (kept until the game puts the weapon on again)" : "")}");
            if (Open) { _nextFind = 0f; Find(force: true); }
        }
        if (!Open) return;
        if (Time.realtimeSinceStartup >= _nextFind) Find(force: false);
        if (_edit == null || _shield == null) return;

        if (Input.GetKeyDown(KeyCode.KeypadEnter)) { Save(); return; }
        if (Input.GetKeyDown(KeyCode.KeypadPeriod)) { Load(); _status = "вернул числа из настроек"; return; }
        if (Input.GetKeyDown(KeyCode.Keypad0)) _turning = !_turning;
        if (Input.GetKeyDown(KeyCode.Keypad5)) _step = (_step + 1) % StepNames.Length;
        float dt = Math.Min(0.1f, Time.unscaledDeltaTime);
        int x = (Input.GetKey(KeyCode.Keypad6) ? 1 : 0) - (Input.GetKey(KeyCode.Keypad4) ? 1 : 0);
        int y = (Input.GetKey(KeyCode.Keypad8) ? 1 : 0) - (Input.GetKey(KeyCode.Keypad2) ? 1 : 0);
        int z = (Input.GetKey(KeyCode.Keypad9) ? 1 : 0) - (Input.GetKey(KeyCode.Keypad7) ? 1 : 0);
        int size = (Input.GetKey(KeyCode.KeypadPlus) ? 1 : 0) - (Input.GetKey(KeyCode.KeypadMinus) ? 1 : 0);
        bool changed = false;
        if (x != 0 || y != 0 || z != 0)
        {
            Camera cam = Camera.main;
            if (cam != null)
            {
                Transform ct = cam.transform;
                V right = V.From(ct.right), up = V.From(ct.up), fwd = V.From(ct.forward);
                if (_turning)
                {
                    double a = SpeedDeg[_step] * dt;
                    if (x != 0) TurnWorld(up, -x * a);
                    if (y != 0) TurnWorld(right, -y * a);
                    if (z != 0) TurnWorld(fwd, -z * a);
                }
                else MoveWorld((right * x + up * y + fwd * z) * (SpeedCm[_step] * 0.01 * dt));
                changed = true;
            }
        }
        if (size != 0)
        {
            _edit.Height = Math.Clamp(_edit.Height * (float)Math.Exp(size * SpeedSize[_step] * dt), 0.05f, 3f);
            changed = true;
        }
        if (changed) Apply();
    }

    /// <summary>His character's model, the variant it holds and its shield; the workshop's numbers when they change.</summary>
    static void Find(bool force)
    {
        _nextFind = Time.realtimeSinceStartup + 0.5f;
        HybridEquipmentUser user = WeaponModel.LocalUser;
        Catalog.Weapon w = WeaponModel.LocalWeapon;
        if (user == null || user.WasCollected || WeaponModel.LiveShields(user).Count == 0)
        {
            HybridEquipmentUser any = WeaponModel.AnyHolder(out Catalog.Weapon aw);
            if (any != null) { user = any; w = aw; }
        }
        Transform shield = null;
        if (user != null && !user.WasCollected && w != null)
            foreach (Transform t in WeaponModel.LiveShields(user)) { shield = t; break; }
        if (shield == null) { _shield = null; _user = user; if (_edit == null) _status = ""; return; }
        bool other = force || _edit == null || w != _weapon || _user == null || user.Pointer != _user.Pointer;
        _user = user;
        _shield = shield;
        if (!other) return;
        if (_dirty && _weapon != null && w != _weapon) Stage.Log($"workshop: unsaved changes of {_weapon.Name} dropped (another variant in hand)");
        _weapon = w;
        _models = Assets.ModelNames();
        Load();
    }

    /// <summary>The numbers from the config; "auto" ones as the mod works them out now.</summary>
    static void Load()
    {
        _dirty = false;
        _edit = Placement.Of(_weapon);
        _fromAuto = !_edit.Manual || WeaponModel.BoneOf(_user, _edit.Bone) == null;
        if (_fromAuto)
        {
            Placement auto = WeaponModel.AutoAsManual(_user, _edit.Model, out string why);
            if (auto == null) { _status = "не вышло посчитать место: " + why; _edit = null; return; }
            _edit = auto;
        }
        _rot = Q.From(Quaternion.Euler(_edit.Rotation.x, _edit.Rotation.y, _edit.Rotation.z));
        _bones = WeaponModel.BonesOf(_user._HybridModelBonesComponent).FindAll(b => b.T != null);
        _status = "";
        string problem = WeaponModel.ApplyLive(_user, _shield, _edit);
        if (problem != null) _status = problem;
    }

    /// <summary>(config read again) the workshop's numbers follow the file, unless it holds changes of its own.</summary>
    public static void ConfigRead()
    {
        if (Open && !_dirty && _weapon != null && _user != null && _shield != null) Load();
    }

    static void Apply()
    {
        _edit.Rotation = _rot.Normalized.ToUnity().eulerAngles;
        _edit.Manual = true;
        _dirty = true;
        string problem = _shield != null && _user != null ? WeaponModel.ApplyLive(_user, _shield, _edit) : "щита на руке нет";
        _status = problem ?? "";
    }

    // ------------------------------------------------------------------ moves (all in the bone's own frame)

    static Transform Bone => WeaponModel.BoneOf(_user, _edit.Bone);

    static void MoveWorld(V d)
    {
        Transform b = Bone;
        if (b == null) return;
        double bs = Math.Abs(b.lossyScale.x);
        V local = Q.From(b.rotation).Inverse.Rotate(d) * (1 / (bs < 1e-5 ? 1 : bs));
        _edit.Position = (V.From(_edit.Position) + local).ToUnity();
    }

    static void TurnWorld(V axis, double deg)
    {
        Transform b = Bone;
        if (b == null) return;
        Q br = Q.From(b.rotation);
        _rot = (br.Inverse * AxisAngle(axis, deg) * br * _rot).Normalized;
    }

    /// <summary>Along the shield's own axis (0 its right, 1 its top, 2 its face), in metres.</summary>
    static void MoveOwn(int axis, double m)
    {
        V a = axis == 0 ? new V(1, 0, 0) : axis == 1 ? new V(0, 1, 0) : new V(0, 0, 1);
        _edit.Position = (V.From(_edit.Position) + _rot.Rotate(a) * m).ToUnity();
    }

    static void TurnOwn(int axis, double deg)
    {
        V a = axis == 0 ? new V(1, 0, 0) : axis == 1 ? new V(0, 1, 0) : new V(0, 0, 1);
        _rot = (_rot * AxisAngle(a, deg)).Normalized;
    }

    public static Q AxisAngle(V axis, double deg)
    {
        double l = axis.Length;
        if (l < 1e-9) return Q.Identity;
        double h = deg * Math.PI / 360, s = Math.Sin(h) / l;
        return new Q(axis.X * s, axis.Y * s, axis.Z * s, Math.Cos(h));
    }

    /// <summary>Onto another bone, the shield staying where it is in the world (then he moves it from there).</summary>
    static void ToBone(int bone)
    {
        Transform from = Bone, to = WeaponModel.BoneOf(_user, bone);
        if (to == null) return;
        if (from != null)
        {
            Rebase(from, to, _edit.Position, _rot, out Vector3 pos, out _rot);
            _edit.Position = pos;
        }
        _edit.Bone = bone;
    }

    /// <summary>A place and turn in one bone's frame written in another's, the world pose kept (uniform scales).</summary>
    internal static void Rebase(Transform from, Transform to, Vector3 pos, Q rot, out Vector3 newPos, out Q newRot)
    {
        double fs = Math.Abs(from.lossyScale.x), ts = Math.Abs(to.lossyScale.x);
        Q fr = Q.From(from.rotation), tr = Q.From(to.rotation);
        V world = V.From(from.position) + fr.Rotate(V.From(pos) * (fs < 1e-5 ? 1 : fs));
        newPos = (tr.Inverse.Rotate(world - V.From(to.position)) * (1 / (ts < 1e-5 ? 1 : ts))).ToUnity();
        newRot = (tr.Inverse * fr * rot).Normalized;
    }

    // ------------------------------------------------------------------ the window (OnGUI)

    static GUI.WindowFunction _draw;

    static bool _drawn;

    public static void Draw()
    {
        if (!Open) return;
        if (!_drawn) { _drawn = true; Stage.Log("workshop: the window is drawn (Unity's immediate GUI works in this client)"); }
        float s = Scale;
        Vector3 k = default; k.x = s; k.y = s; k.z = 1f;
        GUI.matrix = Matrix4x4.Scale(k);
        _draw ??= (GUI.WindowFunction)new Action<int>(DrawWindow);
        Rect r = GUILayout.Window(0x55A1, new Rect(_x, _y, _w, _h), _draw, "Мастерская «Меч и щит»", GUILayout.Width(_w));
        _x = r.x; _y = r.y; _h = r.height;
    }

    static void DrawWindow(int id)
    {
        try { DrawBody(); }
        catch (Exception ex) { GUILayout.Label("ошибка окна: " + ex.Message); Stage.Problem("the workshop window", ex); }
        GUI.DragWindow();
    }

    static void DrawBody()
    {
        if (_edit == null || _shield == null || _weapon == null)
        {
            GUILayout.Label("Возьми в руки «Меч и щит» (оружие этого мода): мастерская двигает щит на твоём персонаже.");
            if (_status.Length > 0) GUILayout.Label(_status);
            GUILayout.Label($"Закрыть: {Plugin.WorkshopKey.Value}.");
            return;
        }
        string state = _dirty ? "изменено, не сохранено" : _fromAuto ? "сейчас как считает мод (auto)" : _edit.From == "file" ? "как в файле оружия (страница)" : "как в настройках" + (_saved.Length > 0 ? ", сохранено " + _saved : "");
        GUILayout.Label($"{_weapon.Name} ({Placement.KeyOf(_weapon)}) — {state}");

        GUILayout.BeginHorizontal();
        GUILayout.Label("Модель", GUILayout.Width(90f));
        if (GUILayout.Button("<", GUILayout.Width(30f))) NextModel(-1);
        GUILayout.Label(_edit.Model, GUILayout.Width(250f));
        if (GUILayout.Button(">", GUILayout.Width(30f))) NextModel(1);
        GUILayout.EndHorizontal();

        Transform bone = Bone;
        GUILayout.BeginHorizontal();
        GUILayout.Label("Кость", GUILayout.Width(90f));
        if (GUILayout.Button("<", GUILayout.Width(30f))) NextBone(-1);
        GUILayout.Label($"{(HybridBoneEnum)_edit.Bone} ({(bone != null ? bone.name : "нет у модели")})", GUILayout.Width(250f));
        if (GUILayout.Button(">", GUILayout.Width(30f))) NextBone(1);
        GUILayout.EndHorizontal();

        GUILayout.Space(4f);
        GUILayout.Label($"Сдвинуть по осям щита на {StepCm[_step]:0.##} см:");
        MoveRow("вправо / влево", 0);
        MoveRow("вверх / вниз", 1);
        MoveRow("наружу / к руке", 2);
        GUILayout.Label($"Повернуть вокруг осей щита на {StepDeg[_step]:0}°:");
        TurnRow("наклон вперёд / назад", 0);
        TurnRow("поворот вправо / влево", 1);
        TurnRow("вращение по лицу", 2);

        GUILayout.BeginHorizontal();
        GUILayout.Label($"Высота {_edit.Height:0.00} м", GUILayout.Width(170f));
        if (GUILayout.Button("−", GUILayout.Width(40f))) { _edit.Height = Math.Max(0.05f, _edit.Height - StepHeight[_step]); Apply(); }
        if (GUILayout.Button("+", GUILayout.Width(40f))) { _edit.Height = Math.Min(3f, _edit.Height + StepHeight[_step]); Apply(); }
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        GUILayout.Label("Шаг", GUILayout.Width(90f));
        for (int i = 0; i < StepNames.Length; i++)
            if (GUILayout.Button((i == _step ? "• " : "") + StepNames[i], GUILayout.Width(110f))) _step = i;
        GUILayout.EndHorizontal();

        Vector3 p = _edit.Position, e = _edit.Rotation;
        GUILayout.Label($"Числа (в осях кости): сдвиг {p.x * 100:0.0} {p.y * 100:0.0} {p.z * 100:0.0} см, поворот {e.x:0} {e.y:0} {e.z:0}°");

        GUILayout.Space(4f);
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Как считает мод", GUILayout.Width(150f))) ToAuto();
        if (GUILayout.Button("Отменить", GUILayout.Width(120f))) { Load(); _status = "вернул числа из настроек"; }
        if (GUILayout.Button("Сохранить", GUILayout.Width(150f))) Save();
        GUILayout.EndHorizontal();

        GUILayout.Label($"Клавиши (NumLock вкл.): Num4/6, Num8/2 — по экрану, Num7/9 — к камере / от камеры; Num0 — сейчас {(_turning ? "ПОВОРОТ" : "СДВИГ")}; Num+/− — размер; Num5 — шаг; Num Enter — сохранить; Num . — отменить; {Plugin.WorkshopKey.Value} — закрыть.");
        if (_status.Length > 0) GUILayout.Label(_status);
    }

    static void MoveRow(string name, int axis)
    {
        GUILayout.BeginHorizontal();
        GUILayout.Label(name, GUILayout.Width(170f));
        if (GUILayout.Button("+", GUILayout.Width(40f))) { MoveOwn(axis, StepCm[_step] * 0.01); Apply(); }
        if (GUILayout.Button("−", GUILayout.Width(40f))) { MoveOwn(axis, -StepCm[_step] * 0.01); Apply(); }
        GUILayout.EndHorizontal();
    }

    static void TurnRow(string name, int axis)
    {
        GUILayout.BeginHorizontal();
        GUILayout.Label(name, GUILayout.Width(170f));
        if (GUILayout.Button("+", GUILayout.Width(40f))) { TurnOwn(axis, StepDeg[_step]); Apply(); }
        if (GUILayout.Button("−", GUILayout.Width(40f))) { TurnOwn(axis, -StepDeg[_step]); Apply(); }
        GUILayout.EndHorizontal();
    }

    static void NextModel(int dir)
    {
        _models = Assets.ModelNames();
        if (_models.Count == 0) return;
        int i = _models.IndexOf(_edit.Model);
        i = ((i < 0 ? 0 : i + dir) % _models.Count + _models.Count) % _models.Count;
        _edit.Model = _models[i];
        Apply();
    }

    static void NextBone(int dir)
    {
        if (_bones.Count == 0) return;
        int i = _bones.FindIndex(b => b.Bone == _edit.Bone);
        i = ((i < 0 ? 0 : i + dir) % _bones.Count + _bones.Count) % _bones.Count;
        ToBone(_bones[i].Bone);
        Apply();
    }

    static void ToAuto()
    {
        Placement auto = WeaponModel.AutoAsManual(_user, _edit.Model, out string why);
        if (auto == null) { _status = "не вышло посчитать: " + why; return; }
        _edit = auto;
        _rot = Q.From(Quaternion.Euler(_edit.Rotation.x, _edit.Rotation.y, _edit.Rotation.z));
        Apply();
        _status = "место как считает мод (сохрани, если подходит)";
    }

    static void Save()
    {
        Placement.Write(_weapon, _edit, Plugin.Settings);
        _edit.From = "config";
        _dirty = false;
        _fromAuto = false;
        _saved = DateTime.Now.ToString("HH:mm:ss");
        _status = "сохранено в настройки мода";
        Vector3 p = _edit.Position, e = _edit.Rotation;
        Stage.Log($"workshop: saved {Placement.KeyOf(_weapon)}: model {_edit.Model}, bone {(HybridBoneEnum)_edit.Bone}, position {p.x * 100:0.##} {p.y * 100:0.##} {p.z * 100:0.##} cm, rotation {e.x:0.#} {e.y:0.#} {e.z:0.#}, height {_edit.Height:0.###} m");
    }

    // ------------------------------------------------------------------ clicks on the window stay out of the game

    static readonly ButtonInputAction[] Clicks = { ButtonInputAction.Primary, ButtonInputAction.Building_Place, ButtonInputAction.RotateCamera };

    public static void Guard(ref InputState inputState)
    {
        if (!CursorOver) return;
        foreach (ButtonInputAction a in Clicks)
        {
            Remove(inputState.InputsDown, a);
            Remove(inputState.InputsPressed, a);
            Remove(inputState.InputsUp, a);
        }
    }

    /// <summary>Takes every occurrence of an action out of the game's input list (ModPanel's way, on the list's memory).</summary>
    static unsafe void Remove(NativeList<ButtonInputAction> list, ButtonInputAction action)
    {
        UnsafeList_Unboxed<ButtonInputAction>* data = list.m_ListData;
        if (data == null) return;
        ButtonInputAction* items = data->Ptr;
        if (items == null) return;
        for (int i = data->m_length - 1; i >= 0; i--)
        {
            if (items[i] != action) continue;
            items[i] = items[data->m_length - 1];
            data->m_length--;
        }
    }
}

/// <summary>
/// A click on the workshop's window must not swing the sword. The two contexts that start attacks and the gameplay
/// clicks (ModPanel 0.2.x found it: the movement context alone was not enough). Checked with methodaddr 2026-12-11:
/// AbilityInputSystem.HandleInput 0x7D83A00 (224 bytes) and GameplayInputSystem.HandleInput 0x7D8FBD0 (768 bytes),
/// each its own code, shared with no other method; InputState is a plain (non-generic) struct.
/// </summary>
[HarmonyPatch(typeof(AbilityInputSystem), nameof(AbilityInputSystem.HandleInput))]
internal static class WorkshopClickPatch
{
    [HarmonyPrefix]
    static void Prefix(ref InputState inputState)
    {
        try { Workshop.Guard(ref inputState); }
        catch (Exception ex) { Stage.Problem("keeping a click on the workshop from the game", ex); }
    }
}

[HarmonyPatch(typeof(GameplayInputSystem), nameof(GameplayInputSystem.HandleInput))]
internal static class WorkshopClickGameplayPatch
{
    [HarmonyPrefix]
    static void Prefix(ref InputState inputState)
    {
        try { Workshop.Guard(ref inputState); }
        catch (Exception ex) { Stage.Problem("keeping a click on the workshop from the game", ex); }
    }
}
