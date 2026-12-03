using System;
using System.Collections.Generic;
using LibreHaptics.BladeAndSorcery.Protocol;
using LibreHaptics.BladeAndSorcery.Spatial;
using LibreHaptics.BladeAndSorcery.Synthesis;
using Xunit;

namespace LibreHaptics.BladeAndSorcery.Tests
{
    internal sealed class RecordingTransport : ILhTransport
    {
        public readonly List<LH_EventPacket[]> Batches = new();

        public LhTransportKind ActiveTransport => LhTransportKind.Udp;
        public string ActiveTransportDescription => "RecordingTransport";
        public long PacketsSent { get; private set; }
        public long SendErrors => 0;

        public bool Send(in LH_EventPacket packet)
        {
            Batches.Add(new[] { packet });
            PacketsSent++;
            return true;
        }

        public bool SendBatch(LH_EventPacket[] packets, int count)
        {
            var copy = new LH_EventPacket[count];
            Array.Copy(packets, copy, count);
            Batches.Add(copy);
            PacketsSent += count;
            return true;
        }

        public void ReconfigureUdp(string host, int port) { }
        public void Dispose() { }

        public LH_EventPacket[] LastBatch => Batches[^1];
        public void Clear() => Batches.Clear();
    }

    public sealed class SynthesizerTests
    {
        private static void AssertAbiV11Valid(LH_EventPacket p)
        {
            Assert.Equal(LH_PayloadType.Parametric, p.payload_type);
            Assert.NotEqual(0u, p.effect_hash);
            bool prefer = (p.flags & LH_Flags.PreferEms) != 0;
            bool suppress = (p.flags & LH_Flags.SuppressEms) != 0;
            Assert.True(prefer ^ suppress, $"Packet 0x{p.effect_hash:X8} must set strictly PreferEms XOR SuppressEms (flags={p.flags})");
            Assert.False((p.flags & LH_Flags.Penetration) != 0);
            Assert.InRange(p.spread_radius, 0.01f, 2.50f);
            Assert.InRange(p.energy, 0.0f, 2.0f);
            Assert.InRange(p.attack_sharpness, 0.0f, 1.0f);
            Assert.InRange(p.base_freq_hz, 5.0f, 500.0f);
            Assert.InRange(p.decay_ms, 1.0f, 2000.0f);
        }

