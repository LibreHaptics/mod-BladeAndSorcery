using System;
using LibreHaptics.BladeAndSorcery.Protocol;

namespace LibreHaptics.BladeAndSorcery.Spatial
{
    /// <summary>
    /// Anatomical body part classification mapped from ThunderRoad.RagdollPart.Type.
    /// </summary>
    public enum BodyPartKind
    {
        Unknown = 0,
        Torso = 1,
        Head = 2,
        Neck = 3,
        LeftArm = 4,
        RightArm = 5,
        LeftHand = 6,
        RightHand = 7,
        LeftLeg = 8,
        RightLeg = 9,
        LeftFoot = 10,
        RightFoot = 11
    }

    /// <summary>
    /// Physical holster slot classification mapped from ThunderRoad.Holder.DrawSlot.
    /// </summary>
    public enum HolsterSlotKind
    {
        BackLeft = 0,
        BackRight = 1,
        HipsLeft = 2,
        HipsRight = 3
    }

    /// <summary>
    /// Projected Torso Coordinate Space (TCS) hit coordinates and anatomical zone.
    /// </summary>
    public readonly struct TcsHitPoint
    {
        public readonly float X;
        public readonly float Y;
        public readonly float Z;
        public readonly LH_ZoneHint ZoneHint;
        public readonly bool IsHeadshot;

        public TcsHitPoint(float x, float y, float z, LH_ZoneHint zoneHint, bool isHeadshot)
        {
            X = x;
            Y = y;
            Z = z;
            ZoneHint = zoneHint;
            IsHeadshot = isHeadshot;
        }
    }

    /// <summary>
    /// Pure Torso Coordinate Space (TCS) mathematical projector (ABI v1.1 Section 5).
    /// Maps Unity left-handed world deltas (+X Right, +Y Up, +Z Forward) relative to player horizontal forward
    /// onto the pure unit torso cylinder (ux, y, uz) with ux^2 + uz^2 == 1, ZERO Z-flattening, and canonical anchors.
    /// </summary>
    public static class TcsProjector
    {
        // Canonical ABI v1.1 anatomical anchors
        public const float HeadY = 1.35f;
        public const float FeetY = -1.25f;

        public const float ArmAbsX = 1.40f;
        public const float ArmY = 0.35f;
        public const float ArmZ = 0.25f;

        public const float HandAbsX = 1.80f;
        public const float HandY = 0.20f;
        public const float HandZ = 0.50f;

        public const float HeartX = -0.30f;
        public const float HeartY = 0.65f;
        public const float HeartZ = 0.95f;

        public const float TorsoMinY = -0.85f;
        public const float TorsoMaxY = 0.85f;
        public const float DefaultTorsoHalfHeightMeters = 0.32f;

        /// <summary>
        /// Returns canonical ArmLeft or ArmRight TCS anchor: (±1.40, 0.35, 0.25).
        /// </summary>
        public static TcsHitPoint GetArmAnchor(bool isLeft)
        {
            return isLeft
                ? new TcsHitPoint(-ArmAbsX, ArmY, ArmZ, LH_ZoneHint.ArmLeft, false)
                : new TcsHitPoint(ArmAbsX, ArmY, ArmZ, LH_ZoneHint.ArmRight, false);
        }

        /// <summary>
        /// Returns canonical HandLeft or HandRight TCS anchor: (±1.80, 0.20, 0.50).
        /// </summary>
        public static TcsHitPoint GetHandAnchor(bool isLeft)
        {
            return isLeft
                ? new TcsHitPoint(-HandAbsX, HandY, HandZ, LH_ZoneHint.HandLeft, false)
                : new TcsHitPoint(HandAbsX, HandY, HandZ, LH_ZoneHint.HandRight, false);
        }

        /// <summary>
        /// Returns canonical Heart TCS anchor on upper-left chest: (-0.30, 0.65, 0.95).
        /// </summary>
        public static TcsHitPoint GetHeartAnchor()
        {
            return new TcsHitPoint(HeartX, HeartY, HeartZ, LH_ZoneHint.Torso, false);
        }

