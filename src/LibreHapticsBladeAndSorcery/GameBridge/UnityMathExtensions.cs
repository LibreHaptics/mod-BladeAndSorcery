using LibreHaptics.BladeAndSorcery.Spatial;
using ThunderRoad;
using UnityEngine;

namespace LibreHaptics.BladeAndSorcery.GameBridge
{
    /// <summary>
    /// Thin Unity / ThunderRoad math &amp; enum conversion utilities for the GameBridge adapter.
    /// </summary>
    internal static class UnityMathExtensions
    {
        public static Vec3 ToVec3(Vector3 v) => new Vec3(v.x, v.y, v.z);

        public static void GetPlayerTorsoFrame(
            Creature creature,
            out Vec3 torsoCenter,
            out Vec3 playerForward,
            out float torsoHalfHeight)
        {
            Vector3 headPos = Vector3.zero;
            Vector3 fwd = Vector3.forward;
            bool hasHead = false;

            if (Player.local != null && Player.local.head != null && Player.local.head.anchor != null)
            {
                Transform anchor = Player.local.head.anchor;
                headPos = anchor.position;
                fwd = anchor.forward;
                hasHead = true;
            }
            else if (creature != null && creature.centerEyes != null)
            {
                headPos = creature.centerEyes.position;
                fwd = creature.centerEyes.forward;
                hasHead = true;
            }
            else if (creature != null)
            {
                headPos = creature.transform.position + new Vector3(0f, 1.55f, 0f);
                fwd = creature.transform.forward;
                hasHead = true;
            }

            // Fallback horizontal forward if looking straight up/down
            if (fwd.x * fwd.x + fwd.z * fwd.z < 1e-4f && creature != null)
            {
                if (creature.ragdoll != null && creature.ragdoll.rootPart != null)
                {
                    fwd = creature.ragdoll.rootPart.transform.forward;
                }
                else
                {
                    fwd = creature.transform.forward;
                }
            }

            Vector3 hipsPos = hasHead ? (headPos - new Vector3(0f, 0.72f, 0f)) : Vector3.zero;
            if (creature != null && creature.ragdoll != null && creature.ragdoll.rootPart != null)
            {
                hipsPos = creature.ragdoll.rootPart.transform.position;
            }

            float collarY = headPos.y - 0.24f;
            float hipsY = hipsPos.y;
            float halfH = (collarY - hipsY) * 0.5f;
            if (halfH < 0.20f || halfH > 0.48f || float.IsNaN(halfH) || float.IsInfinity(halfH))
            {
                halfH = TcsProjector.DefaultTorsoHalfHeightMeters;
            }

            float centerY = (collarY + hipsY) * 0.5f;
            torsoCenter = new Vec3(hipsPos.x, centerY, hipsPos.z);
            playerForward = new Vec3(fwd.x, 0f, fwd.z);
            torsoHalfHeight = halfH;
        }

        public static BodyPartKind MapBodyPart(RagdollPart part)
        {
            if (part == null) return BodyPartKind.Unknown;

            switch (part.type)
            {
                case RagdollPart.Type.Head: return BodyPartKind.Head;
                case RagdollPart.Type.Neck: return BodyPartKind.Neck;
                case RagdollPart.Type.Torso: return BodyPartKind.Torso;
                case RagdollPart.Type.LeftArm: return BodyPartKind.LeftArm;
                case RagdollPart.Type.RightArm: return BodyPartKind.RightArm;
                case RagdollPart.Type.LeftHand: return BodyPartKind.LeftHand;
                case RagdollPart.Type.RightHand: return BodyPartKind.RightHand;
                case RagdollPart.Type.LeftLeg: return BodyPartKind.LeftLeg;
                case RagdollPart.Type.RightLeg: return BodyPartKind.RightLeg;
                case RagdollPart.Type.LeftFoot: return BodyPartKind.LeftFoot;
                case RagdollPart.Type.RightFoot: return BodyPartKind.RightFoot;
                default: return BodyPartKind.Unknown;
            }
        }

        public static HolsterSlotKind MapHolsterSlot(Holder holder, Creature playerCreature)
        {
            if (holder != null)
            {
                switch (holder.drawSlot)
                {
                    case Holder.DrawSlot.BackLeft: return HolsterSlotKind.BackLeft;
                    case Holder.DrawSlot.BackRight: return HolsterSlotKind.BackRight;
                    case Holder.DrawSlot.HipsLeft: return HolsterSlotKind.HipsLeft;
                    case Holder.DrawSlot.HipsRight: return HolsterSlotKind.HipsRight;
                }

                string hName = holder.name;
                if (!string.IsNullOrEmpty(hName))
                {
                    bool isLeft = hName.IndexOf("Left", System.StringComparison.OrdinalIgnoreCase) >= 0;
                    bool isBack = hName.IndexOf("Back", System.StringComparison.OrdinalIgnoreCase) >= 0
                               || hName.IndexOf("Shoulder", System.StringComparison.OrdinalIgnoreCase) >= 0;
                    if (isBack) return isLeft ? HolsterSlotKind.BackLeft : HolsterSlotKind.BackRight;
                    return isLeft ? HolsterSlotKind.HipsLeft : HolsterSlotKind.HipsRight;
                }

                if (playerCreature != null)
                {
                    GetPlayerTorsoFrame(playerCreature, out Vec3 center, out Vec3 fwd, out float halfH);
                    TcsHitPoint projected = TcsProjector.ProjectHit(
                        ToVec3(holder.transform.position) - center,
                        fwd,
                        BodyPartKind.Torso,
                        halfH);
                    bool left = projected.X < 0f;
                    bool upper = projected.Y >= 0f;
                    if (upper) return left ? HolsterSlotKind.BackLeft : HolsterSlotKind.BackRight;
                    return left ? HolsterSlotKind.HipsLeft : HolsterSlotKind.HipsRight;
                }
            }

            return HolsterSlotKind.HipsRight;
        }
    }
}
