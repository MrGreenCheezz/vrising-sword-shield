using System;
using System.Collections.Generic;
using UnityEngine;

namespace SwordShield;

/// <summary>
/// His animations on ONE vampire model (the player's own or another player's), after the Animator and after the game's
/// IK (ProjectM.VampireSecondaryAnimationHandler). The solving is AnimLab 0.4.4's, which looked right to him in the
/// preview: an animation plays on its own clock from the moment the game starts our cast (Stage reads the cast from
/// the character's ability bar), the whole body while standing, the upper body on the move; everything else is the
/// game's own animation.
/// </summary>
internal sealed class Performer
{
    sealed class Frame { public Q RigRot = Q.Identity, RigRotInv = Q.Identity; public V RigPos; }

    sealed class TJoint : IJoint
    {
        public Transform T;
        public Frame F;
        public V Pos { get => F.RigRotInv.Rotate(V.From(T.position) - F.RigPos); set => T.position = (F.RigPos + F.RigRot.Rotate(value)).ToUnity(); }
        public Q Rot { get => (F.RigRotInv * Q.From(T.rotation)).Normalized; set => T.rotation = (F.RigRot * value).Normalized.ToUnity(); }
        public Q LocalRot { get => Q.From(T.localRotation).Normalized; set => T.localRotation = value.Normalized.ToUnity(); }
    }

    /// <summary>His tempo choice (2026-12-11): x1.5 against the animations as made.</summary>
    public const double BaseRate = 1.5;
    const double FadeSeconds = 0.1;

    public readonly Animator Animator;
    public readonly IntPtr AnimatorPointer;
    readonly Transform _rig;
    readonly Frame _frame = new();
    readonly Dictionary<string, Transform> _joints = new();
    readonly Dictionary<string, TJoint> _wrapped = new();
    readonly PoseSolve _solve;
    public readonly ShieldMotion Shield;      // (0.6.0) the move's shield corrections from the weapon file
    PoseConstants _c;
    readonly double _vLeg;
    static readonly Dictionary<string, OwnAnimData.Clip> Clips = new();
    static readonly Dictionary<string, float[]> Data = new();

    OwnAnimData.Clip _clip;
    double _time, _hitStart, _hitEnd, _rate = BaseRate, _wFull, _wUp, _fadeT, _speed, _still, _fade = FadeSeconds;
    V[] _lastFrame, _fadeFrom;
    V _lastRigPos, _rootStart;
    bool _hasLastPos, _refClean, _stripRoot;
    public int AfterIkFrame = -10, PassFrame = -10;

    // what the stage keeps for this model
    public Unity.Entities.Entity Character;
    // casts, by their start time (the game's clock) and ability: this client's prediction and the server's word
    public sealed class CastSource { public double Start = double.NaN; public int Guid; }
    public readonly CastSource Local = new(), Shared = new();
    public double LastCastStart;
    public readonly List<(int Guid, double Start)> Recent = new();
    public bool Holds;

    public int Started, Played;

    // (0.7.0) the stance: the left arm's own pose (the shield's carry) while none of our moves plays
    const double StanceFade = 0.2;
    V[] _stance;
    double _wStance;
    public string StanceFrom = "none";
    /// <summary>The game plays an ability of its own on this character (a spell, a dash): the arm is the game's for that time.</summary>
    public bool Busy;
    public int StanceFrames, StanceFailed;
    public double StanceWeight => _wStance;

    /// <summary>The weapon's stance from its file: the left arm as in that moment of his animation; null = the game's own arm.</summary>
    public void SetStance(PackShield.Stance stance)
    {
        string what = stance == null ? "none" : FormattableString.Invariant($"{stance.Clip} at {stance.T:0.###} s");
        if (what == StanceFrom) return;
        StanceFrom = what;
        _stance = null;
        if (stance == null) return;
        if (!Clips.TryGetValue(stance.Clip ?? "", out OwnAnimData.Clip clip)) { StanceFrom = what + " (NO SUCH ANIMATION: the game's own arm)"; return; }
        _stance = PoseSolve.Sample(clip, DataOf(clip), Math.Min(stance.T, clip.Length));
    }
    public string RestFrom;