        [Fact]
        public void PlayerDamage_AllArchetypes_AndDeepPierceExit_AndDeath()
        {
            var tx = new RecordingTransport();
            var cfg = new LhModConfig();
            var synth = new BasHapticSynthesizer(tx, cfg);

            // 1. Left-flank Slash -> single packet on pure cylinder, PreferEms | ActiveBraking
            var leftFlank = new TcsHitPoint(-1f, 0.1f, 0f, LH_ZoneHint.Torso, false);
            Assert.True(synth.EmitPlayerDamage(in leftFlank, DamageKind.Slash, 20f, 100f, false, false, 1000));
            Assert.Single(tx.LastBatch);
            var p = tx.LastBatch[0];
            AssertAbiV11Valid(p);
            Assert.Equal(LH_BusID.CriticalImpact, p.bus_id);
            Assert.Equal(EffectTags.PlayerDamage_Slash, p.effect_hash);
            Assert.Equal(-1f, p.entry_pos_x, 4);
            Assert.Equal(0f, p.entry_pos_z, 4);
            Assert.True((p.flags & (LH_Flags.PreferEms | LH_Flags.ActiveBraking)) == (LH_Flags.PreferEms | LH_Flags.ActiveBraking));

            // 2a. Embedded arrow Pierce (deepThroughTorso = false) -> ONLY 1 entry packet, NO exit pulse on back!
            var frontHit = new TcsHitPoint(0.2f, 0.3f, 0.98f, LH_ZoneHint.Torso, false);
            Assert.True(synth.EmitPlayerDamage(in frontHit, DamageKind.Pierce, 16f, 100f, deepThroughTorso: false, false, 900));
            Assert.Single(tx.LastBatch);
            AssertAbiV11Valid(tx.LastBatch[0]);
            Assert.Equal(EffectTags.PlayerDamage_Pierce, tx.LastBatch[0].effect_hash);
            Assert.InRange(tx.LastBatch[0].spread_radius, 0.14f, 0.22f);

            // 2b. Deep through-torso blade/spear skewer -> 2 packets: entry + opposite exit (-ux, y, -uz)
            Assert.True(synth.EmitPlayerDamage(in frontHit, DamageKind.Pierce, 28f, 100f, deepThroughTorso: true, false, 1000));
            Assert.Equal(2, tx.LastBatch.Length);
            AssertAbiV11Valid(tx.LastBatch[0]);
            AssertAbiV11Valid(tx.LastBatch[1]);
            Assert.Equal(EffectTags.PlayerDamage_Pierce, tx.LastBatch[0].effect_hash);
            Assert.InRange(tx.LastBatch[0].spread_radius, 0.14f, 0.22f);
            Assert.Equal(EffectTags.PlayerDamage_PierceExit, tx.LastBatch[1].effect_hash);
            Assert.Equal(-0.2f, tx.LastBatch[1].entry_pos_x, 4);
            Assert.Equal(-0.98f, tx.LastBatch[1].entry_pos_z, 4);
            Assert.True((tx.LastBatch[1].flags & LH_Flags.SuppressEms) != 0);

            // 3. Headshot -> 2 packets (Head + Torso collarbone), Headshot flag set
            var headHit = new TcsHitPoint(0f, 1.35f, 1f, LH_ZoneHint.Head, true);
            Assert.True(synth.EmitPlayerDamage(in headHit, DamageKind.Blunt, 18f, 100f, false, false, 1000));
            Assert.Equal(2, tx.LastBatch.Length);
            Assert.Equal(LH_ZoneHint.Head, tx.LastBatch[0].zone_hint);
            Assert.True((tx.LastBatch[0].flags & LH_Flags.Headshot) != 0);
            Assert.Equal(LH_ZoneHint.Torso, tx.LastBatch[1].zone_hint);
            Assert.True((tx.LastBatch[1].flags & LH_Flags.SuppressEms) != 0);

            // 4. Massive Blunt boss shockwave -> BypassLimiter | SuppressEms
            Assert.True(synth.EmitPlayerDamage(in frontHit, DamageKind.Blunt, 45f, 100f, false, isMassiveShockwave: true, 1200));
            Assert.True((tx.LastBatch[0].flags & (LH_Flags.BypassLimiter | LH_Flags.SuppressEms)) == (LH_Flags.BypassLimiter | LH_Flags.SuppressEms));

            // 5. Lightning (HARD full-body shock: Torso + ArmLeft + ArmRight, BypassLimiter | ActiveBraking | PreferEms, even on small 3 HP mage tick!)
            Assert.True(synth.EmitPlayerDamage(in frontHit, DamageKind.Lightning, 3f, 100f, false, false, 1300));
            Assert.Equal(3, tx.LastBatch.Length);
            Assert.Equal(EffectTags.PlayerDamage_Lightning, tx.LastBatch[0].effect_hash);
            Assert.True((tx.LastBatch[0].flags & (LH_Flags.PreferEms | LH_Flags.BypassLimiter | LH_Flags.ActiveBraking)) == (LH_Flags.PreferEms | LH_Flags.BypassLimiter | LH_Flags.ActiveBraking));
            Assert.True(tx.LastBatch[0].energy >= 1.15f, "Lightning hit must feel viscerally strong even on small ticks");
            Assert.InRange(tx.LastBatch[0].base_freq_hz, 195f, 260f);
            Assert.Equal(LH_ZoneHint.ArmLeft, tx.LastBatch[1].zone_hint);
            Assert.Equal(LH_ZoneHint.ArmRight, tx.LastBatch[2].zone_hint);
            Assert.True((tx.LastBatch[1].flags & LH_Flags.PreferEms) != 0);
            Assert.True((tx.LastBatch[2].flags & LH_Flags.PreferEms) != 0);
            Assert.True(tx.LastBatch[1].energy >= 0.85f && tx.LastBatch[2].energy >= 0.85f);

            // Fire (SuppressEms) and Gravity (SuppressEms, wide spread 1.25..1.80)
            Assert.True(synth.EmitPlayerDamage(in frontHit, DamageKind.Fire, 10f, 100f, false, false, 1300));
            Assert.True((tx.LastBatch[0].flags & LH_Flags.SuppressEms) != 0);

            // Gravity Push (BypassLimiter | SuppressEms, wide spread 1.25..1.80, weighty floor & 280 ms dedup cooldown)
            Assert.True(synth.EmitPlayerDamage(in frontHit, DamageKind.Gravity, 22f, 100f, false, true, 1300));
            Assert.True((tx.LastBatch[0].flags & (LH_Flags.BypassLimiter | LH_Flags.SuppressEms)) == (LH_Flags.BypassLimiter | LH_Flags.SuppressEms));
            Assert.InRange(tx.LastBatch[0].spread_radius, 1.25f, 1.80f);
            Assert.True(tx.LastBatch[0].energy >= 0.95f);
            Assert.False(synth.EmitPlayerDamage(in frontHit, DamageKind.Gravity, 22f, 100f, false, true, 1450)); // Deduped within 280 ms!
            Assert.True(synth.EmitPlayerDamage(in frontHit, DamageKind.Gravity, 22f, 100f, false, true, 1600));

            // 6. PlayerDeath -> omnidirectional (0,0,0), spread 1.40, BypassLimiter | SuppressEms
            Assert.True(synth.EmitPlayerDeath());
            var death = tx.LastBatch[0];
            AssertAbiV11Valid(death);
            Assert.Equal(EffectTags.PlayerDeath, death.effect_hash);
            Assert.Equal(0f, death.entry_pos_x);
            Assert.Equal(0f, death.entry_pos_y);
            Assert.Equal(0f, death.entry_pos_z);
            Assert.Equal(1.40f, death.spread_radius, 3);
            Assert.True((death.flags & (LH_Flags.BypassLimiter | LH_Flags.SuppressEms)) == (LH_Flags.BypassLimiter | LH_Flags.SuppressEms));
        }

