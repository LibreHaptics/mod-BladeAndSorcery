using System;
using LibreHaptics.BladeAndSorcery.Protocol;
using LibreHaptics.BladeAndSorcery.Spatial;

namespace LibreHaptics.BladeAndSorcery.Synthesis
{
    /// <summary>
    /// Normalized damage archetype for Blade &amp; Sorcery player damage synthesis.
    /// </summary>
    public enum DamageKind
    {
        Slash = 0,
        Pierce = 1,
        Blunt = 2,
        Lightning = 3,
        Fire = 4,
        Gravity = 5
    }

    /// <summary>
    /// Normalized magic element classification (safe fallback to Generic for modded spells).
    /// </summary>
    public enum SpellElement
    {
        Generic = 0,
        Fire = 1,
        Lightning = 2,
        Gravity = 3
    }

    /// <summary>
    /// Hand grip mask for melee, parry, shield block, dismemberment, and unstick events.
    /// </summary>
    public enum HandMask
    {
        None = 0,
        Left = 1,
        Right = 2,
        Both = 3
    }

    /// <summary>
    /// Melee weapon mass/reach class used to shape hit spread, decay, and frequency.
    /// </summary>
    public enum MeleeWeaponClass
    {
        Medium = 0,
        Light = 1,
        Heavy = 2
    }

    /// <summary>
    /// AAA procedural haptic synthesizer for Blade &amp; Sorcery (ABI v1.1 + LHFX v1.1).
    /// 100% pure C# with zero Unity/ThunderRoad dependencies, zero hot-path heap allocations,
    /// deterministic monotonic rate-limiters, and strict ABI v1.1 EMS modality discipline.
    /// </summary>
    public sealed class BasHapticSynthesizer
    {
        // Anti-spam physics thresholds & cooldowns (milliseconds)
        public const float MinMeleeImpactSpeed = 1.6f;
        public const float MinWallImpactSpeed = 4.0f;
        public const float HeavyMeleeEmsSpeed = 6.8f;
        public const float HeavyMetalMeleeEmsSpeed = 5.2f;
        public const float MinPunchImpactSpeed = 1.8f;
        public const float HeavyPunchEmsSpeed = 6.0f;
        public const float MinKickImpactSpeed = 1.8f;
        public const float MinLandingSpeed = 3.8f;
        public const float HeavyLandingSpeed = 7.2f;

        // 4-step torso slash trajectory timing (> 35 ms TrueGear BLE Flow Control window so Peak-Hold never merges steps)
        public const int SlashPathStepCount = 4;
        public const long SlashStepIntervalMs = 50L;
        public const float SlashPathHalfSpan = 0.72f;

        private const long MeleeCooldownMs = 65L;
        private const long WallTapCooldownMs = 140L;
        private const long ParryCooldownMs = 70L;
        private const long DamageCooldownMs = 45L;
        private const long SlashDamageCooldownMs = 150L;
        private const long LightningDamageCooldownMs = 90L;
        private const long GravityDamageCooldownMs = 280L;
        private const long DismemberCooldownMs = 110L;
        private const long UnstickCooldownMs = 95L;
        private const long KickCooldownMs = 130L;
        private const long GrabCooldownMs = 75L;
        private const long HolsterCooldownMs = 80L;
        private const long HealCooldownMs = 220L;
        private const long FocusCooldownMs = 120L;
        private const long LandCooldownMs = 240L;
        private const long WaterSplashCooldownMs = 350L;

        private const long BowDrawPulseIntervalMs = 180L;
        private const long SpellChargeIntervalMs = 135L;
        private const long SpellSprayVibroIntervalMs = 85L;
        // Anti-Tetanus safe EMS spark cadence: 44 ms decay + >= 220 ms rest (> 200 ms SafetyGuard reset threshold)
        private const long LightningEmsSparkChargeIntervalMs = 275L;
        private const long LightningEmsSparkSprayIntervalMs = 265L;
        private const float LightningEmsSparkDecayMs = 44.0f;
        private const long SpellMergeChargeIntervalMs = 130L;
        private const long TelekinesisHoldIntervalMs = 170L;
        private const long WeaponImbueIntervalMs = 150L;
        private const long SustainedIdleTimeoutMs = 420L;

        private enum SustainedSlot
        {
            BowDraw = 0,
            SpellChargeLeft = 1,
            SpellChargeRight = 2,
            SpellMergeCharge = 3,
            TkHoldLeft = 4,
            TkHoldRight = 5,
            ImbueLeft = 6,
            ImbueRight = 7,
            DrowningPulse = 8,
            Count = 9
        }

        private struct SlashPathSlot
        {
            public bool Active;
            public TcsHitPoint Center;
            public float DirAzimuth;
            public float DirY;
            public float BaseEnergy;
            public float BaseFreq;
            public float Sharpness;
            public bool BypassLimiter;
            public int NextStep;
            public long NextStepMs;
        }

        private readonly ILhTransport _transport;
        private readonly LhModConfig _config;
        private readonly LH_EventPacket[] _batch = new LH_EventPacket[LH_IpcConstants.MaxBatchPackets];
        private readonly SlashPathSlot[] _slashPaths = new SlashPathSlot[2];
        private int _slashPathWriteCursor;

        // Monotonic cooldown timestamps
        private readonly long[] _lastDamageByKindMs = new long[6];
        private long _lastMeleeLeftMs = -1000L;
        private long _lastMeleeRightMs = -1000L;
        private long _lastParryLeftMs = -1000L;
        private long _lastParryRightMs = -1000L;
        private long _lastDismemberMs = -1000L;
        private long _lastUnstickLeftMs = -1000L;
        private long _lastUnstickRightMs = -1000L;
        private long _lastKickMs = -1000L;
        private long _lastGrabLeftMs = -1000L;
        private long _lastGrabRightMs = -1000L;
        private readonly long[] _lastHolsterSlotMs = new long[4];
        private long _lastHealMs = -1000L;
        private long _lastFocusMs = -1000L;
        private long _lastLandMs = -1000L;
        private long _lastWaterSplashMs = -1000L;

        // Continuous-loop timers
        private long _lastBowDrawMs = -1000L;
        private long _lastSpellChargeLeftMs = -1000L;
        private long _lastSpellChargeRightMs = -1000L;
        private long _lastLightningEmsLeftMs = -1000L;
        private long _lastLightningEmsRightMs = -1000L;
        private long _lastSpellMergeChargeMs = -1000L;
        private long _lastSpellMergeEmsMs = -1000L;
        private long _lastTkHoldLeftMs = -1000L;
        private long _lastTkHoldRightMs = -1000L;
        private long _lastImbueLeftMs = -1000L;
        private long _lastImbueRightMs = -1000L;
        private long _lastImbueEmsLeftMs = -1000L;
        private long _lastImbueEmsRightMs = -1000L;

        // Simplified single-beat ERM heartbeat state (no overlapping lub-dub smear)
        private long _lastHeartbeatMs = -10000L;

        // Underwater drowning state
        private bool _wasUnderwater;
        private long _underwaterStartMs;
        private long _lastDrowningPulseMs = -10000L;

        // Wave 6 sustained loop tracking (zero heap allocations)
        private uint _activeSustainedMask;
        private readonly long[] _sustainedLastTickMs = new long[(int)SustainedSlot.Count];
        private readonly uint[] _sustainedActiveHash = new uint[(int)SustainedSlot.Count];

        public BasHapticSynthesizer(ILhTransport transport, LhModConfig config)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            _config = config ?? throw new ArgumentNullException(nameof(config));
            ResetState();
        }

        public void ResetState()
        {
            StopAllSustained();

            for (int i = 0; i < _lastDamageByKindMs.Length; i++) _lastDamageByKindMs[i] = -10000L;
            for (int i = 0; i < _lastHolsterSlotMs.Length; i++) _lastHolsterSlotMs[i] = -10000L;

            _lastMeleeLeftMs = -10000L;
            _lastMeleeRightMs = -10000L;
            _lastParryLeftMs = -10000L;
            _lastParryRightMs = -10000L;
            _lastDismemberMs = -10000L;
            _lastUnstickLeftMs = -10000L;
            _lastUnstickRightMs = -10000L;
            _lastKickMs = -10000L;
            _lastGrabLeftMs = -10000L;
            _lastGrabRightMs = -10000L;
            _lastHealMs = -10000L;
            _lastFocusMs = -10000L;
            _lastLandMs = -10000L;
            _lastWaterSplashMs = -10000L;

            _lastBowDrawMs = -10000L;
            _lastSpellChargeLeftMs = -10000L;
            _lastSpellChargeRightMs = -10000L;
            _lastLightningEmsLeftMs = -10000L;
            _lastLightningEmsRightMs = -10000L;
            _lastSpellMergeChargeMs = -10000L;
            _lastSpellMergeEmsMs = -10000L;
            _lastTkHoldLeftMs = -10000L;
            _lastTkHoldRightMs = -10000L;
            _lastImbueLeftMs = -10000L;
            _lastImbueRightMs = -10000L;
            _lastImbueEmsLeftMs = -10000L;
            _lastImbueEmsRightMs = -10000L;

            _lastHeartbeatMs = -10000L;
            _wasUnderwater = false;
            _underwaterStartMs = 0L;
            _lastDrowningPulseMs = -10000L;

            _activeSustainedMask = 0u;
            for (int i = 0; i < _sustainedLastTickMs.Length; i++)
            {
                _sustainedLastTickMs[i] = 0L;
                _sustainedActiveHash[i] = 0u;
            }

            for (int i = 0; i < _slashPaths.Length; i++) _slashPaths[i].Active = false;
            _slashPathWriteCursor = 0;
        }

        private void MarkSustainedActive(SustainedSlot slot, uint hash, long nowMs)
        {
            int idx = (int)slot;
            uint bit = 1u << idx;
            uint prevHash = _sustainedActiveHash[idx];
            if ((_activeSustainedMask & bit) != 0u && prevHash != 0u && prevHash != hash)
            {
                _transport.SendStopByHash(prevHash);
            }
            _activeSustainedMask |= bit;
            _sustainedActiveHash[idx] = hash;
            _sustainedLastTickMs[idx] = nowMs;
        }

        private bool StopSustainedSlot(SustainedSlot slot)
        {
            int idx = (int)slot;
            uint bit = 1u << idx;
            if ((_activeSustainedMask & bit) == 0u)
            {
                return false;
            }
            uint hash = _sustainedActiveHash[idx];
            _activeSustainedMask &= ~bit;
            _sustainedActiveHash[idx] = 0u;
            _sustainedLastTickMs[idx] = 0L;
            return hash != 0u && _transport.SendStopByHash(hash);
        }

