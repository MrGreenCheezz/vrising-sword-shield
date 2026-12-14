using System;
using System.Collections.Generic;

namespace SwordShield;

/// <summary>A joint of the skeleton being posed; place and turn in the rig's space (the model's own axes).</summary>
internal interface IJoint
{
    V Pos { get; set; }
    Q Rot { get; set; }
    Q LocalRot { get; set; }
}

/// <summary>Numbers the pose needs besides the source frame.</summary>
internal struct PoseConstants
{
    public double K;               // vampire leg length / source leg length
    public V PelvisRest;           // the vampire's pelvis at rest, rig space
    public V SourcePelvis0;        // the source pelvis in the clip's first frame
    public double SourceAnkleStand; // source ankle height with the foot flat on the ground
    public double AnkleStand;      // the vampire's ankle height with the foot flat (bind pose)
}

/// <summary>
/// Poses the vampire after the joint positions of an animation made for another skeleton (AnimLab 0.4.0).
///
/// Each driven joint is turned so the line to its next joint points like the source's line between the same two
/// joints; the vampire keeps his own bone lengths. The turn around that line starts from a REFERENCE pose of the vampire
/// (0.4.1: his idle, taken once; 0.4.0 started from the game's current frame, which carried the axe swing's twists).
/// Seven joints take the whole turn from two lines: the pelvis (up and the hips), the ribcage (up and the collars), the
/// wrists (to the middle finger and across the knuckles), and the three spine joints between them (up and a side line
/// blended from the hips to the collars), so the torso's twist spreads over the spine. The wrist's twist against its
/// reference goes half into the forearm's roll joint; roll and volume joints and the head go back to the reference.
/// Weapon joints keep their grip on the wrist from the game's pose. The pelvis moves as the source's (scaled by leg
/// length), and its height is set so the lower ankle stands where the source's does.
/// </summary>
internal sealed class PoseSolve
{
    sealed class Drive
    {
        public string Name;
        public IJoint Joint, Child, SideA, SideB, Roll, RollParent;
        public int From, To, SrcSideA = -1, SrcSideB = -1, SrcSideA2 = -1, SrcSideB2 = -1;
        public double SideF;
        public bool Lower;
        public Q? Ref;
        public V? RefSide;
        public double MaxTwist;
    }

    sealed class Extra { public string Name; public IJoint Joint; public bool Lower; public Q? Ref; }

    // vampire joint, the joint it points to ('|' = alternatives), source from, source to, side joints (vampire), side
    // joints (source), lower body, roll joint for half the twist
    static readonly (string Joint, string Child, string From, string To, string SideA, string SideB, string SrcA, string SrcB, bool Lower, string Roll)[] Table =
    {
        ("Pelvis_JNT", "Spine_JNT", "pelvis", "spine_01", "Left_Hip_JNT", "Right_Hip_JNT", "thigh_l", "thigh_r", true, null),
        ("Left_Hip_JNT", "Left_Knee_JNT", "thigh_l", "calf_l", null, null, null, null, true, null),
        ("Left_Knee_JNT", "Left_Ankle_JNT", "calf_l", "foot_l", null, null, null, null, true, null),
        ("Left_Ankle_JNT", "Left_Ball_JNT", "foot_l", "ball_l", null, null, null, null, true, null),
        ("Right_Hip_JNT", "Right_Knee_JNT", "thigh_r", "calf_r", null, null, null, null, true, null),
        ("Right_Knee_JNT", "Right_Ankle_JNT", "calf_r", "foot_r", null, null, null, null, true, null),
        ("Right_Ankle_JNT", "Right_Ball_JNT", "foot_r", "ball_r", null, null, null, null, true, null),
        ("Spine_JNT", "Gut_JNT", "spine_01", "spine_02", null, null, null, null, false, null),
        ("Gut_JNT", "Chest_JNT", "spine_02", "spine_03", null, null, null, null, false, null),
        ("Chest_JNT", "Ribcage_JNT|NeckHead01_JNT", "spine_03", "neck_01", null, null, null, null, false, null),
        ("Ribcage_JNT", "NeckBase_JNT", "spine_03", "neck_01", "Left_Collar_JNT", "Right_Collar_JNT", "clavicle_l", "clavicle_r", false, null),
        ("Left_Collar_JNT", "Left_Shoulder_JNT", "clavicle_l", "upperarm_l", null, null, null, null, false, null),
        ("Left_Shoulder_JNT", "Left_Elbow_JNT", "upperarm_l", "lowerarm_l", null, null, null, null, false, null),
        ("Left_Elbow_JNT", "Left_Wrist_JNT", "lowerarm_l", "hand_l", null, null, null, null, false, null),
        ("Left_Wrist_JNT", "Left_Middle01_JNT", "hand_l", "middle_01_l", "Left_Index01_JNT", "Left_Pinky01_JNT", "index_01_l", "pinky_01_l", false, "Left_Elbow_roll02_JNT"),
        ("Right_Collar_JNT", "Right_Shoulder_JNT", "clavicle_r", "upperarm_r", null, null, null, null, false, null),
        ("Right_Shoulder_JNT", "Right_Elbow_JNT", "upperarm_r", "lowerarm_r", null, null, null, null, false, null),
        ("Right_Elbow_JNT", "Right_Wrist_JNT", "lowerarm_r", "hand_r", null, null, null, null, false, null),
        ("Right_Wrist_JNT", "Right_Middle01_JNT", "hand_r", "middle_01_r", "Right_Index01_JNT", "Right_Pinky01_JNT", "index_01_r", "pinky_01_r", false, "Right_Elbow_roll02_JNT"),
        ("NeckBase_JNT", "Neck01_JNT", "neck_01", "head", null, null, null, null, false, null),
        ("Neck01_JNT", "Neck02_JNT", "neck_01", "head", null, null, null, null, false, null),
        ("Neck02_JNT", "Head_JNT", "neck_01", "head", null, null, null, null, false, null),
        ("NeckHead01_JNT", "NeckHead02_JNT", "neck_01", "head", null, null, null, null, false, null), // the creature rig (offline check)
    };

