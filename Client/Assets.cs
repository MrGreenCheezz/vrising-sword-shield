using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;

namespace SwordShield;

/// <summary>
/// (0.2.0) What the client part carries inside itself (embedded resources from Client/Assets, made by
/// tools/make_client_assets.py): his icons and his generated shield, cut to the game's budget by
/// tools/shield_optimize.py. Nothing is read from disk at run time.
///
/// Engine calls used, all checked in the game client's binary (analysis/client/index/methods.tsv, 2026-12-11):
/// Texture2D(int, int, TextureFormat, bool, bool), ImageConversion.LoadImage(Texture2D, byte[], bool),
/// Sprite.Create(Texture2D, Rect, Vector2, float), Mesh(), set_vertices / set_normals / set_tangents / set_uv /
/// set_triangles, RecalculateBounds, Material(Material), SetTexture(string, Texture), SetColor, set_hideFlags.
/// The client has NO Mesh.RecalculateTangents: the tangents come from the file (the normal map was baked against them).
/// </summary>
internal static class Assets
{
    public static string Problem = "";
    static readonly Dictionary<string, Sprite> SpriteCache = new();
    static readonly Dictionary<string, ShieldData> ShieldCache = new();

    public static byte[] Bytes(string name)
    {
        using Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("SwordShield.Assets." + name);
        if (s == null) return null;
        var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>A picture of ours as a texture (sRGB for colour, linear for data such as masks and normal maps).</summary>
    public static Texture2D Texture(string name, bool linear)
    {
        byte[] bytes = Bytes(name);
        if (bytes == null) { Problem = name + " is not inside the DLL"; return null; }
        return TextureOf(bytes, name, linear);
    }

    static Texture2D TextureOf(byte[] bytes, string name, bool linear)
    {
        var tex = new Texture2D(2, 2, TextureFormat.RGBA32, true, linear);
        if (!ImageConversion.LoadImage(tex, bytes, false)) { Problem = name + " could not be read as a picture"; return null; }
        tex.wrapMode = TextureWrapMode.Clamp;
        tex.filterMode = FilterMode.Trilinear;
        tex.hideFlags = HideFlags.DontUnloadUnusedAsset;
        return tex;
    }

    /// <summary>One of his icons as a sprite for the game's interface, kept for the whole run. Any square size (0.11.0: his axe icons are 128 x 128, the shield ones 256 x 256).</summary>
    public static Sprite Sprite(string name)
    {
        if (SpriteCache.TryGetValue(name, out Sprite s) && s != null && !s.WasCollected) return s;
        try
        {
            Texture2D tex = Texture(name, false);
            if (tex == null) return null;
            int wide = tex.width, tall = tex.height;
            if (wide < 16 || tall < 16) { Problem = $"{name} is {wide} x {tall}: not a picture of an icon"; return null; }
            s = UnityEngine.Sprite.Create(tex, new Rect(0, 0, wide, tall), new Vector2(0.5f, 0.5f), 100f * wide / 256f);
            if (s == null) { Problem = "no sprite made of " + name; return null; }
            s.hideFlags = HideFlags.DontUnloadUnusedAsset;
            SpriteCache[name] = s;
            return s;
        }
        catch (Exception ex) { Problem = $"{name}: {ex.GetType().Name}: {ex.Message}"; return null; }
    }

    /// <summary>One of our shields: its mesh (metres, Unity axes: face +Z, top +Y, centred) and its three maps.</summary>
    internal sealed class ShieldData
    {
        public Mesh Mesh;
        public Texture2D Color, Mask, Normal;
        public int Vertices, Triangles;
        public float Height, Width, Back, Front;    // size; how far its back (the handle) and its face reach along Z
        public DateTime Stamp;                      // (a folder's model) when its part0.vtx was written
        public bool Alive => Mesh != null && !Mesh.WasCollected && Color != null && !Color.WasCollected && Mask != null && !Mask.WasCollected && Normal != null && !Normal.WasCollected;
    }

    /// <summary>
    /// shield_&lt;tier&gt;.vtx: 12 floats a vertex (position 3, normal 3, tangent 4, uv 2) as shield_optimize.py writes it;
    /// shield_&lt;tier&gt;.idx: 16-bit triangle corners. Null (and Problem says why) when anything is missing.
    /// </summary>
    public static ShieldData Shield(string tier)
    {
        if (string.IsNullOrWhiteSpace(tier)) { Problem = "no shield model named"; return null; }
        string folder = FolderOf(tier);
        DateTime stamp = default;
        try { if (folder != null) stamp = File.GetLastWriteTimeUtc(Path.Combine(folder, "part0.vtx")); } catch (Exception) { }
        // (a model imported again under the same name while the game runs: read anew)
        if (ShieldCache.TryGetValue(tier, out ShieldData have) && have.Alive && have.Stamp == stamp) return have;
        try
        {
            // (0.4.0) a folder of BepInEx\SwordShield\models first (shield_optimize.py's output as it is), then the DLL
            Func<string, byte[]> read = folder != null
                ? (f => { string path = Path.Combine(folder, f); return File.Exists(path) ? File.ReadAllBytes(path) : null; })
                : (f => Bytes(f.StartsWith("part0", StringComparison.Ordinal) ? $"shield_{tier}{f.Substring(5)}" : f.Replace("shield", "shield_" + tier)));
            string from = folder != null ? "its folder " + folder : "the DLL";
            byte[] vtx = read("part0.vtx"), idx = read("part0.idx");
            if (vtx == null || idx == null) { Problem = $"shield {tier}: its model (part0.vtx / part0.idx) is not in {from}"; return null; }
            const int Stride = 48;
            int n = vtx.Length / Stride;
            if (n == 0 || n * Stride != vtx.Length || n > 65535) { Problem = $"shield {tier}: {vtx.Length} bytes of vertices is not a whole number of 48-byte vertices"; return null; }
            var pos = new Vector3[n];
            var nrm = new Vector3[n];
            var tan = new Vector4[n];
            var uv = new Vector2[n];
            float x0 = float.MaxValue, x1 = float.MinValue, y0 = float.MaxValue, y1 = float.MinValue, z0 = float.MaxValue, z1 = float.MinValue;
            for (int i = 0; i < n; i++)
            {
                int o = i * Stride;
                float F(int k) => BitConverter.ToSingle(vtx, o + k * 4);
                pos[i] = new Vector3(F(0), F(1), F(2));
                nrm[i] = new Vector3(F(3), F(4), F(5));
                tan[i] = new Vector4(F(6), F(7), F(8), F(9));
                uv[i] = new Vector2(F(10), F(11));
                x0 = Math.Min(x0, F(0)); x1 = Math.Max(x1, F(0));
                y0 = Math.Min(y0, F(1)); y1 = Math.Max(y1, F(1));
                z0 = Math.Min(z0, F(2)); z1 = Math.Max(z1, F(2));
            }
            int corners = idx.Length / 2;
            var tri = new int[corners];
            for (int i = 0; i < corners; i++)
            {
                tri[i] = BitConverter.ToUInt16(idx, i * 2);
                if (tri[i] >= n) { Problem = $"shield {tier}: corner {i} names vertex {tri[i]} of {n}"; return null; }
            }
            var mesh = new Mesh();
            mesh.vertices = pos;
            mesh.normals = nrm;
            mesh.tangents = tan;
            mesh.uv = uv;
            mesh.triangles = tri;
            mesh.RecalculateBounds();
            mesh.hideFlags = HideFlags.DontUnloadUnusedAsset;
            var d = new ShieldData
            {
                Mesh = mesh, Vertices = n, Triangles = corners / 3, Stamp = stamp,
                Color = Map(read, "shield_bc.png", tier, from, false),
                Mask = Map(read, "shield_mask.png", tier, from, true),
                Normal = Map(read, "shield_n_game.png", tier, from, true),
                Height = y1 - y0, Width = x1 - x0, Back = z0, Front = z1,
            };
            if (d.Color == null || d.Mask == null || d.Normal == null) return null;   // Problem says which
            ShieldCache[tier] = d;
            return d;
        }
        catch (Exception ex) { Problem = $"shield {tier}: {ex.GetType().Name}: {ex.Message}"; return null; }
    }

    static Texture2D Map(Func<string, byte[]> read, string file, string tier, string from, bool linear)
    {
        byte[] bytes = read(file);
        if (bytes == null) { Problem = $"shield {tier}: {file} is not in {from}"; return null; }
        return TextureOf(bytes, $"{tier}/{file}", linear);
    }

    /// <summary>(0.4.0) Where shield models lie as folders: BepInEx\SwordShield\models\&lt;name&gt;\part0.vtx ...</summary>
    public static string ModelsFolder => Path.Combine(BepInEx.Paths.BepInExRootPath, "SwordShield", "models");

    static string FolderOf(string name)
    {
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains("..")) return null;
        string dir = Path.Combine(ModelsFolder, name);
        return File.Exists(Path.Combine(dir, "part0.vtx")) ? dir : null;
    }

    /// <summary>Every shield model there is: the ones inside the DLL, then the folders, by name.</summary>
    public static List<string> ModelNames()
    {
        var names = new List<string>();
        foreach (string r in Assembly.GetExecutingAssembly().GetManifestResourceNames())
        {
            const string head = "SwordShield.Assets.shield_", tail = ".vtx";
            if (r.StartsWith(head, StringComparison.Ordinal) && r.EndsWith(tail, StringComparison.Ordinal)) names.Add(r.Substring(head.Length, r.Length - head.Length - tail.Length));
        }
        try
        {
            if (Directory.Exists(ModelsFolder))
            {
                var dirs = new List<string>();
                foreach (string d in Directory.GetDirectories(ModelsFolder))
                    if (File.Exists(Path.Combine(d, "part0.vtx"))) dirs.Add(Path.GetFileName(d));
                dirs.Sort(StringComparer.OrdinalIgnoreCase);
                foreach (string d in dirs) if (!names.Contains(d)) names.Add(d);
            }
        }
        catch (Exception) { }
        return names;
    }
}