    public bool Alive => Animator != null && !Animator.WasCollected && Animator && _rig != null && !_rig.WasCollected;
    public bool Playing => _clip != null && (_wFull > 0.001 || _wUp > 0.001);
    public Vector3 Position => _rig.position;

    public Performer(Animator animator)
    {
        Animator = animator;
        AnimatorPointer = animator.Pointer;
        _rig = animator.transform;
        Collect(_rig, _joints, 0);
        if (Clips.Count == 0) foreach (OwnAnimData.Clip c in OwnAnimData.Clips) Clips[c.Name] = c;

        RestPose rest = RestPose.Read(_rig);
        RestFrom = rest.From;
        _solve = new PoseSolve(Find, OwnAnimData.Joints, new List<string>(_joints.Keys));
        _solve.CaptureReference();      // replaced by a calm frame as soon as one is seen
        Shield = new ShieldMotion(_joints);
        double knee = _joints.TryGetValue("Left_Knee_JNT", out Transform k) ? V.From(k.localPosition).Length : 0.3499;
        double ankle = _joints.TryGetValue("Left_Ankle_JNT", out Transform a) ? V.From(a.localPosition).Length : 0.483;
        _vLeg = knee + ankle;
        _c = new PoseConstants { PelvisRest = rest.Pelvis, AnkleStand = rest.Ankle, SourceAnkleStand = 0.097 };
    }

    public string Describe() => $"'{_rig.name}': {_solve.DriveCount} joints driven{(_solve.Missing.Count > 0 ? " (missing: " + string.Join(", ", _solve.Missing) + ")" : "")}, leg {_vLeg:0.000} m, pelvis at rest {_c.PelvisRest} ({RestFrom})";

    IJoint Find(string name)
    {
        if (_wrapped.TryGetValue(name, out TJoint j)) return j;
        if (!_joints.TryGetValue(name, out Transform t)) return null;
        j = new TJoint { T = t, F = _frame };
        _wrapped[name] = j;
        return j;
    }

    static void Collect(Transform t, Dictionary<string, Transform> into, int depth)
    {
        if (t == null || depth > 40 || into.Count > 600) return;
        string n = t.name;
        if (n != null && n.EndsWith("_JNT", StringComparison.Ordinal) && !into.ContainsKey(n)) into[n] = t;
        for (int i = 0; i < t.childCount; i++) Collect(t.GetChild(i), into, depth + 1);
    }

    static float[] DataOf(OwnAnimData.Clip c)
    {
        if (!Data.TryGetValue(c.Name, out float[] d)) { d = PoseSolve.Parse(c); Data[c.Name] = d; }
        return d;
    }

    /// <summary>
    /// The game started one of our casts: its animation from the start (from the pose of the moment, over FadeSeconds).
    /// A move fitted to its cast is stretched so that its hit meets the cast's end (the game's cast time already holds
    /// the attack speed); the others play at his x1.5.
    /// </summary>
    public string Start(Move move, float castTime, double late)
    {
        if (move == null || !Clips.TryGetValue(move.Clip, out OwnAnimData.Clip clip)) return "no such clip";
        // the middle of the hit meets the cast's end (the game's cast time holds the attack speed); (0.5.0) the hit's
        // marks and the speed may come from the weapon file (set on his web page), else the clip's own marks and x1.5
        double hitStart = move.HitStart >= 0 ? move.HitStart : clip.SwingStart, hitEnd = move.HitEnd >= 0 ? move.HitEnd : clip.SwingEnd;
        double mid = (hitStart + hitEnd) * 0.5;
        double rate = move.Rate > 0 ? move.Rate : BaseRate;
        if (move.FitToCast && castTime > 0.02f && mid > 0.01) rate = Math.Clamp(mid / castTime, 0.75, 3.0);
        string cut = _clip != null && _time < _clip.Length
            ? $"; {_clip.Name} cut at {_time:0.000} of its hit {_hitStart:0.000}-{_hitEnd:0.000} (clip seconds)"
            : "";
        _fade = move.FadeIn > 0 ? move.FadeIn : FadeSeconds;
        if (_lastFrame != null && (_wFull > 0.01 || _wUp > 0.01)) { _fadeFrom = _lastFrame; _fadeT = 0; }
        _clip = clip;
        _rate = rate;
        // a cast seen late (another player's, from the server) starts where it is now, but its hit is always shown whole
        _time = Math.Min(Math.Clamp(late, 0, 0.5) * rate, hitStart);
        _hitStart = hitStart;
        _hitEnd = hitEnd;
        _stripRoot = clip.Name.EndsWith("_RM", StringComparison.Ordinal);
        V[] first = PoseSolve.Sample(clip, DataOf(clip), 0);
        int pelvis = Array.IndexOf(OwnAnimData.Joints, "pelvis");
        _rootStart = first[pelvis];
        _c.SourcePelvis0 = first[pelvis];
        _c.K = _vLeg / PoseSolve.SourceLeg(first, OwnAnimData.Joints);
        Shield.Start(move.ShieldKeys, clip.Length, _fade);
        Started++;
        return $"rate x{rate:0.00}, from clip second {_time:0.000}{cut}";
    }