        /// <summary>
        /// Returns canonical Holster slot coordinates on the vest cylinder.
        /// </summary>
        public static TcsHitPoint GetHolsterAnchor(HolsterSlotKind slot)
        {
            switch (slot)
            {
                case HolsterSlotKind.BackLeft:
                    return new TcsHitPoint(-0.55f, 0.65f, -0.90f, LH_ZoneHint.Torso, false);
                case HolsterSlotKind.BackRight:
                    return new TcsHitPoint(0.55f, 0.65f, -0.90f, LH_ZoneHint.Torso, false);
                case HolsterSlotKind.HipsLeft:
                    return new TcsHitPoint(-0.75f, -0.70f, 0.35f, LH_ZoneHint.Torso, false);
                case HolsterSlotKind.HipsRight:
                default:
                    return new TcsHitPoint(0.75f, -0.70f, 0.35f, LH_ZoneHint.Torso, false);
            }
        }

        /// <summary>
        /// Projects a Unity world hit delta (hitPos - torsoCenter) into pure TCS coordinates.
        /// Uses horizontal yaw basis derived from playerForward (projected onto XZ plane) so head pitch/roll
        /// never distorts torso cylinder coordinates.
        /// </summary>
        public static TcsHitPoint ProjectHit(
            Vec3 worldDelta,
            Vec3 playerForward,
            BodyPartKind bodyPart,
            float torsoHalfHeightMeters = DefaultTorsoHalfHeightMeters)
        {
            // Compute horizontal unit forward (fx, fz) and unit right (rx, rz) in Unity left-handed space:
            // Up (0,1,0) x Forward (fx,0,fz) = (fz, 0, -fx) = Right.
            float fx = 0f;
            float fz = 1f;
            if (playerForward.IsFinite())
            {
                float flenSq = playerForward.X * playerForward.X + playerForward.Z * playerForward.Z;
                if (flenSq > 1e-6f)
                {
                    float inv = 1f / (float)Math.Sqrt(flenSq);
                    fx = playerForward.X * inv;
                    fz = playerForward.Z * inv;
                }
            }

            float rx = fz;
            float rz = -fx;

            float ux = 0f;
            float uz = 1f;
            float dy = 0f;

            if (worldDelta.IsFinite())
            {
                float localX = worldDelta.X * rx + worldDelta.Z * rz; // +Right, -Left
                float localZ = worldDelta.X * fx + worldDelta.Z * fz; // +Front, -Back
                float horizSq = localX * localX + localZ * localZ;
                if (horizSq > 1e-6f)
                {
                    float invH = 1f / (float)Math.Sqrt(horizSq);
                    ux = localX * invH;
                    uz = localZ * invH;
                }
                dy = worldDelta.Y;
            }

            // Explicit anatomical RagdollPart overrides first
            switch (bodyPart)
            {
                case BodyPartKind.Head:
                case BodyPartKind.Neck:
                    return new TcsHitPoint(ux, HeadY, uz, LH_ZoneHint.Head, true);

                case BodyPartKind.LeftArm:
                    return GetArmAnchor(isLeft: true);

                case BodyPartKind.RightArm:
                    return GetArmAnchor(isLeft: false);

                case BodyPartKind.LeftHand:
                    return GetHandAnchor(isLeft: true);

                case BodyPartKind.RightHand:
                    return GetHandAnchor(isLeft: false);

                case BodyPartKind.LeftLeg:
                case BodyPartKind.RightLeg:
                case BodyPartKind.LeftFoot:
                case BodyPartKind.RightFoot:
                    return new TcsHitPoint(ux, FeetY, uz, LH_ZoneHint.Feet, false);

                case BodyPartKind.Torso:
                {
                    float halfH = (float.IsNaN(torsoHalfHeightMeters) || float.IsInfinity(torsoHalfHeightMeters) || torsoHalfHeightMeters < 0.10f)
                        ? DefaultTorsoHalfHeightMeters
                        : torsoHalfHeightMeters;
                    float y = Clamp(dy / halfH, TorsoMinY, TorsoMaxY);
                    return new TcsHitPoint(ux, y, uz, LH_ZoneHint.Torso, false);
                }

                case BodyPartKind.Unknown:
                default:
                {
                    float halfH = (float.IsNaN(torsoHalfHeightMeters) || float.IsInfinity(torsoHalfHeightMeters) || torsoHalfHeightMeters < 0.10f)
                        ? DefaultTorsoHalfHeightMeters
                        : torsoHalfHeightMeters;
                    float normalizedY = dy / halfH;
                    if (normalizedY > 1.15f)
                    {
                        return new TcsHitPoint(ux, HeadY, uz, LH_ZoneHint.Head, true);
                    }
                    if (normalizedY < -1.15f)
                    {
                        return new TcsHitPoint(ux, FeetY, uz, LH_ZoneHint.Feet, false);
                    }
                    float y = Clamp(normalizedY, TorsoMinY, TorsoMaxY);
                    return new TcsHitPoint(ux, y, uz, LH_ZoneHint.Torso, false);
                }
            }
        }

