using System;
using System.Collections.Generic;
using UnityEngine;

namespace SwordShield;

/// <summary>
/// (0.6.0, his «Да, начинай» 2026-12-12) A move's shield corrections on the shield of ONE model: the weapon file's
/// moves[i].shieldKeys, set on his web page (web/shield.js, correctionAt / localOf, ported here number for number).
/// A key is a shift (cm) and a turn (Unity Euler degrees) in the shield's own axes on top of its place, at a clip second;
/// between keys the shield goes smoothly (smoothstep: lerp for the shift, slerp for the turn), before the first and after
/// the last it comes from and goes back to its place (empty keys at the clip's start and end).
/// The shield's place is what the game holds (WeaponModel set it); the correction is laid on it while a move plays and
/// the place is put back exactly when the move is over. No engine math (own quaternions): only Transform's own setters.
/// </summary>
internal sealed class ShieldMotion
{
    internal readonly struct Key
    {
        public readonly double T;
        public readonly V P;     // metres, the shield's axes
        public readonly Q R;
        public Key(double t, V p, Q r) { T = t; P = p; R = r; }
    }

    /// <summary>WeaponModel.ApplyLive moved a shield (the workshop): a held place is the new one, not ours to put back.</summary>
    public static int Version;

    readonly Dictionary<string, Transform> _joints;
    Key[] _keys;
    double _length;
    Transform _shield;
    IntPtr _shieldPtr;
    bool _searched, _held;
    Vector3 _basePos;
    Q _baseRot = Q.Identity;
    int _baseVersion;
    V _lastP;
    Q _lastR = Q.Identity;
    V _fromP;
    Q _fromR = Q.Identity;
    double _fromT = 1, _fade = 0.1;

    public int Frames;           // frames a correction was laid on (the lab's and the log's count)
    public string Problem = "";

    public ShieldMotion(Dictionary<string, Transform> joints) { _joints = joints; }

    /// <summary>The keys of a move, with the empty ones at the clip's start and end; null when the move has none.</summary>
    public static Key[] Prepare(List<PackShield.Key> keys, double length)
    {
        if (keys == null || keys.Count == 0) return null;
        var list = new List<Key>();
        foreach (PackShield.Key k in keys)
            list.Add(new Key(k.T, new V(k.Position[0], k.Position[1], k.Position[2]) * 0.01, Q.Euler(k.Rotation[0], k.Rotation[1], k.Rotation[2])));
        list.Sort((a, b) => a.T.CompareTo(b.T));
        if (list[0].T > 1e-4) list.Insert(0, new Key(0, default, Q.Identity));
        if (list[list.Count - 1].T < length - 1e-4) list.Add(new Key(length, default, Q.Identity));
        return list.ToArray();
    }

    /// <summary>The correction at a clip second (web/shield.js correctionAt).</summary>
    public static void At(Key[] list, double t, out V p, out Q r)
    {
        if (list == null || list.Length == 0) { p = default; r = Q.Identity; return; }
        if (t <= list[0].T) { p = list[0].P; r = list[0].R; return; }
        for (int i = 0; i + 1 < list.Length; i++)
        {
            Key a = list[i], b = list[i + 1];
            if (t > b.T) continue;
            double u = b.T - a.T < 1e-6 ? 1 : (t - a.T) / (b.T - a.T);
            u = u * u * (3 - 2 * u);
            p = a.P + (b.P - a.P) * u;
            r = Q.Slerp(a.R, b.R, u);
            return;
        }
        Key z = list[list.Length - 1];
        p = z.P;
        r = z.R;
    }

    /// <summary>A move starts: its keys; the correction of the moment fades into the new one over the move's fade.</summary>
    public void Start(List<PackShield.Key> keys, double length, double fade)
    {
        _keys = Prepare(keys, length);
        _length = length;
        _fromP = _lastP;
        _fromR = _lastR;
        _fromT = 0;
        _fade = Math.Max(0.02, fade);
        _searched = false;
    }

    /// <summary>
    /// Once a frame after the pose: the correction at the clip second (time &lt; 0 = no move), as strong as our animation
    /// is on the model now (weight), laid on the shield's place.
    /// </summary>
    public void Update(double time, double weight, double dt)
    {
        V p = default;
        Q r = Q.Identity;
        if (_keys != null && time >= 0 && weight > 0.001)
        {
            At(_keys, Math.Min(time, _length), out p, out r);
            if (weight < 0.999) { p = p * weight; r = Q.Slerp(Q.Identity, r, weight); }
        }
        if (_fromT < 1)
        {
            _fromT = Math.Min(1, _fromT + dt / _fade);
            p = _fromP + (p - _fromP) * _fromT;
            r = Q.Slerp(_fromR, r, _fromT);
        }
        _lastP = p;
        _lastR = r;
        if (p.Length < 1e-6 && r.AngleDeg < 1e-4) { Rest(); return; }

        Transform s = Shield();
        if (s == null) { _held = false; return; }
        if (!_held || _baseVersion != Version || s.Pointer != _shieldPtr)
        {
            // the place the game (or the workshop) holds now: ours is never on it at this moment (see Rest)
            _basePos = s.localPosition;
            _baseRot = Q.From(s.localRotation).Normalized;
            _baseVersion = Version;
            _shieldPtr = s.Pointer;
            _held = true;
        }
        s.localPosition = (V.From(_basePos) + _baseRot.Rotate(p)).ToUnity();
        s.localRotation = (_baseRot * r).Normalized.ToUnity();
        Frames++;
    }

    /// <summary>The shield back on its place (the move is over, the model let go, our animations switched off).</summary>
    public void Rest()
    {
        if (!_held) return;
        _held = false;
        try
        {
            Transform s = _shield;
            if (s == null || s.WasCollected || !s || s.Pointer != _shieldPtr || _baseVersion != Version) return;
            s.localPosition = _basePos;
            s.localRotation = _baseRot.ToUnity();
        }
        catch (Exception ex) { Problem = ex.GetType().Name + ": " + ex.Message; }
    }

    /// <summary>Forget all (a new model or the move cut with nothing to fade from).</summary>
    public void Stop()
    {
        Rest();
        _keys = null;
        _lastP = default;
        _lastR = Q.Identity;
        _fromT = 1;
    }

    /// <summary>Our shield on this model: a child of one of its joints named WeaponModel.ShieldNode_*; searched once a move.</summary>
    Transform Shield()
    {
        if (_shield != null)
        {
            if (!_shield.WasCollected && _shield && _shield.parent != null) return _shield;
            _shield = null;
            _searched = false;      // the game made the weapon's model anew: look for the new shield once
        }
        if (_searched) return null;
        _searched = true;
        foreach (Transform j in _joints.Values)
        {
            if (j == null || j.WasCollected || !j) continue;
            for (int i = 0; i < j.childCount; i++)
            {
                Transform c = j.GetChild(i);
                if ((c.name ?? "").StartsWith(WeaponModel.ShieldNode + "_", StringComparison.Ordinal)) { _shield = c; return c; }
            }
        }
        return null;
    }
}
