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

        private static float Clamp(float v, float min, float max)
        {
            if (v < min) return min;
            if (v > max) return max;
            return v;
        }
    }
}
