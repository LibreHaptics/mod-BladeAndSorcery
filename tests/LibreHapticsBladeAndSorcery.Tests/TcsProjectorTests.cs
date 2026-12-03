using System;
using LibreHaptics.BladeAndSorcery.Protocol;
using LibreHaptics.BladeAndSorcery.Spatial;
using Xunit;

namespace LibreHaptics.BladeAndSorcery.Tests
{
    public sealed class TcsProjectorTests
    {
        [Fact]
        public void TorsoProjection_CardinalAndDiagonal_PureUnitCylinderWithoutZFlattening()
        {
            var fwd = new Vec3(0f, 0f, 1f); // Facing +Z in Unity

            // Front (+Z)
            var front = TcsProjector.ProjectHit(new Vec3(0f, 0f, 2f), fwd, BodyPartKind.Torso);
            Assert.Equal(LH_ZoneHint.Torso, front.ZoneHint);
            Assert.InRange(front.X, -0.01f, 0.01f);
            Assert.InRange(front.Z, 0.99f, 1.01f);

            // Back (-Z)
            var back = TcsProjector.ProjectHit(new Vec3(0f, 0f, -2f), fwd, BodyPartKind.Torso);
            Assert.InRange(back.X, -0.01f, 0.01f);
            Assert.InRange(back.Z, -1.01f, -0.99f);

            // Pure Right flank (+X): MUST stay Z == 0.0 (NO Z-flattening to +/-1.0!)
            var right = TcsProjector.ProjectHit(new Vec3(2f, 0f, 0f), fwd, BodyPartKind.Torso);
            Assert.InRange(right.X, 0.99f, 1.01f);
            Assert.InRange(right.Z, -0.01f, 0.01f);

            // Pure Left flank (-X): MUST stay Z == 0.0 (NO Z-flattening!)
            var left = TcsProjector.ProjectHit(new Vec3(-2f, 0f, 0f), fwd, BodyPartKind.Torso);
            Assert.InRange(left.X, -1.01f, -0.99f);
            Assert.InRange(left.Z, -0.01f, 0.01f);

            // 45-deg Front-Right diagonal: ux = +0.7071, uz = +0.7071, ux^2 + uz^2 == 1
            var diag = TcsProjector.ProjectHit(new Vec3(1f, 0.16f, 1f), fwd, BodyPartKind.Torso, 0.32f);
            Assert.InRange(diag.X, 0.70f, 0.72f);
            Assert.InRange(diag.Z, 0.70f, 0.72f);
            Assert.InRange(diag.X * diag.X + diag.Z * diag.Z, 0.999f, 1.001f);
            Assert.InRange(diag.Y, 0.49f, 0.51f);
        }

        [Fact]
        public void TorsoProjection_RespectsArbitraryPlayerYawAndIgnoresHeadPitch()
        {
            // Player turned 90 deg right -> facing +X in Unity; player's right is -Z, left is +Z
            var facingRightWorld = new Vec3(1f, 0.85f, 0f); // pitched up steeply!

            // Hit from +X (in front of player)
            var front = TcsProjector.ProjectHit(new Vec3(1.5f, 0f, 0f), facingRightWorld, BodyPartKind.Torso);
            Assert.InRange(front.X, -0.01f, 0.01f);
            Assert.InRange(front.Z, 0.99f, 1.01f);

            // Hit from -Z (player's right flank)
            var rightFlank = TcsProjector.ProjectHit(new Vec3(0f, 0f, -1.5f), facingRightWorld, BodyPartKind.Torso);
            Assert.InRange(rightFlank.X, 0.99f, 1.01f);
            Assert.InRange(rightFlank.Z, -0.01f, 0.01f);

            // Hit from +Z (player's left flank)
            var leftFlank = TcsProjector.ProjectHit(new Vec3(0f, 0f, 1.5f), facingRightWorld, BodyPartKind.Torso);
            Assert.InRange(leftFlank.X, -1.01f, -0.99f);
            Assert.InRange(leftFlank.Z, -0.01f, 0.01f);
        }