        /// <summary>
        /// Projects a dimensionless 3D world direction (e.g. a normalized Gravity Push incoming vector)
        /// onto the horizontal unit torso cylinder without dividing Y by torso half-height in meters.
        /// </summary>
        public static TcsHitPoint ProjectDirection(
            Vec3 worldDirection,
            Vec3 playerForward,
            float verticalScale = 0.70f)
        {
            float fx = 0f;
            float fz = 1f;
            if (playerForward.IsFinite())
            {
                float flenSq = playerForward.X * playerForward.X + playerForward.Z * playerForward.Z;
                if (flenSq > 1e-6f)
                {
                    float inv = 1f / (float)Math.Sqrt(flenSq);
                    fx = playerForward.X * inv;
                    fz = playerForward.Z * inv;
                }
            }

            float rx = fz;
            float rz = -fx;

            float ux = 0f;
            float uz = 1f;
            float ny = 0f;

            if (worldDirection.IsFinite())
            {
                float lenSq = worldDirection.X * worldDirection.X +
                              worldDirection.Y * worldDirection.Y +
                              worldDirection.Z * worldDirection.Z;
                if (lenSq > 1e-6f)
                {
                    float inv3 = 1f / (float)Math.Sqrt(lenSq);
                    float dx = worldDirection.X * inv3;
                    float dy = worldDirection.Y * inv3;
                    float dz = worldDirection.Z * inv3;

                    float localX = dx * rx + dz * rz;
                    float localZ = dx * fx + dz * fz;
                    float horizSq = localX * localX + localZ * localZ;
                    if (horizSq > 1e-6f)
                    {
                        float invH = 1f / (float)Math.Sqrt(horizSq);
                        ux = localX * invH;
                        uz = localZ * invH;
                    }
                    ny = Clamp(dy * verticalScale, TorsoMinY, TorsoMaxY);
                }
            }

            return new TcsHitPoint(ux, ny, uz, LH_ZoneHint.Torso, false);
        }

        /// <summary>
        /// Computes the opposite exit point across the torso unit cylinder for deep through-body piercing.
        /// </summary>
        public static TcsHitPoint ProjectOppositeTorsoExit(in TcsHitPoint entry)
        {
            return new TcsHitPoint(
                -entry.X,
                Clamp(entry.Y, TorsoMinY, TorsoMaxY),
                -entry.Z,
                LH_ZoneHint.Torso,
                false);
        }