    public void Stop()
    {
        _clip = null;
        _wFull = _wUp = _wStance = 0;
        _fadeFrom = null;
        Shield.Stop();
    }

    /// <summary>Once a frame, after the game's IK (or from our own LateUpdate when the handler did not run).</summary>
    public void Pass()
    {
        if (PassFrame == Time.frameCount) return;
        PassFrame = Time.frameCount;
        _frame.RigRot = Q.From(_rig.rotation).Normalized;
        _frame.RigRotInv = _frame.RigRot.Inverse;
        _frame.RigPos = V.From(_rig.position);

        double dt = Math.Max(Time.deltaTime, 1e-4);
        Moving(dt);
        bool playing = _clip != null && _time < _clip.Length;

        // the reference pose: a calm frame (standing, no animation of ours) of the game's own idle with this weapon
        if (!playing && _wFull < 0.001 && _wUp < 0.001 && _speed < 0.05) _still += dt; else _still = 0;
        if (_still > 0.4 && (!_refClean || _still > 5))
        {
            _solve.CaptureReference();
            _refClean = true;
            _still = 0.4 - 30;      // next look in half a minute of standing still
        }

        if (playing)
        {
            _time += dt * _rate;
            if (_time >= _clip.Length) Played++;
        }
        // in over the move's own fade (a quick strike would be over before 0.1 s: his «рывок запаздывает»), out over 0.1 s
        double step = dt / (playing ? _fade : FadeSeconds);
        bool moving = _speed > 0.5;
        _wFull = Toward(_wFull, playing && !moving ? 1 : 0, step);
        _wUp = Toward(_wUp, playing ? 1 : 0, step);

        // (0.7.0) the stance first: our moves then start from it and come back to it
        bool stance = _stance != null && Plugin.Stance.Value && !Busy;
        _wStance = Toward(_wStance, stance ? 1 : 0, dt / StanceFade);
        if (_wStance > 0.001 && _stance != null)
        {
            if (_solve.SolveLeftArm(_stance, _wStance)) StanceFrames++; else StanceFailed++;
        }

        if (_clip != null && (_wFull > 0.001 || _wUp > 0.001))
        {
            V[] s = PoseSolve.Sample(_clip, DataOf(_clip), Math.Min(_time, _clip.Length));
            if (_stripRoot)
            {
                // the strike's own step (1 m) is not ours to make: the body stays where the game has it
                int p = Array.IndexOf(OwnAnimData.Joints, "pelvis");
                V shift = new V(s[p].X - _rootStart.X, 0, s[p].Z - _rootStart.Z);
                for (int i = 0; i < s.Length; i++) s[i] = s[i] - shift;
            }
            if (_fadeFrom != null)
            {
                _fadeT += dt;
                double a = Math.Min(1, _fadeT / _fade);
                for (int i = 0; i < s.Length; i++) s[i] = _fadeFrom[i] + (s[i] - _fadeFrom[i]) * a;
                if (a >= 1) _fadeFrom = null;
            }
            _lastFrame = s;
            _solve.Solve(s, _wFull, _wUp, _c);
        }
        else if (!playing) { _clip = null; _lastFrame = null; }
        // (0.6.0) the shield's correction of this moment, as strong as our animation is on the model
        Shield.Update(_clip != null ? _time : -1, Math.Max(_wFull, _wUp), dt);
    }