        public void StopBowDraw() => StopSustainedSlot(SustainedSlot.BowDraw);
        public void StopSpellCharge(bool isLeft) => StopSustainedSlot(isLeft ? SustainedSlot.SpellChargeLeft : SustainedSlot.SpellChargeRight);
        public void StopSpellMergeCharge() => StopSustainedSlot(SustainedSlot.SpellMergeCharge);
        public void StopTelekinesisHold(bool isLeft) => StopSustainedSlot(isLeft ? SustainedSlot.TkHoldLeft : SustainedSlot.TkHoldRight);
        public void StopWeaponImbue(bool isLeft) => StopSustainedSlot(isLeft ? SustainedSlot.ImbueLeft : SustainedSlot.ImbueRight);

        public int StopAllSustained()
        {
            if (_activeSustainedMask == 0u) return 0;
            int stopped = 0;
            for (int i = 0; i < (int)SustainedSlot.Count; i++)
            {
                if (StopSustainedSlot((SustainedSlot)i)) stopped++;
            }
            return stopped;
        }

        public int TickSustainedExpiry(long nowMs)
        {
            if (_activeSustainedMask == 0u) return 0;
            int stopped = 0;
            // Slots 0..7 are continuous frame-ticked loops; DrowningPulse (8) runs at 950..1800ms and stops explicitly on water exit.
            for (int i = 0; i <= (int)SustainedSlot.ImbueRight; i++)
            {
                uint bit = 1u << i;
                if ((_activeSustainedMask & bit) != 0u && nowMs - _sustainedLastTickMs[i] >= SustainedIdleTimeoutMs)
                {
                    if (StopSustainedSlot((SustainedSlot)i)) stopped++;
                }
            }
            return stopped;
        }

        /// <summary>
        /// Advances active multi-step torso slash trajectories without heap allocations.
        /// Call once per frame from ScriptUpdate() with the current monotonic timestamp.
        /// </summary>
        public int TickPendingPaths(long nowMs)
        {
            if (!_config.Enabled || !_config.EnableDamage)
            {
                for (int i = 0; i < _slashPaths.Length; i++) _slashPaths[i].Active = false;
                return 0;
            }

            int emitted = 0;
            for (int i = 0; i < _slashPaths.Length; i++)
            {
                if (!_slashPaths[i].Active) continue;
                if (nowMs < _slashPaths[i].NextStepMs) continue;

                int stepIdx = _slashPaths[i].NextStep;
                if (stepIdx >= SlashPathStepCount)
                {
                    _slashPaths[i].Active = false;
                    continue;
                }

                EmitSlashPathStep(in _slashPaths[i], stepIdx);
                emitted++;

                _slashPaths[i].NextStep = stepIdx + 1;
                if (_slashPaths[i].NextStep >= SlashPathStepCount)
                {
                    _slashPaths[i].Active = false;
                }
                else
                {
                    _slashPaths[i].NextStepMs = nowMs + SlashStepIntervalMs;
                }
            }

            return emitted;
        }

        private bool EmitSlashPathStep(in SlashPathSlot slot, int stepIndex)
        {
            // Map step 0..3 evenly across [-SlashPathHalfSpan .. +SlashPathHalfSpan]
            float frac = SlashPathStepCount > 1
                ? ((float)stepIndex / (SlashPathStepCount - 1)) * 2.0f - 1.0f
                : 0.0f;
            float offset = frac * SlashPathHalfSpan;
            TcsHitPoint pt = TcsProjector.StepTorsoAlongSlash(
                in slot.Center,
                slot.DirAzimuth,
                slot.DirY,
                offset,
                SlashPathHalfSpan);

            // Slight entry/exit taper (0.90x ends, 1.00x middle) emphasizes blade sweep across torso
            float stepGain = (stepIndex == 0 || stepIndex == SlashPathStepCount - 1) ? 0.90f : 1.00f;
            float stepFreq = Clamp(slot.BaseFreq - stepIndex * 8f, 95f, 200f);

            _batch[0] = LH_EventPacket.CreateParametric(
                LH_BusID.CriticalImpact,
                LH_ZoneHint.Torso,
                LH_Flags.ActiveBraking | LH_Flags.SuppressEms | (slot.BypassLimiter ? LH_Flags.BypassLimiter : LH_Flags.None),
                pt.X,
                pt.Y,
                pt.Z,
                0.34f,
                ScaleEnergy(slot.BaseEnergy * stepGain),
                slot.Sharpness,
                stepFreq,
                -30f,
                85.0f,
                LH_WaveShape.Impulse,
                EffectTags.PlayerDamage_Slash);

            return _transport.SendBatch(_batch, 1);
        }

        // ====================================================================
        // 1. ANATOMICAL 3D PLAYER DAMAGE & DEATH (CriticalImpact)
        // ====================================================================

