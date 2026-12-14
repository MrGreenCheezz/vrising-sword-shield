using System;
using System.Collections.Generic;
using System.Text.Json;

namespace SwordShield;

/// <summary>
/// (0.6.0, his «Да, начинай щит» 2026-12-12) The shield's place and its corrections in moves, as the web page writes them
/// into the weapon file. Plain data, no game types: the page's numbers are checked here the same way in both parts.
///   weapons[i].shieldPlace = { "bone": "LeftHand" | "LeftElbow", "position": [x, y, z] (cm, the bone's own axes),
///                              "rotation": [x, y, z] (degrees, Unity's Euler: the game's LocalRotationOffset), "height": m }
///                            absent = the mod's own place from the hand (WeaponModel.PoseOf);
///   moves[i].shieldKeys    = [ { "t": clip seconds, "position": [x, y, z] cm, "rotation": [x, y, z] deg }, ... ]:
///                            a shift and turn in the shield's own axes on top of its place at that moment of the move;
///                            between keys smooth (smoothstep), from and back to the place before the first and after
///                            the last (web/shield.js, correctionAt, is the reference).
/// </summary>
internal static class PackShield
{
    internal sealed class Place { public string Bone; public float[] Position, Rotation; public float Height; }
    internal sealed class Key { public float T; public float[] Position, Rotation; }
    /// <summary>(0.7.0) weapons[i].stance = { "clip": one of his animations, "t": clip seconds }: the LEFT ARM's pose while no
    /// move of ours plays (standing, walking), taken from that moment of his animation; absent = the game's own arm.</summary>
    internal sealed class Stance { public string Clip; public float T; }

    public static Stance ReadStance(JsonElement weapon)
    {
        if (!weapon.TryGetProperty("stance", out JsonElement e) || e.ValueKind == JsonValueKind.Null) return null;
        if (e.ValueKind != JsonValueKind.Object) throw new FormatException("'stance' is not an object");
        return new Stance
        {
            Clip = e.TryGetProperty("clip", out JsonElement c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null,
            T = e.TryGetProperty("t", out JsonElement t) && t.ValueKind == JsonValueKind.Number ? t.GetSingle() : 0f,
        };
    }

    /// <summary>Null when the weapon's stance is fine (or absent).</summary>
    public static string CheckStance(Stance s, string weapon)
    {
        if (s == null) return null;
        if (string.IsNullOrWhiteSpace(s.Clip)) return $"weapon '{weapon}': stance without 'clip' (one of his animations)";
        if (!(s.T >= 0 && s.T <= 10)) return $"weapon '{weapon}': stance at {s.T} s (0 - 10)";
        return null;
    }

    /// <summary>The bones the page offers: HybridBoneEnum name -> the vampire's joint the game hangs the part on.</summary>
    public static readonly Dictionary<string, string> Bones = new(StringComparer.Ordinal)
    {
        ["LeftHand"] = "Left_Wrist_JNT",
        ["LeftElbow"] = "Left_Elbow_JNT",
    };

    public static Place ReadPlace(JsonElement weapon)
    {
        if (!weapon.TryGetProperty("shieldPlace", out JsonElement e) || e.ValueKind == JsonValueKind.Null) return null;
        if (e.ValueKind != JsonValueKind.Object) throw new FormatException("'shieldPlace' is not an object");
        return new Place
        {
            Bone = e.TryGetProperty("bone", out JsonElement b) && b.ValueKind == JsonValueKind.String ? b.GetString() : null,
            Position = Vec(e, "position"),
            Rotation = Vec(e, "rotation"),
            Height = e.TryGetProperty("height", out JsonElement h) && h.ValueKind == JsonValueKind.Number ? h.GetSingle() : 0f,
        };
    }

    public static List<Key> ReadKeys(JsonElement move)
    {
        var list = new List<Key>();
        if (!move.TryGetProperty("shieldKeys", out JsonElement a) || a.ValueKind == JsonValueKind.Null) return list;
        if (a.ValueKind != JsonValueKind.Array) throw new FormatException("'shieldKeys' is not a list");
        foreach (JsonElement k in a.EnumerateArray())
            list.Add(new Key
            {
                T = k.TryGetProperty("t", out JsonElement t) && t.ValueKind == JsonValueKind.Number ? t.GetSingle() : float.NaN,
                Position = Vec(k, "position"),
                Rotation = Vec(k, "rotation"),
            });
        list.Sort((x, y) => x.T.CompareTo(y.T));
        return list;
    }

    static float[] Vec(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out JsonElement a) || a.ValueKind != JsonValueKind.Array || a.GetArrayLength() != 3) return null;
        var v = new float[3];
        int i = 0;
        foreach (JsonElement x in a.EnumerateArray())
        {
            if (x.ValueKind != JsonValueKind.Number) return null;
            v[i++] = x.GetSingle();
        }
        return v;
    }

    static bool Fine(float[] v, float limit) => v != null && Array.TrueForAll(v, x => float.IsFinite(x) && Math.Abs(x) <= limit);

    /// <summary>Null when the weapon's shield place is fine (or absent).</summary>
    public static string CheckPlace(Place p, string weapon)
    {
        if (p == null) return null;
        if (p.Bone == null || !Bones.ContainsKey(p.Bone)) return $"weapon '{weapon}': shieldPlace bone '{p.Bone}' (one of: {string.Join(", ", Bones.Keys)})";
        if (!Fine(p.Position, 200)) return $"weapon '{weapon}': shieldPlace position is not three numbers in cm (at most 200)";
        if (!Fine(p.Rotation, 720)) return $"weapon '{weapon}': shieldPlace rotation is not three numbers in degrees";
        if (!(p.Height >= 0.2f && p.Height <= 2f)) return $"weapon '{weapon}': shieldPlace height {p.Height} m (0.2 - 2)";
        return null;
    }

    /// <summary>Null when a move's shield corrections are fine (the clip's length is the client's to know: 0 - 10 s here).</summary>
    public static string CheckKeys(List<Key> keys, string move)
    {
        foreach (Key k in keys)
        {
            if (!(k.T >= 0 && k.T <= 10)) return $"move '{move}': a shield key at {k.T} s (0 - 10)";
            if (!Fine(k.Position, 200)) return $"move '{move}': the shield key at {k.T} s: position is not three numbers in cm (at most 200)";
            if (!Fine(k.Rotation, 720)) return $"move '{move}': the shield key at {k.T} s: rotation is not three numbers in degrees";
        }
        for (int i = 1; i < keys.Count; i++)
            if (keys[i].T - keys[i - 1].T < 1e-4f) return $"move '{move}': two shield keys at {keys[i].T} s";
        return null;
    }
}
