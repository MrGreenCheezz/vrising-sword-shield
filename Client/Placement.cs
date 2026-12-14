using System;
using System.Collections.Generic;
using System.Globalization;
using BepInEx.Configuration;
using UnityEngine;

namespace SwordShield;

/// <summary>
/// (0.4.0) Where the shield of each weapon variant hangs, as he sets it in the workshop (Workshop.cs). His words
/// 2026-12-11: «ты буквально гадаешь, а я бы мог попробовать, повертеть и найти места куда привязать и в каком виде и
/// размере». Kept in the client's config, one section a variant ([Place T03], [Place T08]):
///   Model     t03 (the shield inside the DLL) or a folder of BepInEx\SwordShield\models (shield_optimize.py's output);
///   Bone      the game's bone the shield hangs on (HybridBoneEnum: LeftHand, LeftElbow, Chest, ...), or auto;
///   Position  x y z in centimetres along that bone's own axes, or auto;
///   Rotation  x y z in degrees (Euler, in the bone's frame, as the game turns an attachment), or auto;
///   Height    the shield's height in metres, 0 = auto.
/// Any "auto" = (0.6.0) the weapon file's shieldPlace (set on his web page, the same for every player), and when the
/// file has none, the place worked out from the left hand ([Shield] Size / Turn / Out / Along), as 0.3.0 did.
/// </summary>
internal sealed class Placement
{
    public string Model;
    public bool Manual;
    public int Bone;             // HybridBoneEnum
    public Vector3 Position;     // the bone's own units (metres for the vampire's bones)
    public Vector3 Rotation;     // Euler degrees
    public float Height;         // world metres
    public string From = "auto"; // (0.6.0) "config" (the workshop's save), "file" (the weapon file, his web page), "auto"

    public Placement Clone() => (Placement)MemberwiseClone();

    sealed class Entries
    {
        public ConfigEntry<string> Model, Bone, Position, Rotation;
        public ConfigEntry<float> Height;
    }

    static readonly Dictionary<string, Entries> Bound = new();

    public static string KeyOf(Catalog.Weapon w) => w.Key ?? "T" + w.Tier.ToString("00", CultureInfo.InvariantCulture);

    /// <summary>Binds the entries of every variant (at load, so they are in the file from the start).</summary>
    public static void Bind(ConfigFile cfg)
    {
        foreach (Catalog.Weapon w in Catalog.Weapons)
        {
            if (!w.HasShield) continue;
            string section = "Place " + KeyOf(w);
            Bound[KeyOf(w)] = new Entries
            {
                // (0.8.0) "ShieldModel", default auto: the old entry "Model" was written with the then-only shield t03 as
                // its default and would now pin every tier's shield to the copper one
                Model = cfg.Bind(section, "ShieldModel", "auto", $"Модель щита у «{w.Name}»: auto — щит этого оружия из мода ({w.Shield}); иначе имя щита внутри мода (t03, t04 ...) или папки в BepInEx\\SwordShield\\models. Проще всего выбирать в мастерской (клавиша [Workshop] Key)."),
                Bone = cfg.Bind(section, "Bone", "auto", "Кость, на которой висит щит (LeftHand — кисть, LeftElbow — локоть, Chest — грудь и т. д.), auto — как считает мод. Ставится мастерской."),
                Position = cfg.Bind(section, "Position", "auto", "Сдвиг от кости: x y z в сантиметрах по осям самой кости, auto — как считает мод. Ставится мастерской."),
                Rotation = cfg.Bind(section, "Rotation", "auto", "Поворот относительно кости: x y z в градусах, auto — как считает мод. Ставится мастерской."),
                Height = cfg.Bind(section, "Height", 0f, "Высота щита в метрах, 0 — как считает мод (две длины предплечья x [Shield] Size). Ставится мастерской."),
            };
        }
    }

    /// <summary>The variant's placement as the config has it now.</summary>
    public static Placement Of(Catalog.Weapon w)
    {
        var p = new Placement { Model = w.Shield };
        if (Bound.TryGetValue(KeyOf(w), out Entries e))
        {
            string model = (e.Model.Value ?? "").Trim();
            if (model.Length > 0 && !model.Equals("auto", StringComparison.OrdinalIgnoreCase)) p.Model = model;
            bool bone = TryBone(e.Bone.Value, out p.Bone);
            bool pos = TryVector(e.Position.Value, out Vector3 cm);
            bool rot = TryVector(e.Rotation.Value, out p.Rotation);
            p.Position = Scale(cm, 0.01f);
            p.Height = e.Height.Value;
            p.Manual = bone && pos && rot && p.Height > 0.01f;
            if (p.Manual) { p.From = "config"; return p; }
        }
        // (0.6.0) the weapon file's place (checked by Pack.Check: a known bone, three numbers each, 0.2 - 2 m)
        PackShield.Place f = w.ShieldPlace;
        if (f != null && TryBone(f.Bone, out int fileBone))
        {
            p.Bone = fileBone;
            p.Position = Scale(Of(f.Position), 0.01f);
            p.Rotation = Of(f.Rotation);
            p.Height = f.Height;
            p.Manual = true;
            p.From = "file";
            return p;
        }
        p.Manual = false;
        p.From = "auto";
        return p;
    }

    static Vector3 Of(float[] a) { Vector3 v = default; v.x = a[0]; v.y = a[1]; v.z = a[2]; return v; }

    /// <summary>Writes a variant's placement into the config file (the workshop's «Сохранить»).</summary>
    public static void Write(Catalog.Weapon w, Placement p, ConfigFile cfg)
    {
        if (!Bound.TryGetValue(KeyOf(w), out Entries e)) return;
        bool save = cfg.SaveOnConfigSet;
        cfg.SaveOnConfigSet = false;
        e.Model.Value = p.Model == w.Shield ? "auto" : p.Model;
        if (p.Manual)
        {
            e.Bone.Value = ((Stunlock.Sequencer.HybridBoneEnum)p.Bone).ToString();
            e.Position.Value = Format(Scale(p.Position, 100f));
            e.Rotation.Value = Format(p.Rotation);
            e.Height.Value = (float)Math.Round(p.Height, 3);
        }
        else
        {
            e.Bone.Value = "auto";
            e.Position.Value = "auto";
            e.Rotation.Value = "auto";
            e.Height.Value = 0f;
        }
        cfg.SaveOnConfigSet = save;
        cfg.Save();
    }

    public static string Format(Vector3 v) => string.Format(CultureInfo.InvariantCulture, "{0:0.###} {1:0.###} {2:0.###}", v.x, v.y, v.z);

    static Vector3 Scale(Vector3 v, float k) { Vector3 r = default; r.x = v.x * k; r.y = v.y * k; r.z = v.z * k; return r; }

    public static bool TryBone(string text, out int bone)
    {
        bone = 0;
        text = (text ?? "").Trim();
        if (text.Length == 0 || text.Equals("auto", StringComparison.OrdinalIgnoreCase)) return false;
        if (Enum.TryParse(text, true, out Stunlock.Sequencer.HybridBoneEnum e)) { bone = (int)e; return true; }
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out bone);
    }

    public static bool TryVector(string text, out Vector3 v)
    {
        v = default;
        text = (text ?? "").Trim();
        if (text.Length == 0 || text.Equals("auto", StringComparison.OrdinalIgnoreCase)) return false;
        string[] parts = text.Replace(';', ' ').Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3) return false;
        float[] f = new float[3];
        for (int i = 0; i < 3; i++)
            if (!float.TryParse(parts[i].Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out f[i])) return false;
        v.x = f[0]; v.y = f[1]; v.z = f[2];
        return true;
    }
}