        public bool EmitPlayerDamage(
            in TcsHitPoint hit,
            DamageKind kind,
            float damageAmount,
            float maxHealth,
            bool deepThroughTorso,
            bool isMassiveShockwave,
            long nowMs,
            bool isArrowOrBolt = false,
            float slashDirAzimuth = 0f,
            float slashDirY = 0f,
            bool hasSlashDirection = false)
        {
            if (!_config.Enabled || !_config.EnableDamage) return false;
            if (damageAmount <= 0.01f) return false;

            int kindIdx = (int)kind;
            if (kindIdx < 0 || kindIdx >= _lastDamageByKindMs.Length) kindIdx = 0;
            long dmgCooldown = kind == DamageKind.Lightning
                ? LightningDamageCooldownMs
                : (kind == DamageKind.Gravity
                    ? GravityDamageCooldownMs
                    : (kind == DamageKind.Slash && hit.ZoneHint == LH_ZoneHint.Torso ? SlashDamageCooldownMs : DamageCooldownMs));
            if (nowMs - _lastDamageByKindMs[kindIdx] < dmgCooldown)
            {
                return false;
            }
            _lastDamageByKindMs[kindIdx] = nowMs;

            float safeMaxHp = maxHealth > 1f ? maxHealth : 100f;
            float dmgNorm = Clamp(damageAmount / (safeMaxHp * 0.45f), 0.0f, 1.0f);
            bool hitArmOrHand = IsArmOrHandZone(hit.ZoneHint);
            bool heavyHit = isMassiveShockwave || deepThroughTorso || hit.IsHeadshot || damageAmount >= 30f;
            LH_Flags bypassFlag = heavyHit ? LH_Flags.BypassLimiter : LH_Flags.None;
            LH_Flags lightningBypass = (heavyHit || damageAmount >= 25f) ? LH_Flags.BypassLimiter : LH_Flags.None;

            // True 4-step moving sword slash path across Torso (SuppressEms — no unwanted arm EMS shock!)
            if (kind == DamageKind.Slash && hit.ZoneHint == LH_ZoneHint.Torso)
            {
                float dirAz = slashDirAzimuth;
                float dirY = slashDirY;
                if (!hasSlashDirection || (dirAz * dirAz + dirY * dirY) < 0.01f)
                {
                    dirAz = hit.X >= 0f ? -0.78f : 0.78f;
                    dirY = -0.625f;
                }

                int slotIdx = FindSlashSlot();
                _slashPaths[slotIdx] = new SlashPathSlot
                {
                    Active = true,
                    Center = hit,
                    DirAzimuth = dirAz,
                    DirY = dirY,
                    BaseEnergy = Lerp(0.40f, 1.28f, dmgNorm),
                    BaseFreq = Lerp(135f, 178f, dmgNorm),
                    Sharpness = Lerp(0.86f, 0.96f, dmgNorm),
                    BypassLimiter = heavyHit,
                    NextStep = 1,
                    NextStepMs = nowMs + SlashStepIntervalMs
                };

                return EmitSlashPathStep(in _slashPaths[slotIdx], 0);
            }

            LH_Flags baseFlags;
            float spread;
            float energy;
            float sharpness;
            float baseFreq;
            float freqGlide;
            float decayMs;
            LH_WaveShape wave;
            uint hash;

            switch (kind)
            {
                case DamageKind.Slash:
                    // Non-torso Slash (Arm/Hand/Head/Feet): PreferEms ONLY when actually struck on arm/hand
                    baseFlags = hitArmOrHand
                        ? ResolveEms(LH_Flags.ActiveBraking | LH_Flags.PreferEms | bypassFlag)
                        : (LH_Flags.ActiveBraking | LH_Flags.SuppressEms | bypassFlag);
                    spread = Lerp(0.32f, 0.46f, dmgNorm);
                    energy = Lerp(0.38f, 1.28f, dmgNorm);
                    sharpness = Lerp(0.86f, 0.96f, dmgNorm);
                    baseFreq = Lerp(130f, 172f, dmgNorm);
                    freqGlide = -35f;
                    decayMs = Lerp(95f, 145f, dmgNorm);
                    wave = LH_WaveShape.Impulse;
                    hash = EffectTags.PlayerDamage_Slash;
                    break;

                case DamageKind.Pierce:
                    baseFlags = hitArmOrHand
                        ? ResolveEms(LH_Flags.ActiveBraking | LH_Flags.PreferEms | bypassFlag)
                        : (LH_Flags.ActiveBraking | LH_Flags.SuppressEms | bypassFlag);
                    if (isArrowOrBolt)
                    {
                        float arrowNorm = Clamp(damageAmount / 24f, 0.15f, 1.0f);
                        spread = Lerp(0.36f, 0.50f, arrowNorm);
                        energy = Lerp(0.45f, 1.25f, arrowNorm);
                        sharpness = 0.94f;
                        baseFreq = Lerp(105f, 145f, arrowNorm);
                        freqGlide = -42f;
                        decayMs = Lerp(110f, 165f, arrowNorm);
                    }
                    else
                    {
                        spread = Lerp(0.32f, 0.46f, dmgNorm);
                        energy = Lerp(0.40f, 1.32f, dmgNorm);
                        sharpness = Lerp(0.88f, 0.98f, dmgNorm);
                        baseFreq = Lerp(125f, 175f, dmgNorm);
                        freqGlide = -45f;
                        decayMs = Lerp(105f, 155f, dmgNorm);
                    }
                    wave = LH_WaveShape.Impulse;
                    hash = EffectTags.PlayerDamage_Pierce;
                    break;

                case DamageKind.Blunt:
                    if (isMassiveShockwave || damageAmount >= 30f)
                    {
                        baseFlags = LH_Flags.BypassLimiter | LH_Flags.SuppressEms;
                        spread = Lerp(0.65f, 0.85f, dmgNorm);
                        energy = Lerp(0.95f, 1.35f, dmgNorm);
                        sharpness = 0.68f;
                        baseFreq = Lerp(42f, 58f, dmgNorm);
                        freqGlide = -18f;
                        decayMs = Lerp(165f, 250f, dmgNorm);
                        wave = LH_WaveShape.Noise;
                    }
                    else
                    {
                        baseFlags = hitArmOrHand
                            ? ResolveEms(LH_Flags.ActiveBraking | LH_Flags.PreferEms | bypassFlag)
                            : (LH_Flags.ActiveBraking | LH_Flags.SuppressEms | bypassFlag);
                        spread = Lerp(0.48f, 0.72f, dmgNorm);
                        energy = Lerp(0.38f, 0.88f, dmgNorm);
                        sharpness = 0.74f;
                        baseFreq = Lerp(48f, 75f, dmgNorm);
                        freqGlide = -20f;
                        decayMs = Lerp(120f, 195f, dmgNorm);
                        wave = LH_WaveShape.Triangle;
                    }
                    hash = EffectTags.PlayerDamage_Blunt;
                    break;

                case DamageKind.Lightning:
                {
                    float shockNorm = Clamp(damageAmount / 24f, 0.15f, 1.0f);
                    baseFlags = hitArmOrHand
                        ? ResolveEms(LH_Flags.ActiveBraking | LH_Flags.PreferEms | lightningBypass)
                        : (LH_Flags.ActiveBraking | LH_Flags.SuppressEms | lightningBypass);
                    spread = Lerp(0.55f, 0.95f, shockNorm);
                    energy = Lerp(0.52f, 1.30f, shockNorm);
                    sharpness = 0.96f;
                    baseFreq = Lerp(195f, 255f, shockNorm);
                    freqGlide = 40f;
                    decayMs = Lerp(115f, 190f, shockNorm);
                    wave = LH_WaveShape.Square;
                    hash = EffectTags.PlayerDamage_Lightning;
                    break;
                }

                case DamageKind.Fire:
                    baseFlags = LH_Flags.SuppressEms | bypassFlag;
                    spread = Lerp(0.50f, 0.85f, dmgNorm);
                    energy = Lerp(0.38f, 1.05f, dmgNorm);
                    sharpness = 0.32f;
                    baseFreq = Lerp(58f, 92f, dmgNorm);
                    freqGlide = 14f;
                    decayMs = Lerp(130f, 220f, dmgNorm);
                    wave = LH_WaveShape.Noise;
                    hash = EffectTags.PlayerDamage_Fire;
                    break;

                case DamageKind.Gravity:
                default:
                {
                    // Soft, wide enveloping push wave from the attack direction (gentle vibration, large spread)
                    float gravNorm = Clamp(damageAmount / 25f, 0.35f, 1.0f);
                    baseFlags = LH_Flags.SuppressEms;
                    spread = Lerp(1.40f, 1.95f, gravNorm);
                    energy = Lerp(0.28f, 0.52f, gravNorm);
                    sharpness = 0.25f;
                    baseFreq = Lerp(32f, 48f, gravNorm);
                    freqGlide = -12f;
                    decayMs = Lerp(210f, 300f, gravNorm);
                    wave = LH_WaveShape.Sine;
                    hash = EffectTags.PlayerDamage_Gravity;
                    break;
                }
            }

            if (hit.IsHeadshot || hit.ZoneHint == LH_ZoneHint.Head)
            {
                baseFlags |= LH_Flags.Headshot;
            }

            // Deep through-torso piercing: emit genuine ABI v1.1 C.2 Trajectory (strictly zeroed 0x38..0x3F)
            if (kind == DamageKind.Pierce && deepThroughTorso && hit.ZoneHint == LH_ZoneHint.Torso)
            {
                TcsHitPoint exit = TcsProjector.ProjectOppositeTorsoExit(in hit);
                _batch[0] = LH_EventPacket.CreatePenetration(
                    hit.X,
                    hit.Y,
                    hit.Z,
                    exit.X - hit.X,
                    0.0f,
                    exit.Z - hit.Z,
                    penetrationDepth: 0.90f,
                    exitEnergy: Clamp(ScaleEnergy(energy * 0.82f), 0.35f, 1.35f),
                    spreadRadius: 0.36f,
                    bus: LH_BusID.CriticalImpact,
                    zone: LH_ZoneHint.Torso,
                    flags: LH_Flags.ActiveBraking | LH_Flags.SuppressEms | bypassFlag);
                return _transport.SendBatch(_batch, 1);
            }

            int count = 0;
            _batch[count++] = LH_EventPacket.CreateParametric(
                LH_BusID.CriticalImpact,
                hit.ZoneHint,
                baseFlags,
                hit.X,
                hit.Y,
                hit.Z,
                spread,
                ScaleEnergy(energy),
                sharpness,
                baseFreq,
                freqGlide,
                decayMs,
                wave,
                hash);

            // For headshots, include a subtle upper-chest collar cue on Torso (same hash for unified .lhfx override)
            // so vest-only players without head hardware feel the strike clearly.
            if (hit.ZoneHint == LH_ZoneHint.Head)
            {
                _batch[count++] = LH_EventPacket.CreateParametric(
                    LH_BusID.CriticalImpact,
                    LH_ZoneHint.Torso,
                    LH_Flags.SuppressEms,
                    hit.X * 0.45f,
                    0.78f,
                    hit.Z * 0.85f,
                    0.38f,
                    ScaleEnergy(energy * 0.48f),
                    0.70f,
                    Clamp(baseFreq * 0.75f, 45f, 140f),
                    -18f,
                    Math.Max(75f, decayMs * 0.85f),
                    LH_WaveShape.Triangle,
                    hash);
            }

            // Full-body electric jolt: when hit by Lightning on Torso/Head, add synchronized dual-arm EMS spasm
            // (arms only keep PreferEms; torso/head remain SuppressEms).
            if (kind == DamageKind.Lightning && (hit.ZoneHint == LH_ZoneHint.Torso || hit.ZoneHint == LH_ZoneHint.Head))
            {
                float armShockEnergy = Clamp(energy * 0.78f, 0.42f, 1.25f);
                float armShockDecay = Clamp(decayMs * 0.75f, 85f, 150f);
                LH_Flags armShockFlags = ResolveEms(LH_Flags.ActiveBraking | LH_Flags.PreferEms | lightningBypass);

                TcsHitPoint leftArm = TcsProjector.GetArmAnchor(isLeft: true);
                TcsHitPoint rightArm = TcsProjector.GetArmAnchor(isLeft: false);

                _batch[count++] = LH_EventPacket.CreateParametric(
                    LH_BusID.CriticalImpact,
                    leftArm.ZoneHint,
                    armShockFlags,
                    leftArm.X, leftArm.Y, leftArm.Z,
                    0.35f,
                    ScaleEnergy(armShockEnergy),
                    0.96f,
                    baseFreq,
                    35f,
                    armShockDecay,
                    LH_WaveShape.Square,
                    hash);

                _batch[count++] = LH_EventPacket.CreateParametric(
                    LH_BusID.CriticalImpact,
                    rightArm.ZoneHint,
                    armShockFlags,
                    rightArm.X, rightArm.Y, rightArm.Z,
                    0.35f,
                    ScaleEnergy(armShockEnergy),
                    0.96f,
                    baseFreq,
                    35f,
                    armShockDecay,
                    LH_WaveShape.Square,
                    hash);
            }

            return _transport.SendBatch(_batch, count);
        }

        public bool EmitPlayerDeath()
        {
            if (!_config.Enabled || !_config.EnableDamage) return false;

            StopAllSustained();
            _wasUnderwater = false;
            for (int i = 0; i < _slashPaths.Length; i++) _slashPaths[i].Active = false;

            _batch[0] = LH_EventPacket.CreateParametric(
                LH_BusID.CriticalImpact,
                LH_ZoneHint.Torso,
                LH_Flags.BypassLimiter | LH_Flags.SuppressEms,
                0.0f,
                0.0f,
                0.0f,
                1.40f,
                ScaleEnergy(1.35f),
                0.60f,
                38.0f,
                -22.0f,
                520.0f,
                LH_WaveShape.Sine,
                EffectTags.PlayerDeath);

            return _transport.SendBatch(_batch, 1);
        }

        // ====================================================================
        // 2. MELEE COMBAT, PARRY, SHIELD BLOCK, PUNCH, KICK, DISMEMBER, UNSTICK
        // ====================================================================

