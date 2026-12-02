using System;

namespace LibreHaptics.BladeAndSorcery.Spatial
{
    /// <summary>
    /// Pure value-type 3D vector independent of UnityEngine for deterministic unit testing.
    /// Follows Unity's left-handed world axes: +X Right, +Y Up, +Z Forward.
    /// </summary>
    public readonly struct Vec3
    {
        public readonly float X;
        public readonly float Y;
        public readonly float Z;

        public static readonly Vec3 Zero = new Vec3(0f, 0f, 0f);
        public static readonly Vec3 Up = new Vec3(0f, 1f, 0f);
        public static readonly Vec3 Forward = new Vec3(0f, 0f, 1f);

        public Vec3(float x, float y, float z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public float SqrMagnitude => X * X + Y * Y + Z * Z;
        public float Magnitude => (float)Math.Sqrt(SqrMagnitude);

        public static Vec3 operator -(Vec3 a, Vec3 b) => new Vec3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static Vec3 operator +(Vec3 a, Vec3 b) => new Vec3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static Vec3 operator *(Vec3 a, float s) => new Vec3(a.X * s, a.Y * s, a.Z * s);

        public bool IsFinite()
        {
            return !(float.IsNaN(X) || float.IsInfinity(X)
                || float.IsNaN(Y) || float.IsInfinity(Y)
                || float.IsNaN(Z) || float.IsInfinity(Z));
        }
    }
}