    /// <summary>While one of our animations plays, the game's IK on this model is scaled down (it sets its weights again every frame).</summary>
    public void Mute(ProjectM.VampireSecondaryAnimationHandler h)
    {
        double w = Math.Max(_wFull, _wUp);
        if (w <= 0.001) return;
        float k = (float)(1 - w);
        if (h.LeftArmIK != null && h.LeftArmIK.solver != null) { h.LeftArmIK.solver.IKPositionWeight *= k; h.LeftArmIK.solver.IKRotationWeight *= k; }
        if (h.RightArmIK != null && h.RightArmIK.solver != null) { h.RightArmIK.solver.IKPositionWeight *= k; h.RightArmIK.solver.IKRotationWeight *= k; }
        if (h._SpineIK != null && h._SpineIK.solver != null) h._SpineIK.solver.IKPositionWeight *= k;
        if (h._ChestIK != null && h._ChestIK.solver != null) h._ChestIK.solver.IKPositionWeight *= k;
        if (h._HeadIK != null && h._HeadIK.solver != null) h._HeadIK.solver.IKPositionWeight *= k;
    }

    void Moving(double dt)
    {
        V rp = V.From(_rig.position);
        if (_hasLastPos)
        {
            double v = new V(rp.X - _lastRigPos.X, 0, rp.Z - _lastRigPos.Z).Length / dt;
            if (v > 30) v = 0;     // a teleport, not a walk
            _speed += (v - _speed) * Math.Min(1, dt * 8);
        }
        _lastRigPos = rp;
        _hasLastPos = true;
    }

    static double Toward(double v, double target, double step) => v < target ? Math.Min(target, v + step) : Math.Max(target, v - step);
}

/// <summary>
/// The vampire's rest pose (bind pose of its body mesh): the pelvis's place and the ankles' height, which the solver
/// needs to set the feet on the ground. The measured male values when the bind poses cannot be read. (AnimLab Retarget.)
/// </summary>
internal struct RestPose
{
    public V Pelvis;
    public double Ankle;
    public string From;

    public static RestPose Read(Transform rig)
    {
        var r = new RestPose { Pelvis = new V(0, 0.9854, 0.0388), Ankle = 0.0757, From = "measured male values" };
        try
        {
            Transform geo = rig.Find("Body_GEO");
            SkinnedMeshRenderer smr = geo != null ? geo.GetComponent<SkinnedMeshRenderer>() : null;
            Mesh mesh = smr != null ? smr.sharedMesh : null;
            var bones = smr?.bones;
            var binds = mesh?.bindposes;
            if (bones == null || binds == null || bones.Length != binds.Length || bones.Length == 0) return r;
            M rigFromGeo = M.From(rig.worldToLocalMatrix) * M.From(geo.localToWorldMatrix);
            var rest = new Dictionary<string, M>();
            for (int i = 0; i < bones.Length; i++)
                if (bones[i] != null) rest[bones[i].name] = rigFromGeo * M.From(binds[i]).Inverse();
            int got = 0;
            if (rest.TryGetValue("Pelvis_JNT", out M pelvis))
            {
                Transform p = null;
                foreach (Transform b in bones) if (b != null && b.name == "Pelvis_JNT") { p = b.parent; break; }
                M parent = p != null && rest.TryGetValue(p.name, out M pw) ? pw : p != null ? M.From(rig.worldToLocalMatrix) * M.From(p.localToWorldMatrix) : M.Identity;
                V local = (parent.Inverse() * pelvis).Translation;
                if (local.Y > 0.3) { r.Pelvis = local; got++; }
            }
            if (rest.TryGetValue("Left_Ankle_JNT", out M la) && rest.TryGetValue("Right_Ankle_JNT", out M ra))
            {
                double a = Math.Min(la.Translation.Y, ra.Translation.Y);
                if (a > 0.01) { r.Ankle = a; got++; }
            }
            if (got > 0) r.From = $"bind poses ({got} of 2)";
        }
        catch (Exception ex) { r.From = "measured male values (bind poses: " + ex.GetType().Name + ")"; }
        return r;
    }
}