        /// <summary>
        /// Emits outgoing melee hit feedback.
        /// Tuned cleanly below incoming PlayerDamage (approx. 25-35% torso intensity on ERM vests,
        /// crisp tactile kick on EMS arms) so hitting an enemy never feels as violent as taking a wound.
        /// Static wall/environment collisions require a deliberate swing (>= MinWallImpactSpeed)
        /// and stay strictly gentle and SuppressEms so walking into a wall never rattles the vest.
        /// </summary>
        public bool EmitMeleeHit(
            HandMask hands,
            float impactSpeed,
            bool isMetalOrArmor,
            long nowMs,
            bool isStaticWorld = false,
            MeleeWeaponClass weaponClass = MeleeWeaponClass.Medium,
            bool isBlunt = false)
        {
            if (!_config.Enabled || !_config.EnableMelee) return false;
            if (hands == HandMask.None) return false;

            float minSpeed = isStaticWorld ? MinWallImpactSpeed : MinMeleeImpactSpeed;
            if (float.IsNaN(impactSpeed) || float.IsInfinity(impactSpeed) || impactSpeed < minSpeed)
            {
                return false;
            }

            long cooldown = isStaticWorld ? WallTapCooldownMs : MeleeCooldownMs;
            bool emitLeft = (hands == HandMask.Left || hands == HandMask.Both) && (nowMs - _lastMeleeLeftMs >= cooldown);
            bool emitRight = (hands == HandMask.Right || hands == HandMask.Both) && (nowMs - _lastMeleeRightMs >= cooldown);
            if (!emitLeft && !emitRight) return false;

            if (emitLeft) _lastMeleeLeftMs = nowMs;
            if (emitRight) _lastMeleeRightMs = nowMs;

            float speedNorm = Clamp((impactSpeed - minSpeed) / 8.5f, 0.12f, 1.0f);
            bool twoHanded = hands == HandMask.Both && emitLeft && emitRight;

            // EMS reserved strictly for heavy combat strikes (>= 6.8 m/s or heavy metal >= 5.2 m/s);
            // normal light/medium strikes stay vibration-only (SuppressEms) to avoid excessive arm shocks.
            bool heavyCombatEms = !isStaticWorld
                && ((isMetalOrArmor && impactSpeed >= HeavyMetalMeleeEmsSpeed) || impactSpeed >= HeavyMeleeEmsSpeed);

            LH_Flags armFlags = heavyCombatEms
                ? ResolveEms(LH_Flags.ActiveBraking | LH_Flags.PreferEms)
                : (isStaticWorld ? LH_Flags.SuppressEms : (LH_Flags.ActiveBraking | LH_Flags.SuppressEms));

            float classSpread;
            float baseFreq;
            float decay;
            LH_WaveShape wave;

            if (isStaticWorld)
            {
                classSpread = 0.22f;
                baseFreq = isMetalOrArmor ? Lerp(162f, 218f, speedNorm) : Lerp(92f, 140f, speedNorm);
                decay = Lerp(35f, 50f, speedNorm);
                wave = isMetalOrArmor ? LH_WaveShape.Impulse : LH_WaveShape.Triangle;
            }
            else
            {
                switch (weaponClass)
                {
                    case MeleeWeaponClass.Light:
                        classSpread = 0.32f;
                        baseFreq = isMetalOrArmor ? Lerp(185f, 235f, speedNorm) : Lerp(125f, 175f, speedNorm);
                        decay = Lerp(72f, 88f, speedNorm); /* ~80 ms nominal */
                        break;
                    case MeleeWeaponClass.Heavy:
                        classSpread = 0.72f;
                        baseFreq = isMetalOrArmor ? Lerp(120f, 165f, speedNorm) : Lerp(58f, 92f, speedNorm);
                        decay = Lerp(120f, 148f, speedNorm); /* ~135 ms nominal */
                        break;
                    case MeleeWeaponClass.Medium:
                    default:
                        classSpread = 0.48f;
                        baseFreq = isMetalOrArmor ? Lerp(155f, 205f, speedNorm) : Lerp(95f, 138f, speedNorm);
                        decay = Lerp(92f, 118f, speedNorm); /* ~105 ms nominal */
                        break;
                }
                wave = (isBlunt && !isMetalOrArmor) ? LH_WaveShape.Noise : LH_WaveShape.Impulse;
            }

            float glide = isMetalOrArmor ? -40f : -26f;
            float sharpness = isMetalOrArmor ? 0.90f : (isBlunt ? 0.72f : 0.82f);
            float energy = isStaticWorld
                ? Lerp(0.10f, 0.22f, speedNorm)
                : (isMetalOrArmor ? Lerp(0.36f, 0.66f, speedNorm) : Lerp(0.30f, 0.58f, speedNorm));

            if (twoHanded)
            {
                energy *= 0.85f;
            }

            int count = 0;
            if (emitLeft)
            {
                TcsHitPoint arm = TcsProjector.GetArmAnchor(isLeft: true);
                _batch[count++] = LH_EventPacket.CreateParametric(
                    LH_BusID.WeaponRecoil,
                    arm.ZoneHint,
                    armFlags,
                    arm.X, arm.Y, arm.Z,
                    classSpread,
                    ScaleEnergy(energy),
                    sharpness,
                    baseFreq,
                    glide,
                    decay,
                    wave,
                    isMetalOrArmor ? EffectTags.MeleeHitMetal_Left : EffectTags.MeleeHit_Left);
            }

            if (emitRight)
            {
                TcsHitPoint arm = TcsProjector.GetArmAnchor(isLeft: false);
                _batch[count++] = LH_EventPacket.CreateParametric(
                    LH_BusID.WeaponRecoil,
                    arm.ZoneHint,
                    armFlags,
                    arm.X, arm.Y, arm.Z,
                    classSpread,
                    ScaleEnergy(energy),
                    sharpness,
                    baseFreq,
                    glide,
                    decay,
                    wave,
                    isMetalOrArmor ? EffectTags.MeleeHitMetal_Right : EffectTags.MeleeHit_Right);
            }

            // Two-handed combat strike: subtle shoulder/collarbone kinetic transfer (skip on wall taps)
            if (twoHanded && !isStaticWorld)
            {
                _batch[count++] = LH_EventPacket.CreateParametric(
                    LH_BusID.WeaponRecoil,
                    LH_ZoneHint.Torso,
                    LH_Flags.SuppressEms,
                    0.0f, 0.60f, 0.88f,
                    classSpread,
                    ScaleEnergy(energy * 0.35f),
                    0.62f,
                    isMetalOrArmor ? 115f : 72f,
                    -16f,
                    85.0f,
                    wave,
                    isMetalOrArmor ? EffectTags.MeleeHitMetal_TwoHanded : EffectTags.MeleeHit_TwoHanded);
            }

            return _transport.SendBatch(_batch, count);
        }

        public bool EmitPunchHit(bool isLeft, float impactSpeed, long nowMs)
        {
            if (!_config.Enabled || !_config.EnableMelee) return false;
            if (float.IsNaN(impactSpeed) || float.IsInfinity(impactSpeed) || impactSpeed < MinPunchImpactSpeed)
            {
                return false;
            }

            ref long lastMs = ref (isLeft ? ref _lastMeleeLeftMs : ref _lastMeleeRightMs);
            if (nowMs - lastMs < MeleeCooldownMs) return false;
            lastMs = nowMs;

            float norm = Clamp((impactSpeed - MinPunchImpactSpeed) / 7.5f, 0.18f, 1.0f);
            TcsHitPoint hand = TcsProjector.GetHandAnchor(isLeft);
            uint hash = isLeft ? EffectTags.PunchHit_Left : EffectTags.PunchHit_Right;

            // Single crisp hand-zone pulse; EMS reserved strictly for heavy punches (>= HeavyPunchEmsSpeed)
            LH_Flags punchFlags = impactSpeed >= HeavyPunchEmsSpeed
                ? ResolveEms(LH_Flags.ActiveBraking | LH_Flags.PreferEms)
                : (LH_Flags.ActiveBraking | LH_Flags.SuppressEms);

            _batch[0] = LH_EventPacket.CreateParametric(
                LH_BusID.WeaponRecoil,
                hand.ZoneHint,
                punchFlags,
                hand.X, hand.Y, hand.Z,
                0.24f,
                ScaleEnergy(Lerp(0.32f, 0.60f, norm)),
                0.84f,
                Lerp(78f, 122f, norm),
                -24f,
                Lerp(58f, 88f, norm),
                LH_WaveShape.Impulse,
                hash);

            return _transport.SendBatch(_batch, 1);
        }

        public bool EmitKickHit(float impactSpeed, long nowMs)
        {
            if (!_config.Enabled || !_config.EnableMelee) return false;
            if (float.IsNaN(impactSpeed) || float.IsInfinity(impactSpeed) || impactSpeed < MinKickImpactSpeed)
            {
                return false;
            }
            if (nowMs - _lastKickMs < KickCooldownMs) return false;
            _lastKickMs = nowMs;

            float norm = Clamp((impactSpeed - MinKickImpactSpeed) / 7.5f, 0.20f, 1.0f);
            // Accounts for PlayerLite's 1.30x Feet FleshEqualizer boost
            _batch[0] = LH_EventPacket.CreateParametric(
                LH_BusID.WeaponRecoil,
                LH_ZoneHint.Feet,
                LH_Flags.SuppressEms,
                0.0f, TcsProjector.FeetY, 0.60f,
                0.40f,
                ScaleEnergy(Lerp(0.22f, 0.48f, norm)),
                0.74f,
                Lerp(55f, 82f, norm),
                -20f,
                Lerp(55f, 88f, norm),
                LH_WaveShape.Triangle,
                EffectTags.KickHit);

            return _transport.SendBatch(_batch, 1);
        }

        public bool EmitMeleeDismember(HandMask hands, long nowMs)
        {
            if (!_config.Enabled || !_config.EnableMelee) return false;
            if (hands == HandMask.None) return false;
            if (nowMs - _lastDismemberMs < DismemberCooldownMs) return false;
            _lastDismemberMs = nowMs;

            int count = 0;
            LH_Flags flags = ResolveEms(LH_Flags.ActiveBraking | LH_Flags.PreferEms);

            if (hands == HandMask.Left || hands == HandMask.Both)
            {
                TcsHitPoint arm = TcsProjector.GetArmAnchor(isLeft: true);
                _batch[count++] = LH_EventPacket.CreateParametric(
                    LH_BusID.WeaponRecoil,
                    arm.ZoneHint,
                    flags,
                    arm.X, arm.Y, arm.Z,
                    0.26f,
                    ScaleEnergy(0.62f),
                    0.92f,
                    155.0f,
                    -55.0f,
                    75.0f,
                    LH_WaveShape.Impulse,
                    EffectTags.MeleeDismember_Left);
            }

            if (hands == HandMask.Right || hands == HandMask.Both)
            {
                TcsHitPoint arm = TcsProjector.GetArmAnchor(isLeft: false);
                _batch[count++] = LH_EventPacket.CreateParametric(
                    LH_BusID.WeaponRecoil,
                    arm.ZoneHint,
                    flags,
                    arm.X, arm.Y, arm.Z,
                    0.26f,
                    ScaleEnergy(0.62f),
                    0.92f,
                    155.0f,
                    -55.0f,
                    75.0f,
                    LH_WaveShape.Impulse,
                    EffectTags.MeleeDismember_Right);
            }

            return count > 0 && _transport.SendBatch(_batch, count);
        }

        public bool EmitWeaponUnstick(HandMask hands, long nowMs)
        {
            if (!_config.Enabled || !_config.EnableMelee) return false;
            if (hands == HandMask.None) return false;

            bool emitLeft = (hands == HandMask.Left || hands == HandMask.Both) && (nowMs - _lastUnstickLeftMs >= UnstickCooldownMs);
            bool emitRight = (hands == HandMask.Right || hands == HandMask.Both) && (nowMs - _lastUnstickRightMs >= UnstickCooldownMs);
            if (!emitLeft && !emitRight) return false;

            if (emitLeft) _lastUnstickLeftMs = nowMs;
            if (emitRight) _lastUnstickRightMs = nowMs;

            int count = 0;
            if (emitLeft)
            {
                TcsHitPoint hand = TcsProjector.GetHandAnchor(isLeft: true);
                _batch[count++] = LH_EventPacket.CreateParametric(
                    LH_BusID.WeaponRecoil,
                    hand.ZoneHint,
                    LH_Flags.ActiveBraking | LH_Flags.SuppressEms,
                    hand.X, hand.Y, hand.Z,
                    0.20f,
                    ScaleEnergy(0.24f),
                    0.68f,
                    95.0f,
                    22.0f,
                    65.0f,
                    LH_WaveShape.Triangle,
                    EffectTags.WeaponUnstick_Left);
            }

            if (emitRight)
            {
                TcsHitPoint hand = TcsProjector.GetHandAnchor(isLeft: false);
                _batch[count++] = LH_EventPacket.CreateParametric(
                    LH_BusID.WeaponRecoil,
                    hand.ZoneHint,
                    LH_Flags.ActiveBraking | LH_Flags.SuppressEms,
                    hand.X, hand.Y, hand.Z,
                    0.20f,
                    ScaleEnergy(0.24f),
                    0.68f,
                    95.0f,
                    22.0f,
                    65.0f,
                    LH_WaveShape.Triangle,
                    EffectTags.WeaponUnstick_Right);
            }

            return _transport.SendBatch(_batch, count);
        }