        [Fact]
        public void Melee_AntiSpam_VelocityThreshold_TwoHanded_Parry_Shield_Dismember_Unstick_Kick()
        {
            var tx = new RecordingTransport();
            var cfg = new LhModConfig();
            var synth = new BasHapticSynthesizer(tx, cfg);

            // Below min velocity (1.6 m/s) -> ignored
            Assert.False(synth.EmitMeleeHit(HandMask.Right, 1.4f, false, 1000));
            Assert.Empty(tx.Batches);

            // Walking into a static wall holding a sword (3.2 m/s < 4.0 m/s) -> ZERO vibration!
            Assert.False(synth.EmitMeleeHit(HandMask.Right, 3.2f, false, 1000, isStaticWorld: true));
            Assert.Empty(tx.Batches);

            // Deliberate hard swing into static wall (6.0 m/s) -> strictly SuppressEms and ultra-gentle (<= 0.22)
            Assert.True(synth.EmitMeleeHit(HandMask.Right, 6.0f, false, 1000, isStaticWorld: true));
            Assert.True((tx.LastBatch[0].flags & LH_Flags.SuppressEms) != 0);
            Assert.True(tx.LastBatch[0].energy <= 0.22f);

            // Valid right-hand flesh hit (after wall cooldown) -> clearly weaker than incoming sword wound!
            Assert.True(synth.EmitMeleeHit(HandMask.Right, 5.5f, false, 1200));
            Assert.Single(tx.LastBatch);
            Assert.Equal(EffectTags.MeleeHit_Right, tx.LastBatch[0].effect_hash);
            Assert.Equal(LH_ZoneHint.ArmRight, tx.LastBatch[0].zone_hint);
            float outgoingMeleeEnergy = tx.LastBatch[0].energy;

            var frontTorso = new TcsHitPoint(0f, 0.2f, 1f, LH_ZoneHint.Torso, false);
            Assert.True(synth.EmitPlayerDamage(in frontTorso, DamageKind.Slash, 20f, 100f, false, false, 1200));
            float incomingSlashEnergy = tx.LastBatch[0].energy;
            Assert.True(outgoingMeleeEnergy < incomingSlashEnergy * 0.45f,
                $"Outgoing melee ({outgoingMeleeEnergy}) must be clearly gentler than incoming slash ({incomingSlashEnergy})");

            // Anti-spam cooldown: 20ms later on same hand -> blocked; left hand is independent -> allowed!
            Assert.False(synth.EmitMeleeHit(HandMask.Right, 6.0f, false, 1220));
            Assert.True(synth.EmitMeleeHit(HandMask.Left, 5.0f, isMetalOrArmor: true, 1220));
            Assert.Equal(EffectTags.MeleeHitMetal_Left, tx.LastBatch[0].effect_hash);
            Assert.InRange(tx.LastBatch[0].base_freq_hz, 160f, 220f);

            // Two-handed strike after cooldown -> 3-packet single batch (LeftArm + RightArm + Torso)
            Assert.True(synth.EmitMeleeHit(HandMask.Both, 7.0f, false, 1400));
            Assert.Equal(3, tx.LastBatch.Length);
            Assert.Equal(LH_ZoneHint.ArmLeft, tx.LastBatch[0].zone_hint);
            Assert.Equal(LH_ZoneHint.ArmRight, tx.LastBatch[1].zone_hint);
            Assert.Equal(LH_ZoneHint.Torso, tx.LastBatch[2].zone_hint);
            Assert.True((tx.LastBatch[2].flags & LH_Flags.SuppressEms) != 0);

            // Parry, Shield block, Dismember, Unstick, Punch, Kick
            Assert.True(synth.EmitParryOrShieldBlock(HandMask.Right, isShield: false, 5.0f, 1500));
            Assert.Equal(EffectTags.MeleeParry_Right, tx.LastBatch[0].effect_hash);
            Assert.True((tx.LastBatch[0].flags & (LH_Flags.PreferEms | LH_Flags.ActiveBraking)) != 0);

            Assert.True(synth.EmitParryOrShieldBlock(HandMask.Left, isShield: true, 6.0f, 1500));
            Assert.Equal(EffectTags.ShieldBlock_Left, tx.LastBatch[0].effect_hash);

            Assert.True(synth.EmitMeleeDismember(HandMask.Right, 1600));
            Assert.Equal(EffectTags.MeleeDismember_Right, tx.LastBatch[0].effect_hash);

            Assert.True(synth.EmitWeaponUnstick(HandMask.Left, 1600));
            Assert.Equal(EffectTags.WeaponUnstick_Left, tx.LastBatch[0].effect_hash);
            Assert.True((tx.LastBatch[0].flags & LH_Flags.SuppressEms) != 0);

            Assert.True(synth.EmitPunchHit(isLeft: true, 4.0f, 1700));
            Assert.Single(tx.LastBatch);
            Assert.Equal(EffectTags.PunchHit_Left, tx.LastBatch[0].effect_hash);

            Assert.True(synth.EmitKickHit(5.0f, 1700));
            Assert.Equal(EffectTags.KickHit, tx.LastBatch[0].effect_hash);
            Assert.Equal(LH_ZoneHint.Feet, tx.LastBatch[0].zone_hint);
            Assert.True((tx.LastBatch[0].flags & LH_Flags.SuppressEms) != 0);

            foreach (var b in tx.Batches)
                foreach (var pkt in b)
                    AssertAbiV11Valid(pkt);
        }