        [Fact]
        public void AnatomicalAnchors_MatchAbiV11CanonicalCoordinates()
        {
            var fwd = Vec3.Forward;

            var head = TcsProjector.ProjectHit(new Vec3(0f, 0.45f, 0.5f), fwd, BodyPartKind.Head);
            Assert.Equal(LH_ZoneHint.Head, head.ZoneHint);
            Assert.True(head.IsHeadshot);
            Assert.Equal(1.35f, head.Y, 4);

            var neck = TcsProjector.ProjectHit(new Vec3(0f, 0.35f, 0.5f), fwd, BodyPartKind.Neck);
            Assert.Equal(LH_ZoneHint.Head, neck.ZoneHint);
            Assert.True(neck.IsHeadshot);
            Assert.Equal(1.35f, neck.Y, 4);

            var armL = TcsProjector.ProjectHit(Vec3.Zero, fwd, BodyPartKind.LeftArm);
            Assert.Equal(LH_ZoneHint.ArmLeft, armL.ZoneHint);
            Assert.Equal(-1.40f, armL.X, 4);
            Assert.Equal(0.35f, armL.Y, 4);
            Assert.Equal(0.25f, armL.Z, 4);

            var armR = TcsProjector.ProjectHit(Vec3.Zero, fwd, BodyPartKind.RightArm);
            Assert.Equal(LH_ZoneHint.ArmRight, armR.ZoneHint);
            Assert.Equal(1.40f, armR.X, 4);
            Assert.Equal(0.35f, armR.Y, 4);
            Assert.Equal(0.25f, armR.Z, 4);

            var handL = TcsProjector.ProjectHit(Vec3.Zero, fwd, BodyPartKind.LeftHand);
            Assert.Equal(LH_ZoneHint.HandLeft, handL.ZoneHint);
            Assert.Equal(-1.80f, handL.X, 4);
            Assert.Equal(0.20f, handL.Y, 4);
            Assert.Equal(0.50f, handL.Z, 4);

            var handR = TcsProjector.ProjectHit(Vec3.Zero, fwd, BodyPartKind.RightHand);
            Assert.Equal(LH_ZoneHint.HandRight, handR.ZoneHint);
            Assert.Equal(1.80f, handR.X, 4);
            Assert.Equal(0.20f, handR.Y, 4);
            Assert.Equal(0.50f, handR.Z, 4);

            var foot = TcsProjector.ProjectHit(new Vec3(0f, -0.8f, 0.5f), fwd, BodyPartKind.LeftFoot);
            Assert.Equal(LH_ZoneHint.Feet, foot.ZoneHint);
            Assert.Equal(-1.25f, foot.Y, 4);

            var heart = TcsProjector.GetHeartAnchor();
            Assert.Equal(LH_ZoneHint.Torso, heart.ZoneHint);
            Assert.Equal(-0.30f, heart.X, 4);
            Assert.Equal(0.65f, heart.Y, 4);
            Assert.Equal(0.95f, heart.Z, 4);
        }

        [Fact]
        public void HolsterAnchors_MatchExactVestCoordinates()
        {
            var bl = TcsProjector.GetHolsterAnchor(HolsterSlotKind.BackLeft);
            Assert.Equal(-0.55f, bl.X, 4);
            Assert.Equal(0.65f, bl.Y, 4);
            Assert.Equal(-0.90f, bl.Z, 4);

            var br = TcsProjector.GetHolsterAnchor(HolsterSlotKind.BackRight);
            Assert.Equal(0.55f, br.X, 4);
            Assert.Equal(0.65f, br.Y, 4);
            Assert.Equal(-0.90f, br.Z, 4);

            var hl = TcsProjector.GetHolsterAnchor(HolsterSlotKind.HipsLeft);
            Assert.Equal(-0.75f, hl.X, 4);
            Assert.Equal(-0.70f, hl.Y, 4);
            Assert.Equal(0.35f, hl.Z, 4);

            var hr = TcsProjector.GetHolsterAnchor(HolsterSlotKind.HipsRight);
            Assert.Equal(0.75f, hr.X, 4);
            Assert.Equal(-0.70f, hr.Y, 4);
            Assert.Equal(0.35f, hr.Z, 4);
        }