    readonly List<Drive> _drives = new();
    readonly List<Extra> _extras = new();
    readonly IJoint _pelvis, _lAnkle, _rAnkle, _lWrist, _rWrist, _weapon1, _weapon2, _lHip, _rHip, _lCollar, _rCollar;
    public bool HasReference { get; private set; }
    readonly int _sPelvis, _sFootL, _sFootR;
    public readonly List<string> Missing = new();
    public int DriveCount => _drives.Count;

    /// <summary>When set, the left weapon joint is held this way on the left wrist (a shield's grip) instead of the game's grip.</summary>
    public (Q Rot, V Offset)? LeftGrip;

    /// <summary>Puts the left weapon joint on the left wrist with LeftGrip (also outside the clip, so the shield stays strapped).</summary>
    public void ApplyLeftGrip()
    {
        if (LeftGrip == null || _lWrist == null || _weapon2 == null) return;
        Q wr = _lWrist.Rot;
        _weapon2.Rot = (wr * LeftGrip.Value.Rot).Normalized;
        _weapon2.Pos = _lWrist.Pos + wr.Rotate(LeftGrip.Value.Offset);
    }

    public PoseSolve(Func<string, IJoint> find, string[] sourceJoints, IEnumerable<string> allJoints)
    {
        int Src(string n) => n == null ? -1 : Array.IndexOf(sourceJoints, n);
        IJoint First(string names)
        {
            if (names == null) return null;
            foreach (string n in names.Split('|')) { IJoint j = find(n); if (j != null) return j; }
            return null;
        }
        foreach (var e in Table)
        {
            IJoint joint = find(e.Joint), child = First(e.Child);
            int from = Src(e.From), to = Src(e.To);
            if (joint == null || child == null || from < 0 || to < 0) { Missing.Add(e.Joint); continue; }
            var d = new Drive { Name = e.Joint, Joint = joint, Child = child, From = from, To = to, Lower = e.Lower };
            IJoint a = find(e.SideA ?? ""), b = find(e.SideB ?? "");
            int sa = Src(e.SrcA), sb = Src(e.SrcB);
            if (a != null && b != null && sa >= 0 && sb >= 0) { d.SideA = a; d.SideB = b; d.SrcSideA = sa; d.SrcSideB = sb; }
            if (e.Roll != null) { d.Roll = find(e.Roll); d.RollParent = d.Roll != null ? find(e.Joint.Replace("Wrist", "Elbow")) : null; }
            _drives.Add(d);
        }
        _pelvis = find("Pelvis_JNT");
        _lAnkle = find("Left_Ankle_JNT"); _rAnkle = find("Right_Ankle_JNT");
        _lWrist = find("Left_Wrist_JNT"); _rWrist = find("Right_Wrist_JNT");
        _weapon1 = find("Weapon01_JNT"); _weapon2 = find("Weapon02_JNT");
        _sPelvis = Src("pelvis"); _sFootL = Src("foot_l"); _sFootR = Src("foot_r");
        _lHip = find("Left_Hip_JNT"); _rHip = find("Right_Hip_JNT"); _lCollar = find("Left_Collar_JNT"); _rCollar = find("Right_Collar_JNT");

        // the spine between the pelvis and the ribcage: a side line blended from the hips to the collars
        foreach (Drive d in _drives)
        {
            double f = d.Name switch { "Spine_JNT" => 0.25, "Gut_JNT" => 0.5, "Chest_JNT" => 0.75, _ => 0 };
            if (f <= 0 || d.SideA != null || _lHip == null || _rHip == null || _lCollar == null || _rCollar == null) continue;
            d.SrcSideA = Src("thigh_l"); d.SrcSideB = Src("thigh_r"); d.SrcSideA2 = Src("clavicle_l"); d.SrcSideB2 = Src("clavicle_r"); d.SideF = f;
        }
        // joints that follow the reference: roll and volume joints, the head, the toes
        var driven = new HashSet<string>();
        foreach (Drive d in _drives) driven.Add(d.Name);
        foreach (string n in allJoints)
        {
            if (driven.Contains(n)) continue;
            bool helper = n.IndexOf("_roll", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("VPJ", StringComparison.Ordinal) >= 0
                          || n == "Head_JNT" || n == "Left_Ball_JNT" || n == "Right_Ball_JNT";
            if (!helper) continue;
            IJoint j = find(n);
            if (j == null) continue;
            bool lower = n.IndexOf("Hip", StringComparison.Ordinal) >= 0 || n.IndexOf("Ball", StringComparison.Ordinal) >= 0 || n.IndexOf("Knee", StringComparison.Ordinal) >= 0;
            _extras.Add(new Extra { Name = n, Joint = j, Lower = lower });
        }
    }

    /// <summary>Takes the current pose as the reference (call in an idle frame, before Solve changes anything).</summary>
    public void CaptureReference()
    {
        foreach (Drive d in _drives)
        {
            d.Ref = d.Joint.LocalRot;
            if (d.SideF > 0)
            {
                V hips = Unit(_lHip.Pos - _rHip.Pos), collars = Unit(_lCollar.Pos - _rCollar.Pos);
                V side = Unit(hips + (collars - hips) * d.SideF);
                d.RefSide = d.Joint.Rot.Inverse.Rotate(side);
            }
        }
        foreach (Extra e in _extras) e.Ref = e.Joint.LocalRot;
        HasReference = true;
    }

    /// <summary>The largest twist each driven joint got against its reference (around its own line), and resets the counts.</summary>
    public string TwistReport()
    {
        var parts = new List<string>();
        foreach (Drive d in _drives)
        {
            if (d.MaxTwist >= 30) parts.Add($"{d.Name.Replace("_JNT", "")} {d.MaxTwist:0}");
            d.MaxTwist = 0;
        }
        return parts.Count == 0 ? "no joint twisted 30 deg or more against the reference" : "twist against the reference (deg): " + string.Join(", ", parts);
    }

    /// <summary>Source leg length (hip to knee to ankle) in a frame.</summary>
    public static double SourceLeg(V[] s, string[] joints)
    {
        int h = Array.IndexOf(joints, "thigh_l"), k = Array.IndexOf(joints, "calf_l"), a = Array.IndexOf(joints, "foot_l");
        return (s[k] - s[h]).Length + (s[a] - s[k]).Length;
    }

    /// <summary>Poses the skeleton: legs and pelvis with weight wLow, the rest with wUp. Returns the lift given to the pelvis.</summary>
    public double Solve(V[] s, double wLow, double wUp, in PoseConstants c)
    {
        // the weapons' grip on the wrists, as the game's pose has it
        Grip g1 = Grip.Of(_rWrist, _weapon1), g2 = Grip.Of(_lWrist, _weapon2);

        if (wLow > 0.001 && _pelvis != null && _sPelvis >= 0)
        {
            V cur = _pelvis.Pos;
            V target = new(c.PelvisRest.X + (s[_sPelvis].X - c.SourcePelvis0.X) * c.K, cur.Y, c.PelvisRest.Z + (s[_sPelvis].Z - c.SourcePelvis0.Z) * c.K);
            _pelvis.Pos = cur + (target - cur) * wLow;
        }

        foreach (Drive d in _drives)
        {
            double w = d.Lower ? wLow : wUp;
            if (w < 0.001) continue;
            Turn(d, s, w);
        }

        foreach (Extra e in _extras)
        {
            double w = e.Lower ? wLow : wUp;
            if (w < 0.001 || e.Ref == null) continue;
            e.Joint.LocalRot = Q.Nlerp(e.Joint.LocalRot, e.Ref.Value, w);
        }
        foreach (Drive d in _drives) Roll(d, wUp);

        double lift = 0;
        if (wLow > 0.001 && _pelvis != null && _lAnkle != null && _rAnkle != null && _sFootL >= 0)
        {
            double lowest = Math.Min(_lAnkle.Pos.Y, _rAnkle.Pos.Y);
            double wanted = (Math.Min(s[_sFootL].Y, s[_sFootR].Y) - c.SourceAnkleStand) * c.K + c.AnkleStand;
            lift = (wanted - lowest) * wLow;
            V p = _pelvis.Pos;
            _pelvis.Pos = new V(p.X, p.Y + lift, p.Z);
        }

        g1.Restore(wUp);
        if (LeftGrip == null) g2.Restore(wUp);
        return lift;
    }

    /// <summary>One driven joint: its line (and side line) as the source's, with weight w against the pose it has now.</summary>
    void Turn(Drive d, V[] s, double w)
    {
            Q game = d.Joint.Rot;
            if (d.Ref != null) d.Joint.LocalRot = d.Ref.Value; // the turn around the line starts from the reference
            Q cur = d.Joint.Rot;
            V lp = cur.Inverse.Rotate(d.Child.Pos - d.Joint.Pos);
            V dp = s[d.To] - s[d.From];
            if (lp.Length < 1e-6 || dp.Length < 1e-6) { d.Joint.Rot = game; return; }
            Q target;
            if (d.SideA != null)
            {
                V ls = cur.Inverse.Rotate(d.SideA.Pos - d.SideB.Pos);
                V ds = s[d.SrcSideA] - s[d.SrcSideB];
                target = Frame(lp, ls, dp, ds) ?? FromTo(cur.Rotate(lp), dp) * cur;
            }
            else if (d.RefSide != null && d.SrcSideA2 >= 0)
            {
                V hips = Unit(s[d.SrcSideA] - s[d.SrcSideB]), collars = Unit(s[d.SrcSideA2] - s[d.SrcSideB2]);
                target = Frame(lp, d.RefSide.Value, dp, hips + (collars - hips) * d.SideF) ?? FromTo(cur.Rotate(lp), dp) * cur;
            }
            else target = FromTo(cur.Rotate(lp), dp) * cur;
            target = target.Normalized;
            if (d.Ref != null)
            {
                // how far the joint turned around its own line against the reference
                Q diff = (target * cur.Inverse).Normalized;
                V axis = Unit(cur.Rotate(lp));
                double along = diff.X * axis.X + diff.Y * axis.Y + diff.Z * axis.Z;
                double deg = Math.Abs(2 * Math.Atan2(along, diff.W) * 180 / Math.PI);
                if (deg > 180) deg = 360 - deg;
                d.MaxTwist = Math.Max(d.MaxTwist, deg);
            }
            d.Joint.Rot = Q.Nlerp(game, target, w);
    }

    static bool LeftArm(string joint) => joint.StartsWith("Left_", StringComparison.Ordinal)
        && (joint.Contains("Shoulder") || joint.Contains("Elbow") || joint.Contains("Wrist"));

    /// <summary>
    /// (0.7.0, his «в обычной стойке рука выгибается и щит странно ложится») The LEFT ARM alone after one source frame:
    /// shoulder, elbow and wrist (with the hand's own turn, which is what the shield hangs on), everything else stays
    /// the game's. The source's lines are taken relative to its chest and put on the vampire's chest as it stands in
    /// this frame, so the arm keeps its place on the body whatever the game's own animation does with the torso.
    /// Needs the reference (the arm's twist starts from it, as in Solve). Returns false when it cannot be done.
    /// </summary>
    public bool SolveLeftArm(V[] s, double w)
    {
        if (w < 0.001 || !HasReference) return false;
        Drive chest = _drives.Find(d => d.Name == "Ribcage_JNT" && d.SideA != null);
        if (chest == null) return false;
        Q? turn = Frame(s[chest.To] - s[chest.From], s[chest.SrcSideA] - s[chest.SrcSideB],
                        chest.Child.Pos - chest.Joint.Pos, chest.SideA.Pos - chest.SideB.Pos);
        if (turn == null) return false;
        var r = new V[s.Length];
        for (int i = 0; i < s.Length; i++) r[i] = turn.Value.Rotate(s[i]);

        Grip g2 = Grip.Of(_lWrist, _weapon2);
        foreach (Drive d in _drives) if (LeftArm(d.Name)) Turn(d, r, w);
        foreach (Extra e in _extras)
            if (e.Ref != null && LeftArm(e.Name)) e.Joint.LocalRot = Q.Nlerp(e.Joint.LocalRot, e.Ref.Value, w);
        foreach (Drive d in _drives) if (LeftArm(d.Name)) Roll(d, w);
        if (LeftGrip == null) g2.Restore(w);
        return true;
    }

    /// <summary>Half of the wrist's twist (against its reference, around the forearm) goes to the forearm's roll joint.</summary>
    void Roll(Drive d, double w)
    {
        if (d.Roll == null || d.RollParent == null || d.Ref == null || w < 0.001) return;
        Q rel = (d.RollParent.Rot.Inverse * d.Joint.Rot).Normalized;
        Q diff = (rel * d.Ref.Value.Inverse).Normalized;
        V axis = Unit(d.RollParent.Rot.Inverse.Rotate(d.Joint.Pos - d.RollParent.Pos)); // the forearm, in the elbow's frame
        double along = diff.X * axis.X + diff.Y * axis.Y + diff.Z * axis.Z;
        Q twist = new Q(axis.X * along, axis.Y * along, axis.Z * along, diff.W).Normalized;
        d.Roll.LocalRot = (Q.Nlerp(Q.Identity, twist, 0.5 * w) * d.Roll.LocalRot).Normalized;
    }

    readonly struct Grip
    {
        readonly IJoint _wrist, _weapon;
        readonly Q _rot;
        readonly V _offset;
        Grip(IJoint wrist, IJoint weapon, Q rot, V offset) { _wrist = wrist; _weapon = weapon; _rot = rot; _offset = offset; }

        public static Grip Of(IJoint wrist, IJoint weapon)
        {
            if (wrist == null || weapon == null) return default;
            Q inv = wrist.Rot.Inverse;
            return new Grip(wrist, weapon, (inv * weapon.Rot).Normalized, inv.Rotate(weapon.Pos - wrist.Pos));
        }

        public void Restore(double w)
        {
            if (_wrist == null || w < 0.001) return;
            Q wr = _wrist.Rot;
            Q rot = (wr * _rot).Normalized;
            V pos = _wrist.Pos + wr.Rotate(_offset);
            _weapon.Rot = Q.Nlerp(_weapon.Rot, rot, w);
            V cur = _weapon.Pos;
            _weapon.Pos = cur + (pos - cur) * w;
        }
    }

    // ---------------------------------------------------------------- math

    public static double Dot(V a, V b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    public static V Cross(V a, V b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
    public static V Unit(V a) { double l = a.Length; return l < 1e-12 ? new V(0, 0, 0) : a * (1 / l); }

    /// <summary>The shortest turn taking direction a onto direction b.</summary>
    public static Q FromTo(V a, V b)
    {
        V an = Unit(a), bn = Unit(b);
        double d = Dot(an, bn);
        if (d < -0.999999)
        {
            V axis = Cross(an, new V(1, 0, 0));
            if (axis.Length < 1e-6) axis = Cross(an, new V(0, 1, 0));
            axis = Unit(axis);
            return new Q(axis.X, axis.Y, axis.Z, 0);
        }
        V c = Cross(an, bn);
        return new Q(c.X, c.Y, c.Z, 1 + d).Normalized;
    }

    /// <summary>The turn taking the local pair (primary, side) onto the wanted pair; the primary exactly. Null when a pair is degenerate.</summary>
    public static Q? Frame(V localPrimary, V localSide, V primary, V side)
    {
        V x1 = Unit(localPrimary), z1 = Cross(x1, localSide);
        V x2 = Unit(primary), z2 = Cross(x2, side);
        if (z1.Length < 1e-6 || z2.Length < 1e-6) return null;
        z1 = Unit(z1); z2 = Unit(z2);
        V y1 = Cross(z1, x1), y2 = Cross(z2, x2);
        // R = B2 * B1^T, columns of B are x, y, z
        double r00 = x2.X * x1.X + y2.X * y1.X + z2.X * z1.X, r01 = x2.X * x1.Y + y2.X * y1.Y + z2.X * z1.Y, r02 = x2.X * x1.Z + y2.X * y1.Z + z2.X * z1.Z;
        double r10 = x2.Y * x1.X + y2.Y * y1.X + z2.Y * z1.X, r11 = x2.Y * x1.Y + y2.Y * y1.Y + z2.Y * z1.Y, r12 = x2.Y * x1.Z + y2.Y * y1.Z + z2.Y * z1.Z;
        double r20 = x2.Z * x1.X + y2.Z * y1.X + z2.Z * z1.X, r21 = x2.Z * x1.Y + y2.Z * y1.Y + z2.Z * z1.Y, r22 = x2.Z * x1.Z + y2.Z * y1.Z + z2.Z * z1.Z;
        return FromMatrix(r00, r01, r02, r10, r11, r12, r20, r21, r22);
    }

    public static Q FromMatrix(double r00, double r01, double r02, double r10, double r11, double r12, double r20, double r21, double r22)
    {
        double tr = r00 + r11 + r22, s;
        Q q;
        if (tr > 0) { s = Math.Sqrt(tr + 1) * 2; q = new Q((r21 - r12) / s, (r02 - r20) / s, (r10 - r01) / s, 0.25 * s); }
        else if (r00 > r11 && r00 > r22) { s = Math.Sqrt(1 + r00 - r11 - r22) * 2; q = new Q(0.25 * s, (r01 + r10) / s, (r02 + r20) / s, (r21 - r12) / s); }
        else if (r11 > r22) { s = Math.Sqrt(1 + r11 - r00 - r22) * 2; q = new Q((r01 + r10) / s, 0.25 * s, (r12 + r21) / s, (r02 - r20) / s); }
        else { s = Math.Sqrt(1 + r22 - r00 - r11) * 2; q = new Q((r02 + r20) / s, (r12 + r21) / s, 0.25 * s, (r10 - r01) / s); }
        return q.Normalized;
    }

    /// <summary>The source frame at time t (seconds), joints in the order of OwnAnimData.Joints.</summary>
    public static V[] Sample(OwnAnimData.Clip clip, float[] data, double t)
    {
        int joints = OwnAnimData.Joints.Length, frames = data.Length / (joints * 3);
        double f = Math.Clamp(t, 0, clip.Length) * clip.Fps;
        int i = Math.Min((int)Math.Floor(f), frames - 1), j = Math.Min(i + 1, frames - 1);
        double u = f - i;
        var s = new V[joints];
        for (int k = 0; k < joints; k++)
        {
            int a = (i * joints + k) * 3, b = (j * joints + k) * 3;
            s[k] = new V(data[a] + (data[b] - data[a]) * u, data[a + 1] + (data[b + 1] - data[a + 1]) * u, data[a + 2] + (data[b + 2] - data[a + 2]) * u);
        }
        return s;
    }

    public static float[] Parse(OwnAnimData.Clip clip)
    {
        string[] parts = clip.Data.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var data = new float[parts.Length];
        for (int i = 0; i < parts.Length; i++) data[i] = float.Parse(parts[i], System.Globalization.CultureInfo.InvariantCulture);
        return data;
    }
}