        public bool EmitParryOrShieldBlock(HandMask hands, bool isShield, float impactSpeed, long nowMs)
        {
            if (!_config.Enabled || !_config.EnableMelee) return false;
            if (hands == HandMask.None) return false;

            bool emitLeft = (hands == HandMask.Left || hands == HandMask.Both) && (nowMs - _lastParryLeftMs >= ParryCooldownMs);
            bool emitRight = (hands == HandMask.Right || hands == HandMask.Both) && (nowMs - _lastParryRightMs >= ParryCooldownMs);
            if (!emitLeft && !emitRight) return false;

            if (emitLeft) _lastParryLeftMs = nowMs;
            if (emitRight) _lastParryRightMs = nowMs;

            float safeSpeed = (float.IsNaN(impactSpeed) || float.IsInfinity(impactSpeed)) ? 4.0f : impactSpeed;
            float norm = Clamp((safeSpeed - 1.0f) / 8.0f, 0.25f, 1.0f);

            LH_Flags armFlags = ResolveEms(LH_Flags.ActiveBraking | LH_Flags.PreferEms);
            float baseFreq = isShield ? Lerp(65f, 98f, norm) : Lerp(172f, 225f, norm);
            float glide = isShield ? -24f : -48f;
            float decay = isShield ? Lerp(80f, 125f, norm) : Lerp(65f, 100f, norm);
            float energy = isShield ? Lerp(0.52f, 0.95f, norm) : Lerp(0.45f, 0.82f, norm);
            float sharpness = isShield ? 0.78f : 0.92f;
            LH_WaveShape wave = isShield ? LH_WaveShape.Triangle : LH_WaveShape.Impulse;

            int count = 0;
            if (emitLeft)
            {
                TcsHitPoint arm = TcsProjector.GetArmAnchor(isLeft: true);
                _batch[count++] = LH_EventPacket.CreateParametric(
                    LH_BusID.WeaponRecoil,
                    arm.ZoneHint,
                    armFlags,
                    arm.X, arm.Y, arm.Z,
                    isShield ? 0.34f : 0.26f,
                    ScaleEnergy(energy),
                    sharpness,
                    baseFreq,
                    glide,
                    decay,
                    wave,
                    isShield ? EffectTags.ShieldBlock_Left : EffectTags.MeleeParry_Left);
            }

            if (emitRight)
            {
                TcsHitPoint arm = TcsProjector.GetArmAnchor(isLeft: false);
                _batch[count++] = LH_EventPacket.CreateParametric(
                    LH_BusID.WeaponRecoil,
                    arm.ZoneHint,
                    armFlags,
                    arm.X, arm.Y, arm.Z,
                    isShield ? 0.34f : 0.26f,
                    ScaleEnergy(energy),
                    sharpness,
                    baseFreq,
                    glide,
                    decay,
                    wave,
                    isShield ? EffectTags.ShieldBlock_Right : EffectTags.MeleeParry_Right);
            }

            // Shield blocks also transmit a grounded upper-chest shock on the vest (SuppressEms)
            if (isShield && (emitLeft || emitRight))
            {
                float chestX = emitLeft && emitRight ? 0.0f : (emitLeft ? -0.45f : 0.45f);
                uint shieldHash = (emitLeft && emitRight)
                    ? EffectTags.ShieldBlock_TwoHand
                    : (emitLeft ? EffectTags.ShieldBlock_Left : EffectTags.ShieldBlock_Right);
                _batch[count++] = LH_EventPacket.CreateParametric(
                    LH_BusID.WeaponRecoil,
                    LH_ZoneHint.Torso,
                    LH_Flags.SuppressEms,
                    chestX, 0.42f, 0.92f,
                    0.46f,
                    ScaleEnergy(energy * 0.48f),
                    0.70f,
                    68f,
                    -18f,
                    88f,
                    LH_WaveShape.Triangle,
                    shieldHash);
            }

            return _transport.SendBatch(_batch, count);
        }

        // ====================================================================
        // 3. ARCHERY (BowDraw & BowRelease)
        // ====================================================================

        /// <summary>
        /// Emits subtle, balanced upper-back + front-shoulder draw tension (SuppressEms)
        /// instead of hammering only the front chest via ArmZ=+0.25 fallback.
        /// </summary>
        public bool TickBowDraw(float pullRatio, long nowMs)
        {
            if (!_config.Enabled || !_config.EnableBow) return false;
            if (float.IsNaN(pullRatio) || float.IsInfinity(pullRatio) || pullRatio < 0.10f) return false;
            if (nowMs - _lastBowDrawMs < BowDrawPulseIntervalMs) return false;
            _lastBowDrawMs = nowMs;

            float t = Clamp(pullRatio, 0.10f, 1.0f);
            float freq = Lerp(58f, 108f, t);

            // Primary gentle tension across upper back / shoulder blades (Z = -0.95) clears prior BowDraw voices
            _batch[0] = LH_EventPacket.CreateParametric(
                LH_BusID.UiFeedback,
                LH_ZoneHint.Torso,
                LH_Flags.SuppressEms | LH_Flags.ReplaceByHash,
                0.0f, 0.58f, -0.95f,
                0.45f,
                ScaleEnergy(Lerp(0.14f, 0.32f, t)),
                0.20f,
                freq,
                6f,
                85f,
                LH_WaveShape.Triangle,
                EffectTags.BowDraw);

            // Subtle balancing tension across upper front chest/shoulders (Z = +0.92); omit ReplaceByHash so it layers onto _batch[0]
            _batch[1] = LH_EventPacket.CreateParametric(
                LH_BusID.UiFeedback,
                LH_ZoneHint.Torso,
                LH_Flags.SuppressEms,
                0.0f, 0.52f, 0.92f,
                0.40f,
                ScaleEnergy(Lerp(0.12f, 0.22f, t)),
                0.20f,
                freq,
                6f,
                80f,
                LH_WaveShape.Triangle,
                EffectTags.BowDraw);

            if (_transport.SendBatch(_batch, 2))
            {
                MarkSustainedActive(SustainedSlot.BowDraw, EffectTags.BowDraw, nowMs);
                return true;
            }
            return false;
        }

        public bool EmitBowRelease(bool bowHandIsLeft, float pullRatio)
        {
            StopBowDraw();
            if (!_config.Enabled || !_config.EnableBow) return false;
            float t = (float.IsNaN(pullRatio) || float.IsInfinity(pullRatio)) ? 0.7f : Clamp(pullRatio, 0.20f, 1.0f);

            LH_Flags flags = LH_Flags.ActiveBraking | LH_Flags.SuppressEms;
            TcsHitPoint bowArm = TcsProjector.GetArmAnchor(bowHandIsLeft);
            TcsHitPoint stringHand = TcsProjector.GetHandAnchor(!bowHandIsLeft);

            // Bow hand gets crisp elastic snap
            _batch[0] = LH_EventPacket.CreateParametric(
                LH_BusID.WeaponRecoil,
                bowArm.ZoneHint,
                flags,
                bowArm.X, bowArm.Y, bowArm.Z,
                0.24f,
                ScaleEnergy(Lerp(0.22f, 0.44f, t)),
                0.90f,
                148.0f,
                -42.0f,
                52.0f,
                LH_WaveShape.Impulse,
                EffectTags.BowRelease);

            // String hand gets shorter release twitch
            _batch[1] = LH_EventPacket.CreateParametric(
                LH_BusID.WeaponRecoil,
                stringHand.ZoneHint,
                flags,
                stringHand.X, stringHand.Y, stringHand.Z,
                0.18f,
                ScaleEnergy(Lerp(0.14f, 0.28f, t)),
                0.88f,
                172.0f,
                -35.0f,
                36.0f,
                LH_WaveShape.Impulse,
                EffectTags.BowRelease);

            return _transport.SendBatch(_batch, 2);
        }

        // ====================================================================
        // 4. MAGIC SYSTEM (Charge, Cast, Merge, Telekinesis, Imbue)
        // ====================================================================

