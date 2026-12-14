using System;
using UnityEngine;

namespace SwordShield;

// Copied from AnimLab (Retarget.cs): double-precision vectors, quaternions and matrices for the pose solver.
internal readonly struct V
{
    public readonly double X, Y, Z;
    public V(double x, double y, double z) { X = x; Y = y; Z = z; }
    public static V From(Vector3 v) => new(v.x, v.y, v.z);
    public Vector3 ToUnity() { Vector3 v = default; v.x = (float)X; v.y = (float)Y; v.z = (float)Z; return v; }
    public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);
    public static V operator +(V a, V b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static V operator -(V a, V b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static V operator *(V a, double k) => new(a.X * k, a.Y * k, a.Z * k);
    public override string ToString() => $"({X:0.0000} {Y:0.0000} {Z:0.0000})";
}

internal readonly struct Q
{
    public readonly double X, Y, Z, W;
    public Q(double x, double y, double z, double w) { X = x; Y = y; Z = z; W = w; }
    public static readonly Q Identity = new(0, 0, 0, 1);
    public static Q From(Quaternion q) => new(q.x, q.y, q.z, q.w);
    public Quaternion ToUnity() { Quaternion q = default; q.x = (float)X; q.y = (float)Y; q.z = (float)Z; q.w = (float)W; return q; }
    public static Q operator *(Q a, Q b) => new(
        a.W * b.X + a.X * b.W + a.Y * b.Z - a.Z * b.Y,
        a.W * b.Y - a.X * b.Z + a.Y * b.W + a.Z * b.X,
        a.W * b.Z + a.X * b.Y - a.Y * b.X + a.Z * b.W,
        a.W * b.W - a.X * b.X - a.Y * b.Y - a.Z * b.Z);
    public Q Inverse => new(-X, -Y, -Z, W);
    public Q Normalized
    {
        get
        {
            double n = Math.Sqrt(X * X + Y * Y + Z * Z + W * W);
            return n < 1e-12 ? Identity : new Q(X / n, Y / n, Z / n, W / n);
        }
    }
    // (0.6.0) atan2, not acos(W): acos near 1 loses the small angles (a float W alone reads as 0.02 deg)
    public double AngleDeg => 2 * Math.Atan2(Math.Sqrt(X * X + Y * Y + Z * Z), Math.Abs(W)) * 180 / Math.PI;
    public V Rotate(V v)
    {
        Q r = this * new Q(v.X, v.Y, v.Z, 0) * Inverse;
        return new V(r.X, r.Y, r.Z);
    }
    /// <summary>(0.6.0) Unity's Quaternion.Euler(x, y, z) in degrees (z, then x, then y, around fixed axes): own math.</summary>
    public static Q Euler(double x, double y, double z)
    {
        static Q Axis(double deg, double ax, double ay, double az)
        {
            double h = deg * Math.PI / 360, s = Math.Sin(h);
            return new Q(ax * s, ay * s, az * s, Math.Cos(h));
        }
        return (Axis(y, 0, 1, 0) * Axis(x, 1, 0, 0) * Axis(z, 0, 0, 1)).Normalized;
    }

    /// <summary>(0.6.0) Spherical, the short way round (as three.js's slerp on his page).</summary>
    public static Q Slerp(Q a, Q b, double t)
    {
        double dot = a.X * b.X + a.Y * b.Y + a.Z * b.Z + a.W * b.W;
        if (dot < 0) { b = new Q(-b.X, -b.Y, -b.Z, -b.W); dot = -dot; }
        if (dot > 0.9995) return Nlerp(a, b, t);
        double th = Math.Acos(Math.Min(1, dot)), s = Math.Sin(th);
        double wa = Math.Sin((1 - t) * th) / s, wb = Math.Sin(t * th) / s;
        return new Q(a.X * wa + b.X * wb, a.Y * wa + b.Y * wb, a.Z * wa + b.Z * wb, a.W * wa + b.W * wb).Normalized;
    }

    public static Q Nlerp(Q a, Q b, double t)
    {
        double dot = a.X * b.X + a.Y * b.Y + a.Z * b.Z + a.W * b.W;
        double s = dot < 0 ? -1 : 1;
        return new Q(a.X + (s * b.X - a.X) * t, a.Y + (s * b.Y - a.Y) * t, a.Z + (s * b.Z - a.Z) * t, a.W + (s * b.W - a.W) * t).Normalized;
    }
}

/// <summary>4x4 matrix, column vectors (as Unity): m[row, col].</summary>
internal sealed class M
{
    readonly double[,] m = new double[4, 4];
    public static M Identity { get { var r = new M(); for (int i = 0; i < 4; i++) r.m[i, i] = 1; return r; } }

    public static M From(Matrix4x4 u)
    {
        var r = new M();
        r.m[0, 0] = u.m00; r.m[0, 1] = u.m01; r.m[0, 2] = u.m02; r.m[0, 3] = u.m03;
        r.m[1, 0] = u.m10; r.m[1, 1] = u.m11; r.m[1, 2] = u.m12; r.m[1, 3] = u.m13;
        r.m[2, 0] = u.m20; r.m[2, 1] = u.m21; r.m[2, 2] = u.m22; r.m[2, 3] = u.m23;
        r.m[3, 0] = u.m30; r.m[3, 1] = u.m31; r.m[3, 2] = u.m32; r.m[3, 3] = u.m33;
        return r;
    }

    public static M operator *(M a, M b)
    {
        var r = new M();
        for (int i = 0; i < 4; i++)
            for (int j = 0; j < 4; j++)
            {
                double s = 0;
                for (int k = 0; k < 4; k++) s += a.m[i, k] * b.m[k, j];
                r.m[i, j] = s;
            }
        return r;
    }

    public M Inverse()
    {
        var a = new double[4, 8];
        for (int i = 0; i < 4; i++)
        {
            for (int j = 0; j < 4; j++) a[i, j] = m[i, j];
            a[i, 4 + i] = 1;
        }
        for (int c = 0; c < 4; c++)
        {
            int p = c;
            for (int r = c + 1; r < 4; r++) if (Math.Abs(a[r, c]) > Math.Abs(a[p, c])) p = r;
            if (Math.Abs(a[p, c]) < 1e-12) throw new InvalidOperationException("matrix has no inverse");
            if (p != c) for (int j = 0; j < 8; j++) (a[c, j], a[p, j]) = (a[p, j], a[c, j]);
            double d = a[c, c];
            for (int j = 0; j < 8; j++) a[c, j] /= d;
            for (int r = 0; r < 4; r++)
            {
                if (r == c) continue;
                double f = a[r, c];
                if (f == 0) continue;
                for (int j = 0; j < 8; j++) a[r, j] -= f * a[c, j];
            }
        }
        var inv = new M();
        for (int i = 0; i < 4; i++) for (int j = 0; j < 4; j++) inv.m[i, j] = a[i, 4 + j];
        return inv;
    }

    public V Translation => new(m[0, 3], m[1, 3], m[2, 3]);

    public Q Rotation
    {
        get
        {
            // columns without scale
            double[] c0 = Col(0), c1 = Col(1), c2 = Col(2);
            double r00 = c0[0], r10 = c0[1], r20 = c0[2];
            double r01 = c1[0], r11 = c1[1], r21 = c1[2];
            double r02 = c2[0], r12 = c2[1], r22 = c2[2];
            double tr = r00 + r11 + r22, s;
            Q q;
            if (tr > 0) { s = Math.Sqrt(tr + 1) * 2; q = new Q((r21 - r12) / s, (r02 - r20) / s, (r10 - r01) / s, 0.25 * s); }
            else if (r00 > r11 && r00 > r22) { s = Math.Sqrt(1 + r00 - r11 - r22) * 2; q = new Q(0.25 * s, (r01 + r10) / s, (r02 + r20) / s, (r21 - r12) / s); }
            else if (r11 > r22) { s = Math.Sqrt(1 + r11 - r00 - r22) * 2; q = new Q((r01 + r10) / s, 0.25 * s, (r12 + r21) / s, (r02 - r20) / s); }
            else { s = Math.Sqrt(1 + r22 - r00 - r11) * 2; q = new Q((r02 + r20) / s, (r12 + r21) / s, 0.25 * s, (r10 - r01) / s); }
            return q.Normalized;
        }
    }

    double[] Col(int c)
    {
        double x = m[0, c], y = m[1, c], z = m[2, c];
        double l = Math.Sqrt(x * x + y * y + z * z);
        return l < 1e-12 ? new double[] { c == 0 ? 1 : 0, c == 1 ? 1 : 0, c == 2 ? 1 : 0 } : new[] { x / l, y / l, z / l };
    }
}