        [Fact]
        public void OppositeTorsoExit_And_NaNInputs_AreSafeAndAccurate()
        {
            var entry = new TcsHitPoint(0.6f, 0.25f, 0.8f, LH_ZoneHint.Torso, false);
            var exit = TcsProjector.ProjectOppositeTorsoExit(in entry);
            Assert.Equal(-0.6f, exit.X, 4);
            Assert.Equal(0.25f, exit.Y, 4);
            Assert.Equal(-0.8f, exit.Z, 4);

            var nan = TcsProjector.ProjectHit(
                new Vec3(float.NaN, float.PositiveInfinity, float.NegativeInfinity),
                new Vec3(float.NaN, 0f, float.NaN),
                BodyPartKind.Unknown);
            Assert.True(!float.IsNaN(nan.X) && !float.IsInfinity(nan.X));
            Assert.True(!float.IsNaN(nan.Y) && !float.IsInfinity(nan.Y));
            Assert.True(!float.IsNaN(nan.Z) && !float.IsInfinity(nan.Z));
            Assert.Equal(LH_ZoneHint.Torso, nan.ZoneHint);
        }

        [Fact]
        public void SlashTangentProjection_And_TorsoPathStepping_PreserveDirectionAndUnitCylinder()
        {
            var fwd = Vec3.Forward;

            // 1. Front chest horizontal left-to-right slash (+X velocity)
            var frontCenter = new TcsHitPoint(0f, 0.10f, 1f, LH_ZoneHint.Torso, false);
            TcsProjector.ProjectSlashTangent(in frontCenter, new Vec3(5f, 0f, 0f), fwd, out float az, out float dy);
            Assert.InRange(az, 0.99f, 1.01f);
            Assert.InRange(dy, -0.01f, 0.01f);

            var start = TcsProjector.StepTorsoAlongSlash(in frontCenter, az, dy, -0.72f);
            var end = TcsProjector.StepTorsoAlongSlash(in frontCenter, az, dy, +0.72f);
            Assert.True(start.X < -0.60f && end.X > 0.60f, "Left-to-right front slash must sweep from left to right chest");
            Assert.InRange(start.X * start.X + start.Z * start.Z, 0.999f, 1.001f);
            Assert.InRange(end.X * end.X + end.Z * end.Z, 0.999f, 1.001f);

            // 2. Diagonal top-right to bottom-left slash (-X, -Y velocity)
            TcsProjector.ProjectSlashTangent(in frontCenter, new Vec3(-4f, -4f, 0f), fwd, out az, out dy);
            Assert.True(az < -0.65f && dy < -0.65f);
            var diagStart = TcsProjector.StepTorsoAlongSlash(in frontCenter, az, dy, -0.72f);
            var diagEnd = TcsProjector.StepTorsoAlongSlash(in frontCenter, az, dy, +0.72f);
            Assert.True(diagStart.X > 0.40f && diagStart.Y > 0.45f, "Diagonal slash starts upper-right");
            Assert.True(diagEnd.X < -0.40f && diagEnd.Y < -0.25f, "Diagonal slash ends lower-left");

            // 3. Back left-to-right slash (+X velocity on back Z = -1)
            var backCenter = new TcsHitPoint(0f, 0f, -1f, LH_ZoneHint.Torso, false);
            TcsProjector.ProjectSlashTangent(in backCenter, new Vec3(5f, 0f, 0f), fwd, out az, out dy);
            var backStart = TcsProjector.StepTorsoAlongSlash(in backCenter, az, dy, -0.72f);
            var backEnd = TcsProjector.StepTorsoAlongSlash(in backCenter, az, dy, +0.72f);
            Assert.True(backStart.X < -0.60f && backStart.Z < -0.60f);
            Assert.True(backEnd.X > 0.60f && backEnd.Z < -0.60f);

            // 4. High vertical edge hit still spans 4 distinct rows without piling up on TorsoMaxY
            var highHit = new TcsHitPoint(0f, 0.78f, 1f, LH_ZoneHint.Torso, false);
            var v0 = TcsProjector.StepTorsoAlongSlash(in highHit, 0f, -1f, -0.72f);
            var v1 = TcsProjector.StepTorsoAlongSlash(in highHit, 0f, -1f, -0.24f);
            var v3 = TcsProjector.StepTorsoAlongSlash(in highHit, 0f, -1f, +0.72f);
            Assert.True(v0.Y > v1.Y + 0.35f && v1.Y > v3.Y + 0.70f, "Vertical slash must span distinct rows even near collar");
        }
    }
}