        /// <summary>
        /// Projects a Unity world-space blade impact velocity onto the unit torso cylinder tangent plane
        /// at <paramref name="center"/>, yielding a normalized 2D slash direction
        /// (<paramref name="dirAzimuth"/> along increasing cylinder angle theta = atan2(ux, uz),
        /// <paramref name="dirY"/> along vertical +Up/-Down).
        /// Falls back to a natural diagonal torso cut when velocity is near zero.
        /// </summary>
        public static void ProjectSlashTangent(
            in TcsHitPoint center,
            Vec3 worldVelocity,
            Vec3 playerForward,
            out float dirAzimuth,
            out float dirY)
        {
            float fx = 0f;
            float fz = 1f;
            if (playerForward.IsFinite())
            {
                float flenSq = playerForward.X * playerForward.X + playerForward.Z * playerForward.Z;
                if (flenSq > 1e-6f)
                {
                    float inv = 1f / (float)Math.Sqrt(flenSq);
                    fx = playerForward.X * inv;
                    fz = playerForward.Z * inv;
                }
            }

            float rx = fz;
            float rz = -fx;

            // Normalize center XZ onto unit circle
            float cx = center.X;
            float cz = center.Z;
            float cLenSq = cx * cx + cz * cz;
            if (cLenSq > 1e-6f)
            {
                float invC = 1f / (float)Math.Sqrt(cLenSq);
                cx *= invC;
                cz *= invC;
            }
            else
            {
                cx = 0f;
                cz = 1f;
            }

            if (worldVelocity.IsFinite())
            {
                float vx = worldVelocity.X * rx + worldVelocity.Z * rz; // +Right, -Left
                float vy = worldVelocity.Y;                             // +Up, -Down
                float vz = worldVelocity.X * fx + worldVelocity.Z * fz; // +Front, -Back

                // Tangent vector of (sin(theta), cos(theta)) w.r.t. theta is (cos(theta), -sin(theta)) = (cz, -cx)
                float vTang = vx * cz - vz * cx;
                float tangLenSq = vTang * vTang + vy * vy;
                if (tangLenSq >= 0.04f) // >= 0.2 m/s tangential blade motion
                {
                    float invT = 1f / (float)Math.Sqrt(tangLenSq);
                    dirAzimuth = vTang * invT;
                    dirY = vy * invT;
                    return;
                }
            }

            // Natural fallback diagonal slash across the torso (shoulder -> opposite hip)
            dirAzimuth = cx >= 0f ? -0.78f : 0.78f;
            dirY = -0.625f;
        }

        /// <summary>
        /// Steps along a torso slash line centered at <paramref name="center"/> along (<paramref name="dirAzimuth"/>, <paramref name="dirY"/>)
        /// by <paramref name="signedOffset"/> (radians azimuth / TCS units vertical), shifting vertical center if needed
        /// so all steps in [-halfSpan..+halfSpan] span distinct torso rows without piling up on TorsoMinY/TorsoMaxY.
        /// Always preserves unit cylinder invariant ux^2 + uz^2 == 1.
        /// </summary>
        public static TcsHitPoint StepTorsoAlongSlash(
            in TcsHitPoint center,
            float dirAzimuth,
            float dirY,
            float signedOffset,
            float halfSpan = 0.72f)
        {
            float baseTheta = (float)Math.Atan2(center.X, center.Z);
            float theta = baseTheta + signedOffset * dirAzimuth;
            float ux = (float)Math.Sin(theta);
            float uz = (float)Math.Cos(theta);

            // Re-center vertical span inside [TorsoMinY, TorsoMaxY] so edge hits still draw a full line
            float yHalfExtent = Math.Abs(halfSpan * dirY);
            float minCenterY = TorsoMinY + yHalfExtent;
            float maxCenterY = TorsoMaxY - yHalfExtent;
            float effectiveCenterY = minCenterY <= maxCenterY
                ? Clamp(center.Y, minCenterY, maxCenterY)
                : 0f;

            float y = Clamp(effectiveCenterY + signedOffset * dirY, TorsoMinY, TorsoMaxY);
            return new TcsHitPoint(ux, y, uz, LH_ZoneHint.Torso, false);
        }

        private static float Clamp(float v, float min, float max)
        {
            if (v < min) return min;
            if (v > max) return max;
            return v;
        }
    }
}