        [Fact]
        public void Magic_Bow_Holsters_Vitals_And_EmsHintsToggle_WorkAsSpecified()
        {
            var tx = new RecordingTransport();
            var cfg = new LhModConfig();
            var synth = new BasHapticSynthesizer(tx, cfg);

            // Modded spell classification fallback
            Assert.Equal(SpellElement.Fire, BasHapticSynthesizer.ClassifySpellElement("Fire"));
            Assert.Equal(SpellElement.Lightning, BasHapticSynthesizer.ClassifySpellElement("Lightning"));
            Assert.Equal(SpellElement.Gravity, BasHapticSynthesizer.ClassifySpellElement("Gravity"));
            Assert.Equal(SpellElement.Generic, BasHapticSynthesizer.ClassifySpellElement("CustomFrostModSpell"));

            // Spell charge & cast: Lightning separates crisp Anti-Tetanus-safe EMS sparks (>=265ms, 44ms decay)
            // from continuous gentle vibration hum (SuppressEms) so SafetyGuard never triggers 1s lockout!
            Assert.True(synth.TickSpellCharge(true, SpellElement.Lightning, 0.8f, isSpraying: true, 2000));
            Assert.Equal(EffectTags.SpellCharge_Lightning_Left, tx.LastBatch[0].effect_hash);
            Assert.True((tx.LastBatch[0].flags & LH_Flags.PreferEms) != 0);
            Assert.True(tx.LastBatch[0].decay_ms <= 46f, "EMS spark decay must stay short (~44ms) to preserve >200ms rest gap");

            // 100 ms later during spray -> vibration-only hum (SuppressEms), NO back-to-back EMS!
            Assert.True(synth.TickSpellCharge(true, SpellElement.Lightning, 0.8f, isSpraying: true, 2100));
            Assert.True((tx.LastBatch[0].flags & LH_Flags.SuppressEms) != 0);
            Assert.False((tx.LastBatch[0].flags & LH_Flags.PreferEms) != 0);

            // 270 ms after first spark -> next crisp EMS arc fires safely (>220ms muscle relaxation elapsed)
            Assert.True(synth.TickSpellCharge(true, SpellElement.Lightning, 0.8f, isSpraying: true, 2270));
            Assert.True((tx.LastBatch[0].flags & LH_Flags.PreferEms) != 0);

            Assert.True(synth.TickSpellCharge(false, SpellElement.Generic, 0.5f, false, 2000));
            Assert.Equal(EffectTags.SpellCharge_Generic_Right, tx.LastBatch[0].effect_hash);
            Assert.True((tx.LastBatch[0].flags & LH_Flags.SuppressEms) != 0);

            Assert.True(synth.EmitSpellCast(true, SpellElement.Gravity, 0.9f));
            Assert.Equal(2, tx.LastBatch.Length); // Arm + Shoulder wrap
            Assert.Equal(EffectTags.SpellCast_Gravity_Left, tx.LastBatch[0].effect_hash);

            Assert.True(synth.TickSpellMergeCharge(SpellElement.Fire, 0.7f, 2000));
            Assert.Equal(3, tx.LastBatch.Length);
            Assert.Equal(EffectTags.SpellMerge_Charge, tx.LastBatch[0].effect_hash);

            Assert.True(synth.EmitSpellMergeCast(SpellElement.Lightning));
            Assert.Equal(3, tx.LastBatch.Length);
            Assert.Equal(EffectTags.SpellMerge_Cast, tx.LastBatch[0].effect_hash);

            Assert.True(synth.TickTelekinesisHold(true, 15f, 2000));
            Assert.Equal(EffectTags.Telekinesis_Hold_Left, tx.LastBatch[0].effect_hash);
            Assert.True(synth.EmitTelekinesisImpulse(false, isPush: true));
            Assert.Equal(EffectTags.Telekinesis_Push_Right, tx.LastBatch[0].effect_hash);
            Assert.True(synth.TickWeaponImbue(true, SpellElement.Fire, 0.6f, 2000));
            Assert.Equal(EffectTags.WeaponImbue_Left, tx.LastBatch[0].effect_hash);

            // Bow: balanced gentle upper-back + front tension (NOT front-only blast!)
            Assert.True(synth.TickBowDraw(0.6f, 2000));
            Assert.Equal(2, tx.LastBatch.Length);
            Assert.True((tx.LastBatch[0].flags & LH_Flags.SuppressEms) != 0);
            Assert.True(tx.LastBatch[0].entry_pos_z < -0.5f, "Primary bow draw tension should engage upper back");
            Assert.True(tx.LastBatch[1].entry_pos_z > 0.5f, "Secondary bow draw tension balances upper front");
            Assert.True(tx.LastBatch[0].energy <= 0.20f && tx.LastBatch[1].energy <= 0.14f, "Bow draw must stay gentle");
            Assert.True(tx.LastBatch[0].energy > tx.LastBatch[1].energy, "Upper back tension leads front chest");
            Assert.True(synth.EmitBowRelease(bowHandIsLeft: true, 0.85f));
            Assert.Equal(2, tx.LastBatch.Length);
            Assert.True((tx.LastBatch[0].flags & LH_Flags.PreferEms) != 0);

            // Holsters, Grab, Heal, Focus, Land, Water, Drowning
            Assert.True(synth.EmitHolster(HolsterSlotKind.BackLeft, true, 2000));
            Assert.Equal(EffectTags.Holster_BackLeft, tx.LastBatch[0].effect_hash);
            Assert.Equal(-0.55f, tx.LastBatch[0].entry_pos_x, 4);
            Assert.Equal(0.65f, tx.LastBatch[0].entry_pos_y, 4);
            Assert.Equal(-0.90f, tx.LastBatch[0].entry_pos_z, 4);

            Assert.True(synth.EmitGrab(false, 2000));
            Assert.Equal(EffectTags.Grab_Right, tx.LastBatch[0].effect_hash);
            Assert.True(synth.EmitHeal(25f, 2000));
            Assert.Equal(EffectTags.HealPotion, tx.LastBatch[0].effect_hash);
            Assert.True(synth.EmitFocusTransition(true, 2000));
            Assert.Equal(EffectTags.FocusEnter, tx.LastBatch[0].effect_hash);
            Assert.False(synth.EmitLandImpact(3.0f, 2000)); // Below 3.8 m/s threshold -> ignored!
            Assert.True(synth.EmitLandImpact(8.0f, 2000));
            Assert.Equal(2, tx.LastBatch.Length); // Heavy drop: Feet + lower Torso
            Assert.True(synth.EmitWaterSplash(4.0f, 2000));
            Assert.Equal(EffectTags.WaterSplash, tx.LastBatch[0].effect_hash);

            // Heartbeat: silent at 50% HP, single crisp ERM-friendly beat at (-0.30, 0.65, 0.95) with NO overlapping dub!
            Assert.False(synth.TickHeartbeat(50f, 100f, false, 3000));
            Assert.True(synth.TickHeartbeat(15f, 100f, false, 3000));
            Assert.Equal(EffectTags.Heartbeat, tx.LastBatch[0].effect_hash);
            Assert.Equal(-0.30f, tx.LastBatch[0].entry_pos_x, 4);
            Assert.Equal(0.65f, tx.LastBatch[0].entry_pos_y, 4);
            Assert.Equal(0.95f, tx.LastBatch[0].entry_pos_z, 4);
            Assert.False(synth.TickHeartbeat(15f, 100f, false, 3180)); // NO overlapping second pulse 180ms later!
            Assert.True(synth.TickHeartbeat(15f, 100f, false, 3700));  // Clean next beat after ~667ms (90 BPM)

            // EnableEmsHints = false converts PreferEms -> SuppressEms everywhere!
            cfg.EnableEmsHints = false;
            tx.Clear();
            Assert.True(synth.EmitMeleeHit(HandMask.Right, 6.0f, true, 5000));
            Assert.True(synth.EmitTestPulse());
            foreach (var b in tx.Batches)
            {
                foreach (var pkt in b)
                {
                    AssertAbiV11Valid(pkt);
                    Assert.True((pkt.flags & LH_Flags.SuppressEms) != 0);
                    Assert.False((pkt.flags & LH_Flags.PreferEms) != 0);
                }
            }
        }