        public static SpellElement ClassifySpellElement(string spellId)
        {
            if (string.IsNullOrEmpty(spellId)) return SpellElement.Generic;

            if (spellId.IndexOf("Fire", StringComparison.OrdinalIgnoreCase) >= 0
                || spellId.IndexOf("Flame", StringComparison.OrdinalIgnoreCase) >= 0
                || spellId.IndexOf("Burn", StringComparison.OrdinalIgnoreCase) >= 0
                || spellId.IndexOf("Meteor", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return SpellElement.Fire;
            }

            if (spellId.IndexOf("Lightning", StringComparison.OrdinalIgnoreCase) >= 0
                || spellId.IndexOf("Shock", StringComparison.OrdinalIgnoreCase) >= 0
                || spellId.IndexOf("Electro", StringComparison.OrdinalIgnoreCase) >= 0
                || spellId.IndexOf("Thunder", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return SpellElement.Lightning;
            }

            if (spellId.IndexOf("Gravity", StringComparison.OrdinalIgnoreCase) >= 0
                || spellId.IndexOf("Grav", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return SpellElement.Gravity;
            }

            return SpellElement.Generic;
        }

        public bool TickSpellCharge(bool isLeft, SpellElement element, float chargeRatio, bool isSpraying, long nowMs)
        {
            if (!_config.Enabled || !_config.EnableMagic) return false;

            float t = (float.IsNaN(chargeRatio) || float.IsInfinity(chargeRatio)) ? 0.5f : Clamp(chargeRatio, 0.05f, 1.0f);
            TcsHitPoint hand = TcsProjector.GetHandAnchor(isLeft);
            TcsHitPoint arm = TcsProjector.GetArmAnchor(isLeft);

            // Lightning special handling:
            // Separate continuous gentle vibration hum (SuppressEms) from crisp intermittent EMS arc sparks
            // (PreferEms, 44 ms decay, >= 265 ms interval -> > 220 ms relaxation gap > 200 ms Anti-Tetanus reset!).
            if (element == SpellElement.Lightning)
            {
                long vibroInterval = isSpraying ? SpellSprayVibroIntervalMs : SpellChargeIntervalMs;
                long emsInterval = isSpraying ? LightningEmsSparkSprayIntervalMs : LightningEmsSparkChargeIntervalMs;

                ref long lastVibroMs = ref (isLeft ? ref _lastSpellChargeLeftMs : ref _lastSpellChargeRightMs);
                ref long lastEmsMs = ref (isLeft ? ref _lastLightningEmsLeftMs : ref _lastLightningEmsRightMs);

                bool fireEmsSpark = (nowMs - lastEmsMs) >= emsInterval;
                bool fireVibroHum = (nowMs - lastVibroMs) >= vibroInterval;
                if (!fireEmsSpark && !fireVibroHum) return false;

                uint lightningHash = isLeft ? EffectTags.SpellCharge_Lightning_Left : EffectTags.SpellCharge_Lightning_Right;
                TcsHitPoint target = (isSpraying || t > 0.65f) ? arm : hand;
                int count = 0;

                if (fireEmsSpark)
                {
                    lastEmsMs = nowMs;
                    lastVibroMs = nowMs; // Keep hum synchronized with spark frame
                    _batch[count++] = LH_EventPacket.CreateParametric(
                        LH_BusID.Environment,
                        target.ZoneHint,
                        ResolveEms(LH_Flags.PreferEms),
                        target.X, target.Y, target.Z,
                        0.24f,
                        ScaleEnergy(Lerp(0.22f, isSpraying ? 0.54f : 0.44f, t)),
                        0.88f,
                        Lerp(180f, 250f, t),
                        28f,
                        LightningEmsSparkDecayMs,
                        LH_WaveShape.Square,
                        lightningHash);
                }
                else if (fireVibroHum)
                {
                    lastVibroMs = nowMs;
                    _batch[count++] = LH_EventPacket.CreateParametric(
                        LH_BusID.Environment,
                        target.ZoneHint,
                        LH_Flags.SuppressEms | LH_Flags.ReplaceByHash,
                        target.X, target.Y, target.Z,
                        0.24f,
                        ScaleEnergy(Lerp(0.14f, isSpraying ? 0.34f : 0.26f, t)),
                        0.55f,
                        Lerp(175f, 235f, t),
                        18f,
                        110f,
                        LH_WaveShape.Noise,
                        lightningHash);
                }

                if (count > 0 && _transport.SendBatch(_batch, count))
                {
                    if (!fireEmsSpark)
                    {
                        MarkSustainedActive(isLeft ? SustainedSlot.SpellChargeLeft : SustainedSlot.SpellChargeRight, lightningHash, nowMs);
                    }
                    return true;
                }
                return false;
            }

            ref long lastMs = ref (isLeft ? ref _lastSpellChargeLeftMs : ref _lastSpellChargeRightMs);
            if (nowMs - lastMs < SpellChargeIntervalMs) return false;
            lastMs = nowMs;

            LH_Flags flags;
            float freq;
            float glide;
            float decay;
            float energy;
            LH_WaveShape wave;
            uint hash;

            switch (element)
            {
                case SpellElement.Fire:
                    flags = LH_Flags.SuppressEms | LH_Flags.ReplaceByHash;
                    freq = Lerp(62f, 108f, t);
                    glide = 16f;
                    decay = 160f;
                    energy = Lerp(0.16f, 0.44f, t);
                    wave = LH_WaveShape.Noise;
                    hash = isLeft ? EffectTags.SpellCharge_Fire_Left : EffectTags.SpellCharge_Fire_Right;
                    break;

                case SpellElement.Gravity:
                    flags = LH_Flags.SuppressEms | LH_Flags.ReplaceByHash;
                    freq = Lerp(30f, 52f, t);
                    glide = -6f;
                    decay = 160f;
                    energy = Lerp(0.12f, 0.22f, t);
                    wave = LH_WaveShape.Sine;
                    hash = isLeft ? EffectTags.SpellCharge_Gravity_Left : EffectTags.SpellCharge_Gravity_Right;
                    break;

                case SpellElement.Generic:
                default:
                    flags = LH_Flags.SuppressEms | LH_Flags.ReplaceByHash;
                    freq = Lerp(75f, 130f, t);
                    glide = 12f;
                    decay = 160f;
                    energy = Lerp(0.16f, 0.42f, t);
                    wave = LH_WaveShape.Triangle;
                    hash = isLeft ? EffectTags.SpellCharge_Generic_Left : EffectTags.SpellCharge_Generic_Right;
                    break;
            }

            TcsHitPoint nonLightningTarget = (isSpraying || t > 0.65f) ? arm : hand;
            _batch[0] = LH_EventPacket.CreateParametric(
                LH_BusID.Environment,
                nonLightningTarget.ZoneHint,
                flags,
                nonLightningTarget.X, nonLightningTarget.Y, nonLightningTarget.Z,
                0.26f,
                ScaleEnergy(energy),
                0.38f,
                freq,
                glide,
                decay,
                wave,
                hash);

            if (_transport.SendBatch(_batch, 1))
            {
                MarkSustainedActive(isLeft ? SustainedSlot.SpellChargeLeft : SustainedSlot.SpellChargeRight, hash, nowMs);
                return true;
            }
            return false;
        }

        public bool EmitSpellCast(bool isLeft, SpellElement element, float chargeRatio)
        {
            StopSpellCharge(isLeft);
            if (!_config.Enabled || !_config.EnableMagic) return false;
            float t = (float.IsNaN(chargeRatio) || float.IsInfinity(chargeRatio)) ? 0.8f : Clamp(chargeRatio, 0.25f, 1.0f);

            TcsHitPoint arm = TcsProjector.GetArmAnchor(isLeft);
            LH_Flags flags;
            float freq;
            float glide;
            float decay;
            float energy;
            LH_WaveShape wave;
            uint hash;
            bool addShoulderAccent = false;

            switch (element)
            {
                case SpellElement.Fire:
                    flags = LH_Flags.ActiveBraking | LH_Flags.SuppressEms;
                    freq = Lerp(75f, 118f, t);
                    glide = -24f;
                    decay = 125f;
                    energy = Lerp(0.55f, 1.08f, t);
                    wave = LH_WaveShape.Noise;
                    hash = isLeft ? EffectTags.SpellCast_Fire_Left : EffectTags.SpellCast_Fire_Right;
                    addShoulderAccent = t >= 0.70f;
                    break;

                case SpellElement.Lightning:
                    flags = ResolveEms(LH_Flags.ActiveBraking | LH_Flags.PreferEms);
                    freq = Lerp(195f, 260f, t);
                    glide = 40f;
                    decay = 110f;
                    energy = Lerp(0.60f, 1.15f, t);
                    wave = LH_WaveShape.Square;
                    hash = isLeft ? EffectTags.SpellCast_Lightning_Left : EffectTags.SpellCast_Lightning_Right;
                    break;

                case SpellElement.Gravity:
                    flags = LH_Flags.ActiveBraking | LH_Flags.SuppressEms;
                    freq = Lerp(32f, 50f, t);
                    glide = -12f;
                    decay = 115f;
                    energy = Lerp(0.26f, 0.48f, t);
                    wave = LH_WaveShape.Sine;
                    hash = isLeft ? EffectTags.SpellCast_Gravity_Left : EffectTags.SpellCast_Gravity_Right;
                    addShoulderAccent = false;
                    break;

                case SpellElement.Generic:
                default:
                    flags = LH_Flags.ActiveBraking | LH_Flags.SuppressEms;
                    freq = Lerp(85f, 135f, t);
                    glide = -20f;
                    decay = 115f;
                    energy = Lerp(0.48f, 0.95f, t);
                    wave = LH_WaveShape.Triangle;
                    hash = isLeft ? EffectTags.SpellCast_Generic_Left : EffectTags.SpellCast_Generic_Right;
                    break;
            }

            int count = 0;
            _batch[count++] = LH_EventPacket.CreateParametric(
                LH_BusID.WeaponRecoil,
                arm.ZoneHint,
                flags,
                arm.X, arm.Y, arm.Z,
                0.32f,
                ScaleEnergy(energy),
                0.82f,
                freq,
                glide,
                decay,
                wave,
                hash);

            if (addShoulderAccent)
            {
                _batch[count++] = LH_EventPacket.CreateParametric(
                    LH_BusID.WeaponRecoil,
                    LH_ZoneHint.Torso,
                    LH_Flags.SuppressEms,
                    isLeft ? -0.55f : 0.55f,
                    0.55f,
                    0.85f,
                    0.42f,
                    ScaleEnergy(energy * 0.55f),
                    0.62f,
                    72f,
                    -14f,
                    120f,
                    LH_WaveShape.Sine,
                    hash);
            }

            return _transport.SendBatch(_batch, count);
        }

        public bool TickSpellMergeCharge(SpellElement element, float chargeRatio, long nowMs)
        {
            if (!_config.Enabled || !_config.EnableMagic) return false;
            if (nowMs - _lastSpellMergeChargeMs < SpellMergeChargeIntervalMs) return false;
            _lastSpellMergeChargeMs = nowMs;

            float t = (float.IsNaN(chargeRatio) || float.IsInfinity(chargeRatio)) ? 0.5f : Clamp(chargeRatio, 0.05f, 1.0f);
            bool isLightning = element == SpellElement.Lightning;

            // For Lightning merge charge, only fire EMS arcs every >= 275 ms (44 ms decay) so Anti-Tetanus never locks out.
            bool fireLightningEms = isLightning && (nowMs - _lastSpellMergeEmsMs >= LightningEmsSparkChargeIntervalMs);
            if (fireLightningEms)
            {
                _lastSpellMergeEmsMs = nowMs;
            }

            LH_Flags armFlags = fireLightningEms
                ? ResolveEms(LH_Flags.PreferEms)
                : (LH_Flags.SuppressEms | LH_Flags.ReplaceByHash);
            float armDecay = fireLightningEms ? LightningEmsSparkDecayMs : 155f;
            float freq = isLightning ? Lerp(185f, 255f, t) : (element == SpellElement.Gravity ? Lerp(30f, 52f, t) : Lerp(65f, 115f, t));
            LH_WaveShape wave = isLightning ? (fireLightningEms ? LH_WaveShape.Square : LH_WaveShape.Noise) : (element == SpellElement.Fire ? LH_WaveShape.Noise : LH_WaveShape.Sine);

            TcsHitPoint leftArm = TcsProjector.GetArmAnchor(isLeft: true);
            TcsHitPoint rightArm = TcsProjector.GetArmAnchor(isLeft: false);

            bool isGravity = element == SpellElement.Gravity;
            float armEnergy = isGravity
                ? Lerp(0.12f, 0.22f, t)
                : (fireLightningEms ? Lerp(0.24f, 0.58f, t) : Lerp(0.18f, 0.44f, t));
            float chestEnergy = isGravity ? Lerp(0.12f, 0.24f, t) : Lerp(0.16f, 0.48f, t);

            _batch[0] = LH_EventPacket.CreateParametric(
                LH_BusID.Environment, leftArm.ZoneHint, armFlags,
                leftArm.X, leftArm.Y, leftArm.Z, 0.28f,
                ScaleEnergy(armEnergy), fireLightningEms ? 0.88f : 0.50f, freq, 18f, armDecay, wave, EffectTags.SpellMerge_Charge);

            _batch[1] = LH_EventPacket.CreateParametric(
                LH_BusID.Environment, rightArm.ZoneHint, armFlags,
                rightArm.X, rightArm.Y, rightArm.Z, 0.28f,
                ScaleEnergy(armEnergy), fireLightningEms ? 0.88f : 0.50f, freq, 18f, armDecay, wave, EffectTags.SpellMerge_Charge);

            _batch[2] = LH_EventPacket.CreateParametric(
                LH_BusID.Environment, LH_ZoneHint.Torso, LH_Flags.SuppressEms | LH_Flags.ReplaceByHash,
                0.0f, 0.25f, 0.95f, Lerp(0.35f, 0.72f, t),
                ScaleEnergy(chestEnergy), 0.45f, Clamp(freq * 0.6f, 32f, 130f), 12f, 155f, LH_WaveShape.Sine, EffectTags.SpellMerge_Charge);

            if (_transport.SendBatch(_batch, 3))
            {
                MarkSustainedActive(SustainedSlot.SpellMergeCharge, EffectTags.SpellMerge_Charge, nowMs);
                return true;
            }
            return false;
        }

        public bool EmitSpellMergeCast(SpellElement element)
        {
            StopSpellMergeCharge();
            if (!_config.Enabled || !_config.EnableMagic) return false;

            bool isLightning = element == SpellElement.Lightning;
            bool isGravity = element == SpellElement.Gravity;
            LH_Flags armFlags = isLightning
                ? ResolveEms(LH_Flags.ActiveBraking | LH_Flags.PreferEms)
                : (LH_Flags.ActiveBraking | LH_Flags.SuppressEms);
            float armFreq = isLightning ? 225f : (isGravity ? 42f : 88f);
            LH_WaveShape wave = isLightning ? LH_WaveShape.Square : (element == SpellElement.Fire ? LH_WaveShape.Noise : LH_WaveShape.Sine);

            float armEnergy = isGravity ? 0.42f : 1.15f;
            float armDecay = isGravity ? 130f : 180f;
            float torsoEnergy = isGravity ? 0.56f : 1.35f;
            float torsoDecay = isGravity ? 190f : 250f;
            LH_Flags torsoFlags = isGravity
                ? LH_Flags.SuppressEms
                : (LH_Flags.BypassLimiter | LH_Flags.SuppressEms);

            TcsHitPoint leftArm = TcsProjector.GetArmAnchor(isLeft: true);
            TcsHitPoint rightArm = TcsProjector.GetArmAnchor(isLeft: false);

            _batch[0] = LH_EventPacket.CreateParametric(
                LH_BusID.WeaponRecoil, leftArm.ZoneHint, armFlags,
                leftArm.X, leftArm.Y, leftArm.Z, 0.35f,
                ScaleEnergy(armEnergy), isGravity ? 0.52f : 0.88f, armFreq, -24f, armDecay, wave, EffectTags.SpellMerge_Cast);

            _batch[1] = LH_EventPacket.CreateParametric(
                LH_BusID.WeaponRecoil, rightArm.ZoneHint, armFlags,
                rightArm.X, rightArm.Y, rightArm.Z, 0.35f,
                ScaleEnergy(armEnergy), isGravity ? 0.52f : 0.88f, armFreq, -24f, armDecay, wave, EffectTags.SpellMerge_Cast);

            _batch[2] = LH_EventPacket.CreateParametric(
                LH_BusID.WeaponRecoil, LH_ZoneHint.Torso, torsoFlags,
                0.0f, 0.15f, 0.95f, 1.35f,
                ScaleEnergy(torsoEnergy), isGravity ? 0.45f : 0.75f, 44f, -16f, torsoDecay, LH_WaveShape.Sine, EffectTags.SpellMerge_Cast);

            return _transport.SendBatch(_batch, 3);
        }

        public bool TickTelekinesisHold(bool isLeft, float massKg, long nowMs)
        {
            if (!_config.Enabled || !_config.EnableMagic) return false;
            ref long lastMs = ref (isLeft ? ref _lastTkHoldLeftMs : ref _lastTkHoldRightMs);
            if (nowMs - lastMs < TelekinesisHoldIntervalMs) return false;
            lastMs = nowMs;

            float safeMass = (float.IsNaN(massKg) || float.IsInfinity(massKg)) ? 2.0f : Clamp(massKg, 0.5f, 40.0f);
            float massNorm = Clamp((safeMass - 0.5f) / 25.0f, 0.0f, 1.0f);
            TcsHitPoint hand = TcsProjector.GetHandAnchor(isLeft);

            uint tkHash = isLeft ? EffectTags.Telekinesis_Hold_Left : EffectTags.Telekinesis_Hold_Right;
            _batch[0] = LH_EventPacket.CreateParametric(
                LH_BusID.Environment,
                hand.ZoneHint,
                LH_Flags.SuppressEms | LH_Flags.ReplaceByHash,
                hand.X, hand.Y, hand.Z,
                0.24f,
                ScaleEnergy(Lerp(0.12f, 0.34f, massNorm)),
                0.22f,
                Lerp(72f, 42f, massNorm),
                0f,
                195f,
                LH_WaveShape.Sine,
                tkHash);

            if (_transport.SendBatch(_batch, 1))
            {
                MarkSustainedActive(isLeft ? SustainedSlot.TkHoldLeft : SustainedSlot.TkHoldRight, tkHash, nowMs);
                return true;
            }
            return false;
        }

        public bool EmitTelekinesisImpulse(bool isLeft, bool isPush)
        {
            StopTelekinesisHold(isLeft);
            if (!_config.Enabled || !_config.EnableMagic) return false;
            TcsHitPoint arm = TcsProjector.GetArmAnchor(isLeft);

            uint hash = isPush
                ? (isLeft ? EffectTags.Telekinesis_Push_Left : EffectTags.Telekinesis_Push_Right)
                : (isLeft ? EffectTags.Telekinesis_Pull_Left : EffectTags.Telekinesis_Pull_Right);

            _batch[0] = LH_EventPacket.CreateParametric(
                LH_BusID.WeaponRecoil,
                arm.ZoneHint,
                LH_Flags.ActiveBraking | LH_Flags.SuppressEms,
                arm.X, arm.Y, arm.Z,
                0.30f,
                ScaleEnergy(isPush ? 0.38f : 0.30f),
                0.68f,
                isPush ? 62f : 84f,
                isPush ? -20f : 22f,
                isPush ? 80f : 70f,
                LH_WaveShape.Triangle,
                hash);

            return _transport.SendBatch(_batch, 1);
        }

        public bool TickWeaponImbue(bool isLeft, SpellElement element, float energyRatio, long nowMs)
        {
            if (!_config.Enabled || !_config.EnableMagic) return false;
            ref long lastMs = ref (isLeft ? ref _lastImbueLeftMs : ref _lastImbueRightMs);
            if (nowMs - lastMs < WeaponImbueIntervalMs) return false;
            lastMs = nowMs;

            float t = (float.IsNaN(energyRatio) || float.IsInfinity(energyRatio)) ? 0.5f : Clamp(energyRatio, 0.05f, 1.0f);
            TcsHitPoint hand = TcsProjector.GetHandAnchor(isLeft);
            bool isLightning = element == SpellElement.Lightning;

            // Anti-Tetanus safe EMS spark cadence on Lightning weapon imbue
            bool fireEms = false;
            if (isLightning)
            {
                ref long lastEmsMs = ref (isLeft ? ref _lastImbueEmsLeftMs : ref _lastImbueEmsRightMs);
                if (nowMs - lastEmsMs >= LightningEmsSparkChargeIntervalMs)
                {
                    lastEmsMs = nowMs;
                    fireEms = true;
                }
            }

            uint imbueHash = isLeft ? EffectTags.WeaponImbue_Left : EffectTags.WeaponImbue_Right;
            _batch[0] = LH_EventPacket.CreateParametric(
                LH_BusID.Environment,
                hand.ZoneHint,
                fireEms ? ResolveEms(LH_Flags.PreferEms) : (LH_Flags.SuppressEms | LH_Flags.ReplaceByHash),
                hand.X, hand.Y, hand.Z,
                0.20f,
                ScaleEnergy(Lerp(0.14f, fireEms ? 0.34f : 0.26f, t)),
                fireEms ? 0.85f : 0.35f,
                isLightning ? 195f : (element == SpellElement.Gravity ? 46f : 92f),
                12f,
                fireEms ? LightningEmsSparkDecayMs : 175f,
                fireEms ? LH_WaveShape.Square : LH_WaveShape.Sine,
                imbueHash);

            if (_transport.SendBatch(_batch, 1))
            {
                if (!fireEms)
                {
                    MarkSustainedActive(isLeft ? SustainedSlot.ImbueLeft : SustainedSlot.ImbueRight, imbueHash, nowMs);
                }
                return true;
            }
            return false;
        }

        // ====================================================================
        // 5. HOLSTERS, GRAB & HEALING
        // ====================================================================

        public bool EmitHolster(HolsterSlotKind slot, bool isSnapping, long nowMs)
        {
            if (!_config.Enabled || !_config.EnableHolsters) return false;

            int idx = (int)slot;
            if (idx < 0 || idx >= _lastHolsterSlotMs.Length) idx = 0;
            if (nowMs - _lastHolsterSlotMs[idx] < HolsterCooldownMs) return false;
            _lastHolsterSlotMs[idx] = nowMs;

            TcsHitPoint anchor = TcsProjector.GetHolsterAnchor(slot);
            uint hash;
            switch (slot)
            {
                case HolsterSlotKind.BackLeft: hash = EffectTags.Holster_BackLeft; break;
                case HolsterSlotKind.BackRight: hash = EffectTags.Holster_BackRight; break;
                case HolsterSlotKind.HipsLeft: hash = EffectTags.Holster_HipsLeft; break;
                case HolsterSlotKind.HipsRight:
                default: hash = EffectTags.Holster_HipsRight; break;
            }

            _batch[0] = LH_EventPacket.CreateParametric(
                LH_BusID.UiFeedback,
                LH_ZoneHint.Torso,
                LH_Flags.ActiveBraking | LH_Flags.SuppressEms,
                anchor.X, anchor.Y, anchor.Z,
                0.22f,
                ScaleEnergy(isSnapping ? 0.34f : 0.28f),
                0.76f,
                isSnapping ? 128f : 155f,
                isSnapping ? -24f : 22f,
                46f,
                LH_WaveShape.Triangle,
                hash);

            return _transport.SendBatch(_batch, 1);
        }

        public bool EmitGrab(bool isLeft, long nowMs)
        {
            if (!_config.Enabled || !_config.EnableHolsters) return false;
            ref long lastMs = ref (isLeft ? ref _lastGrabLeftMs : ref _lastGrabRightMs);
            if (nowMs - lastMs < GrabCooldownMs) return false;
            lastMs = nowMs;

            TcsHitPoint hand = TcsProjector.GetHandAnchor(isLeft);
            _batch[0] = LH_EventPacket.CreateParametric(
                LH_BusID.UiFeedback,
                hand.ZoneHint,
                LH_Flags.ActiveBraking | LH_Flags.SuppressEms,
                hand.X, hand.Y, hand.Z,
                0.18f,
                ScaleEnergy(0.20f),
                0.72f,
                142f,
                -18f,
                34f,
                LH_WaveShape.Triangle,
                isLeft ? EffectTags.Grab_Left : EffectTags.Grab_Right);

            return _transport.SendBatch(_batch, 1);
        }

        public bool EmitHeal(float healAmount, long nowMs)
        {
            if (!_config.Enabled || !_config.EnableVitalsAndEnv) return false;
            if (healAmount <= 0.1f) return false;
            if (nowMs - _lastHealMs < HealCooldownMs) return false;
            _lastHealMs = nowMs;

            float norm = Clamp(healAmount / 35f, 0.25f, 1.0f);
            _batch[0] = LH_EventPacket.CreateParametric(
                LH_BusID.PlayerVitals,
                LH_ZoneHint.Torso,
                LH_Flags.SuppressEms,
                0.0f, 0.20f, 0.92f,
                0.85f,
                ScaleEnergy(Lerp(0.28f, 0.62f, norm)),
                0.20f,
                68f,
                32f,
                280f,
                LH_WaveShape.Sine,
                EffectTags.HealPotion);

            return _transport.SendBatch(_batch, 1);
        }

        // ====================================================================
        // 6. VITALS & ENVIRONMENT (Heartbeat, Focus, Landing, Water/Drowning)
        // ====================================================================

        /// <summary>
        /// Single crisp ERM-friendly heartbeat pulse per beat at (-0.30, 0.65, 0.95) when HP &lt; 30%.
        /// Avoids double-pulse lub-dub mechanical smearing on ERM motors (68 BPM at 30% HP -> 112 BPM near 0% HP).
        /// </summary>
        public bool TickHeartbeat(float currentHealth, float maxHealth, bool isDead, long nowMs)
        {
            if (!_config.Enabled || !_config.EnableVitalsAndEnv || isDead || maxHealth <= 0.01f)
            {
                return false;
            }

            float hpRatio = currentHealth / maxHealth;
            if (float.IsNaN(hpRatio) || hpRatio <= 0f || hpRatio >= 0.30f)
            {
                return false;
            }

            TcsHitPoint heart = TcsProjector.GetHeartAnchor();
            float urgency = Clamp((0.30f - hpRatio) / 0.30f, 0.0f, 1.0f); // 0 at 30% HP -> 1 near 0% HP

            // Single clean beat: 68 BPM (882 ms) at 30% HP -> 112 BPM (535 ms) near 0% HP
            float bpm = Lerp(68f, 112f, urgency);
            long periodMs = (long)(60000.0f / bpm);
            if (nowMs - _lastHeartbeatMs >= periodMs)
            {
                _lastHeartbeatMs = nowMs;

                _batch[0] = LH_EventPacket.CreateParametric(
                    LH_BusID.PlayerVitals,
                    LH_ZoneHint.Torso,
                    LH_Flags.SuppressEms,
                    heart.X, heart.Y, heart.Z,
                    0.28f,
                    ScaleEnergy(Lerp(0.24f, 0.48f, urgency)),
                    0.55f,
                    52.0f,
                    -10.0f,
                    85.0f,
                    LH_WaveShape.Sine,
                    EffectTags.Heartbeat);
                return _transport.SendBatch(_batch, 1);
            }

            return false;
        }

        public bool EmitFocusTransition(bool enteringSlowMo, long nowMs)
        {
            if (!_config.Enabled || !_config.EnableVitalsAndEnv) return false;
            if (nowMs - _lastFocusMs < FocusCooldownMs) return false;
            _lastFocusMs = nowMs;

            _batch[0] = LH_EventPacket.CreateParametric(
                LH_BusID.Environment,
                LH_ZoneHint.Torso,
                LH_Flags.SuppressEms,
                0.0f, 0.10f, 0.0f,
                1.20f,
                ScaleEnergy(enteringSlowMo ? 0.45f : 0.34f),
                0.28f,
                enteringSlowMo ? 62f : 38f,
                enteringSlowMo ? -26f : 28f,
                enteringSlowMo ? 160f : 120f,
                LH_WaveShape.Sine,
                enteringSlowMo ? EffectTags.FocusEnter : EffectTags.FocusExit);

            return _transport.SendBatch(_batch, 1);
        }

        public bool EmitLandImpact(float verticalSpeedAbs, long nowMs)
        {
            if (!_config.Enabled || !_config.EnableVitalsAndEnv) return false;
            if (float.IsNaN(verticalSpeedAbs) || float.IsInfinity(verticalSpeedAbs) || verticalSpeedAbs < MinLandingSpeed)
            {
                return false;
            }
            if (nowMs - _lastLandMs < LandCooldownMs) return false;
            _lastLandMs = nowMs;

            float norm = Clamp((verticalSpeedAbs - MinLandingSpeed) / 8.5f, 0.15f, 1.0f);
            int count = 0;

            // Accounts for PlayerLite's 1.30x Feet FleshEqualizer boost
            _batch[count++] = LH_EventPacket.CreateParametric(
                LH_BusID.Environment,
                LH_ZoneHint.Feet,
                LH_Flags.SuppressEms,
                0.0f, TcsProjector.FeetY, 0.0f,
                0.50f,
                ScaleEnergy(Lerp(0.18f, 0.62f, norm)),
                0.68f,
                Lerp(58f, 38f, norm),
                -14f,
                Lerp(60f, 130f, norm),
                LH_WaveShape.Triangle,
                EffectTags.LandImpact);

            if (verticalSpeedAbs >= HeavyLandingSpeed)
            {
                _batch[count++] = LH_EventPacket.CreateParametric(
                    LH_BusID.Environment,
                    LH_ZoneHint.Torso,
                    LH_Flags.SuppressEms,
                    0.0f, -0.58f, 0.0f,
                    0.75f,
                    ScaleEnergy(Lerp(0.24f, 0.60f, norm)),
                    0.58f,
                    44f,
                    -14f,
                    125f,
                    LH_WaveShape.Sine,
                    EffectTags.LandImpact);
            }

            return _transport.SendBatch(_batch, count);
        }

        public bool EmitWaterSplash(float entrySpeed, long nowMs)
        {
            if (!_config.Enabled || !_config.EnableVitalsAndEnv) return false;
            if (nowMs - _lastWaterSplashMs < WaterSplashCooldownMs) return false;
            _lastWaterSplashMs = nowMs;

            float safeSpeed = (float.IsNaN(entrySpeed) || float.IsInfinity(entrySpeed)) ? 3.0f : entrySpeed;
            float norm = Clamp(safeSpeed / 8.0f, 0.25f, 1.0f);

            _batch[0] = LH_EventPacket.CreateParametric(
                LH_BusID.Environment,
                LH_ZoneHint.Torso,
                LH_Flags.SuppressEms,
                0.0f, 0.0f, 0.0f,
                1.30f,
                ScaleEnergy(Lerp(0.30f, 0.78f, norm)),
                0.30f,
                72f,
                -20f,
                195f,
                LH_WaveShape.Noise,
                EffectTags.WaterSplash);

            return _transport.SendBatch(_batch, 1);
        }

        public bool TickUnderwater(bool eyesUnderwater, bool isDead, long nowMs)
        {
            if (!_config.Enabled || !_config.EnableVitalsAndEnv || isDead || !eyesUnderwater)
            {
                if (_wasUnderwater)
                {
                    StopSustainedSlot(SustainedSlot.DrowningPulse);
                }
                _wasUnderwater = false;
                return false;
            }

            if (!_wasUnderwater)
            {
                _wasUnderwater = true;
                _underwaterStartMs = nowMs;
                _lastDrowningPulseMs = nowMs;
                return false;
            }

            long submergedMs = nowMs - _underwaterStartMs;
            float distress = Clamp((submergedMs - 4000f) / 14000f, 0.0f, 1.0f);
            long intervalMs = (long)Lerp(1800f, 950f, distress);

            if (nowMs - _lastDrowningPulseMs < intervalMs) return false;
            _lastDrowningPulseMs = nowMs;

            _batch[0] = LH_EventPacket.CreateParametric(
                LH_BusID.PlayerVitals,
                LH_ZoneHint.Torso,
                LH_Flags.SuppressEms | LH_Flags.ReplaceByHash,
                0.0f, 0.35f, 0.88f,
                0.75f,
                ScaleEnergy(Lerp(0.18f, 0.58f, distress)),
                0.24f,
                Lerp(48f, 34f, distress),
                -8f,
                220f,
                LH_WaveShape.Sine,
                EffectTags.DrowningPulse);

            if (_transport.SendBatch(_batch, 1))
            {
                MarkSustainedActive(SustainedSlot.DrowningPulse, EffectTags.DrowningPulse, nowMs);
                return true;
            }
            return false;
        }

        // ====================================================================
        // 7. DIAGNOSTIC TEST PULSE (Mod Options button)
        // ====================================================================

        public bool EmitTestPulse()
        {
            TcsHitPoint leftArm = TcsProjector.GetArmAnchor(isLeft: true);
            TcsHitPoint rightArm = TcsProjector.GetArmAnchor(isLeft: false);
            LH_Flags armFlags = ResolveEms(LH_Flags.ActiveBraking | LH_Flags.PreferEms);

            _batch[0] = LH_EventPacket.CreateParametric(
                LH_BusID.UiFeedback,
                LH_ZoneHint.Torso,
                LH_Flags.SuppressEms,
                0.0f, 0.25f, 0.95f,
                0.65f,
                ScaleEnergy(0.75f),
                0.65f,
                95.0f,
                -25.0f,
                160.0f,
                LH_WaveShape.Sine,
                EffectTags.TestPulse);

            _batch[1] = LH_EventPacket.CreateParametric(
                LH_BusID.UiFeedback,
                leftArm.ZoneHint,
                armFlags,
                leftArm.X, leftArm.Y, leftArm.Z,
                0.28f,
                ScaleEnergy(0.65f),
                0.80f,
                145.0f,
                -25.0f,
                110.0f,
                LH_WaveShape.Impulse,
                EffectTags.TestPulse);

            _batch[2] = LH_EventPacket.CreateParametric(
                LH_BusID.UiFeedback,
                rightArm.ZoneHint,
                armFlags,
                rightArm.X, rightArm.Y, rightArm.Z,
                0.28f,
                ScaleEnergy(0.65f),
                0.80f,
                145.0f,
                -25.0f,
                110.0f,
                LH_WaveShape.Impulse,
                EffectTags.TestPulse);

            return _transport.SendBatch(_batch, 3);
        }

        // ====================================================================
        // Helpers
        // ====================================================================

        private static bool IsArmOrHandZone(LH_ZoneHint zone)
        {
            return zone == LH_ZoneHint.ArmLeft
                || zone == LH_ZoneHint.ArmRight
                || zone == LH_ZoneHint.HandLeft
                || zone == LH_ZoneHint.HandRight;
        }

        private int FindSlashSlot()
        {
            for (int i = 0; i < _slashPaths.Length; i++)
            {
                if (!_slashPaths[i].Active) return i;
            }
            int idx = _slashPathWriteCursor % _slashPaths.Length;
            _slashPathWriteCursor = (idx + 1) % _slashPaths.Length;
            return idx;
        }

        private LH_Flags ResolveEms(LH_Flags requested)
        {
            if (!_config.EnableEmsHints && (requested & LH_Flags.PreferEms) != 0)
            {
                return (requested & ~LH_Flags.PreferEms) | LH_Flags.SuppressEms;
            }
            return requested;
        }

        private float ScaleEnergy(float raw)
        {
            float mult = _config.GlobalIntensity;
            if (float.IsNaN(mult) || float.IsInfinity(mult)) mult = 1.0f;
            mult = Clamp(mult, 0.25f, 2.0f);
            return Clamp(raw * mult, 0.01f, LH_IpcConstants.MaxEnergy);
        }

        private static float Lerp(float a, float b, float t) => a + (b - a) * Clamp(t, 0f, 1f);

        private static float Clamp(float v, float min, float max)
        {
            if (v < min) return min;
            if (v > max) return max;
            return v;
        }
    }
}