        [Fact]
        public void CategoryToggles_IntensityScaling_HeartbeatAcceleration_AndUnderwaterDrowning()
        {
            var tx = new RecordingTransport();
            var cfg = new LhModConfig { GlobalIntensity = 0.5f };
            var synth = new BasHapticSynthesizer(tx, cfg);

            var hit = new TcsHitPoint(0f, 0f, 1f, LH_ZoneHint.Torso, false);

            // GlobalIntensity 0.5x vs 1.5x energy scaling
            Assert.True(synth.EmitPlayerDamage(in hit, DamageKind.Slash, 20f, 100f, false, false, 1000));
            float lowEnergy = tx.LastBatch[0].energy;

            cfg.GlobalIntensity = 1.5f;
            Assert.True(synth.EmitPlayerDamage(in hit, DamageKind.Slash, 20f, 100f, false, false, 1200));
            float highEnergy = tx.LastBatch[0].energy;
            Assert.True(highEnergy > lowEnergy * 2.0f);

            // Category gating
            cfg.EnableDamage = false;
            Assert.False(synth.EmitPlayerDamage(in hit, DamageKind.Slash, 20f, 100f, false, false, 1400));
            cfg.EnableMelee = false;
            Assert.False(synth.EmitMeleeHit(HandMask.Right, 5f, false, 1400));
            cfg.EnableMagic = false;
            Assert.False(synth.EmitSpellCast(true, SpellElement.Fire, 0.8f));
            cfg.EnableBow = false;
            Assert.False(synth.EmitBowRelease(true, 0.8f));
            cfg.EnableHolsters = false;
            Assert.False(synth.EmitHolster(HolsterSlotKind.HipsRight, true, 1400));
            cfg.EnableVitalsAndEnv = false;
            Assert.False(synth.EmitWaterSplash(5f, 1400));

            // Re-enable vitals to verify Heartbeat BPM acceleration & Underwater distress
            cfg.EnableVitalsAndEnv = true;
            synth.ResetState();
            tx.Clear();

            // At 28% HP (~71 BPM -> ~845ms period): beat at 1000, silent at 1580
            Assert.True(synth.TickHeartbeat(28f, 100f, false, 1000));
            Assert.False(synth.TickHeartbeat(28f, 100f, false, 1180));
            Assert.False(synth.TickHeartbeat(28f, 100f, false, 1580));

            // At 2% HP (~109 BPM -> ~550ms period): beat fires cleanly at 1580!
            Assert.True(synth.TickHeartbeat(2f, 100f, false, 1580));

            // Underwater: first frame arms timer, pulse fires at +1900ms, accelerates after 15s submerged
            Assert.False(synth.TickUnderwater(true, false, 10000));
            Assert.True(synth.TickUnderwater(true, false, 11900));
            Assert.Equal(EffectTags.DrowningPulse, tx.LastBatch[0].effect_hash);
            Assert.True((tx.LastBatch[0].flags & LH_Flags.SuppressEms) != 0);
            Assert.True(synth.TickUnderwater(true, false, 26000));
            float distressedEnergy = tx.LastBatch[0].energy;
            Assert.True(distressedEnergy > 0.35f);
            Assert.False(synth.TickUnderwater(false, false, 26100));

            // Master Enabled = false blocks normal effects
            cfg.Enabled = false;
            Assert.False(synth.TickUnderwater(true, false, 28000));
        }
    }
}
