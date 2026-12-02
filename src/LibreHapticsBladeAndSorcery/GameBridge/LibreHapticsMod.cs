using System;
using System.Collections.Generic;
using System.Diagnostics;
using LibreHaptics.BladeAndSorcery.Protocol;
using LibreHaptics.BladeAndSorcery.Spatial;
using LibreHaptics.BladeAndSorcery.Synthesis;
using ThunderRoad;
using ThunderRoad.Skill.SpellPower;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace LibreHaptics.BladeAndSorcery.GameBridge
{
    /// <summary>
    /// Official LibreHaptics ThunderScript entry point for Blade &amp; Sorcery (Nomad &amp; PCVR, 1.0 / 1.1 Rakta).
    /// Zero Harmony, zero background threads, clean bind/unbind across level transitions and creature possessions.
    /// </summary>
    public sealed class LibreHapticsMod : ThunderScript
    {
        public static readonly LhModConfig Config = new LhModConfig();

        private static LibreHapticsMod _instance;

        private LhUdpShmTransport _transport;
        private BasHapticSynthesizer _synth;
        private bool _eventsHooked;

        // Bound player creature references (always unbound cleanly before rebinding)
        private Creature _boundCreature;
        private RagdollHand _boundHandLeft;
        private RagdollHand _boundHandRight;
        private CollisionHandler _boundHandLeftCollision;
        private CollisionHandler _boundHandRightCollision;
        private SpellCaster _boundCasterLeft;
        private SpellCaster _boundCasterRight;
        private SpellTelekinesis _boundTkLeft;
        private SpellTelekinesis _boundTkRight;
        private Mana _boundMana;
        private Locomotion _boundLocomotion;
        private Locomotion _boundPlayerLocomotion;
        private WaterHandler _boundWaterHandler;
        private WaterHandler _boundPlayerWaterHandler;
        private CollisionHandler _boundFootLeftCollision;
        private CollisionHandler _boundFootRightCollision;

        // Track currently player-held items to cleanly detach CollisionHandler & Damager handlers
        private readonly List<Item> _boundHeldItems = new List<Item>(4);

        // Continuous state tracking (zero GC allocations per frame)
        private BowString _activeBowString;
        private float _lastBowPullRatio;
        private long _lastBowFullHoldMs = -10000L;
        private bool _wasInSlowMo;
        private bool _wasElectrocuted;
        private long _lastElectrocuteStatusPulseMs = -10000L;
        private bool _isAirborne;
        private long _airborneStartMs;
        private float _prevImbueEnergyLeft;
        private float _prevImbueEnergyRight;
        private Item _prevImbueItemLeft;
        private Item _prevImbueItemRight;
        private long _lastMeleeHitTimeLeftMs = -10000L;
        private long _lastMeleeHitTimeRightMs = -10000L;

        public override void ScriptLoaded(ModManager.ModData modData)
        {
            base.ScriptLoaded(modData);
            _instance = this;

            bool isAndroid = Application.platform == RuntimePlatform.Android;
            Func<string, int, IDatagramFallback> androidFallback = isAndroid
                ? (Func<string, int, IDatagramFallback>)((host, port) => new AndroidJavaUdpFallback(host, port))
                : null;

            // Allow LH_UDP_PORT env var to override the default port (19800) if user kept default in Mod Options
            int? initialPort = Config.UdpPort == LH_IpcConstants.DefaultUdpPort ? (int?)null : Config.UdpPort;
            string initialHost = string.Equals(Config.UdpHost, LH_IpcConstants.DefaultUdpHost, StringComparison.OrdinalIgnoreCase)
                ? null
                : Config.UdpHost;

            _transport = new LhUdpShmTransport(
                udpHost: initialHost,
                udpPort: initialPort,
                isAndroid: isAndroid,
                forceUdpOnly: false,
                customShmFilePath: null,
                androidFallbackFactory: androidFallback,
                logInfo: msg => Debug.Log(msg),
                logWarning: msg => Debug.LogWarning(msg));

            // Synchronize resolved host/port (in case LH_UDP_HOST / LH_UDP_PORT env vars were set)
            Config.UdpHost = _transport.UdpHost;
            Config.UdpPort = _transport.UdpPort;

            _synth = new BasHapticSynthesizer(_transport, Config);

            HookGlobalEvents();

            if (Player.currentCreature != null)
            {
                BindPlayerCreature(Player.currentCreature);
            }

            Debug.Log("[LibreHaptics] Loaded v" + (modData?.ModVersion ?? "1.0.0")
                + " | Platform=" + Application.platform
                + " | Transport=" + _transport.ActiveTransportDescription);
        }

        public override void ScriptUpdate()
        {
            base.ScriptUpdate();
            if (_synth == null || _transport == null || !Config.Enabled) return;

            Creature current = Player.currentCreature;
            if (current != _boundCreature)
            {
                if (current != null) BindPlayerCreature(current);
                else UnbindPlayerCreature();
            }

            if (_boundCreature == null) return;
            if (TimeManager.isPaused) return;

            long nowMs = GetMonotonicMs();
            bool isDead = _boundCreature.isKilled || _boundCreature.currentHealth <= 0f;

            // 1. Dynamic low-HP heartbeat
            _synth.TickHeartbeat(_boundCreature.currentHealth, _boundCreature.maxHealth, isDead, nowMs);

            // 2. Underwater resistance / drowning pulse
            _synth.TickUnderwater(_boundCreature.eyesUnderwater, isDead, nowMs);

            // 2b. Active Electrocute status safeguard (guarantees unmistakable electric jolts even if damage ticks are tiny/periodic)
            if (!isDead)
            {
                bool electrocuted = _boundCreature.HasStatus("Electrocute");
                if (electrocuted && (!_wasElectrocuted || nowMs - _lastElectrocuteStatusPulseMs >= 260L))
                {
                    _lastElectrocuteStatusPulseMs = nowMs;
                    var shockPoint = new TcsHitPoint(0f, 0.25f, 1.0f, LH_ZoneHint.Torso, false);
                    _synth.EmitPlayerDamage(in shockPoint, DamageKind.Lightning, 12f, _boundCreature.maxHealth, false, false, nowMs);
                }
                _wasElectrocuted = electrocuted;
            }
            else
            {
                _wasElectrocuted = false;
            }

            // 3. Track actual airborne state so wall bumps / steps never fake-trigger LandImpact
            Locomotion activeLoco = _boundPlayerLocomotion ?? _boundLocomotion;
            if (activeLoco != null)
            {
                if (!activeLoco.isGrounded)
                {
                    if (!_isAirborne)
                    {
                        _isAirborne = true;
                        _airborneStartMs = nowMs;
                    }
                }
                else
                {
                    _isAirborne = false;
                }
            }

            // 4. Focus / Slow-Motion transitions
            var smState = TimeManager.slowMotionState;
            bool inSlowMo = smState == TimeManager.SlowMotionState.Starting || smState == TimeManager.SlowMotionState.Running;
            if (inSlowMo != _wasInSlowMo)
            {
                _wasInSlowMo = inSlowMo;
                _synth.EmitFocusTransition(inSlowMo, nowMs);
            }

            if (isDead) return;

            // 5. Bow draw: delta-driven gentle tension while actively drawing (plus subtle hold cue near full draw)
            if (_activeBowString != null)
            {
                if (_activeBowString.isPulling && _activeBowString.currentPullRatio > 0.10f)
                {
                    float pull = _activeBowString.currentPullRatio;
                    if (pull >= _lastBowPullRatio + 0.07f)
                    {
                        if (_synth.TickBowDraw(pull, nowMs))
                        {
                            _lastBowPullRatio = pull;
                            _lastBowFullHoldMs = nowMs;
                        }
                    }
                    else if (pull < _lastBowPullRatio - 0.03f)
                    {
                        _lastBowPullRatio = pull;
                    }
                    else if (pull >= 0.85f && (nowMs - _lastBowFullHoldMs >= 420L))
                    {
                        if (_synth.TickBowDraw(pull * 0.65f, nowMs))
                        {
                            _lastBowFullHoldMs = nowMs;
                        }
                    }
                }
                else if (!_activeBowString.isPulling)
                {
                    _activeBowString = null;
                    _lastBowPullRatio = 0f;
                }
            }

            // 5. Magic: Spell Merge vs single-hand charge/spray + Telekinesis hold
            if (_boundMana != null && _boundMana.mergeActive && _boundMana.mergeInstance != null)
            {
                SpellElement mergeElem = ResolveMergeElement(_boundMana.mergeInstance);
                _synth.TickSpellMergeCharge(mergeElem, _boundMana.mergeInstance.currentCharge, nowMs);
            }
            else
            {
                PollSpellCaster(_boundCasterLeft, isLeft: true, nowMs);
                PollSpellCaster(_boundCasterRight, isLeft: false, nowMs);
            }

            PollTelekinesis(_boundTkLeft, isLeft: true, nowMs);
            PollTelekinesis(_boundTkRight, isLeft: false, nowMs);

            // 6. Weapon Imbue resonance while charging held weapon
            PollHeldImbue(_boundHandLeft, isLeft: true, ref _prevImbueItemLeft, ref _prevImbueEnergyLeft, nowMs);
            PollHeldImbue(_boundHandRight, isLeft: false, ref _prevImbueItemRight, ref _prevImbueEnergyRight, nowMs);
        }

        public override void ScriptDisable()
        {
            base.ScriptDisable();
            TeardownAll();
        }

        public override void ScriptUnload()
        {
            base.ScriptUnload();
            TeardownAll();
            if (_instance == this) _instance = null;
        }

        internal static void OnUdpPortChanged(int newPort)
        {
            if (_instance != null && _instance._transport != null)
            {
                _instance._transport.ReconfigureUdp(Config.UdpHost, newPort);
                Debug.Log("[LibreHaptics] Reconfigured UDP endpoint -> " + _instance._transport.ActiveTransportDescription);
            }
        }

        internal static void TriggerDiagnosticTestPulse()
        {
            if (_instance == null || _instance._synth == null || _instance._transport == null)
            {
                Debug.LogWarning("[LibreHaptics] Test pulse requested before ScriptLoaded completed.");
                return;
            }

            bool ok = _instance._synth.EmitTestPulse();
            Debug.Log("[LibreHaptics] Diagnostic TestPulse sent=" + ok
                + " | ActiveTransport=" + _instance._transport.ActiveTransportDescription
                + " | TotalPacketsSent=" + _instance._transport.PacketsSent
                + " | SendErrors=" + _instance._transport.SendErrors);
        }

        // ====================================================================
        // Global Event Registration & Clean Lifecycle Binding
        // ====================================================================

        private void HookGlobalEvents()
        {
            if (_eventsHooked) return;
            _eventsHooked = true;

            EventManager.onPossess += OnPossess;
            EventManager.onUnpossess += OnUnpossess;
            EventManager.onLevelLoad += OnLevelLoad;
            EventManager.onLevelUnload += OnLevelUnload;
            EventManager.onCreatureAttackParry += OnCreatureAttackParry;
            EventManager.onDeflect += OnDeflect;
            EventManager.onRagdollSliced += OnRagdollSliced;
            EventManager.OnBowDrawEvent += OnBowDraw;
            EventManager.OnBowReleaseEvent += OnBowRelease;
            EventManager.OnBowFireEvent += OnBowFire;
            EventManager.OnItemSnapEvent += OnHolderSnap;
            EventManager.OnItemUnsnapEvent += OnHolderUnsnap;
            EventManager.OnCreatureIgnite += OnCreatureIgnite;
            EventManager.onEdibleConsumed += OnEdibleConsumed;
            EventManager.onLiquidConsumed += OnLiquidConsumed;
            SpellTelekinesis.onTelekinesisRepelEvent += OnTelekinesisRepel;
            SpellTelekinesis.onTelekinesisPullEvent += OnTelekinesisPull;
        }

        private void UnhookGlobalEvents()
        {
            if (!_eventsHooked) return;
            _eventsHooked = false;

            EventManager.onPossess -= OnPossess;
            EventManager.onUnpossess -= OnUnpossess;
            EventManager.onLevelLoad -= OnLevelLoad;
            EventManager.onLevelUnload -= OnLevelUnload;
            EventManager.onCreatureAttackParry -= OnCreatureAttackParry;
            EventManager.onDeflect -= OnDeflect;
            EventManager.onRagdollSliced -= OnRagdollSliced;
            EventManager.OnBowDrawEvent -= OnBowDraw;
            EventManager.OnBowReleaseEvent -= OnBowRelease;
            EventManager.OnBowFireEvent -= OnBowFire;
            EventManager.OnItemSnapEvent -= OnHolderSnap;
            EventManager.OnItemUnsnapEvent -= OnHolderUnsnap;
            EventManager.OnCreatureIgnite -= OnCreatureIgnite;
            EventManager.onEdibleConsumed -= OnEdibleConsumed;
            EventManager.onLiquidConsumed -= OnLiquidConsumed;
            SpellTelekinesis.onTelekinesisRepelEvent -= OnTelekinesisRepel;
            SpellTelekinesis.onTelekinesisPullEvent -= OnTelekinesisPull;
        }

        private void TeardownAll()
        {
            UnbindPlayerCreature();
            UnhookGlobalEvents();
            try { _transport?.Dispose(); } catch { }
            _transport = null;
            _synth = null;
        }

        private void BindPlayerCreature(Creature creature)
        {
            // ALWAYS unbind previous creature first to guarantee zero duplicate subscriptions or leaks!
            UnbindPlayerCreature();

            if (creature == null) return;
            _boundCreature = creature;
            _synth?.ResetState();
            _wasInSlowMo = false;

            creature.OnDamageEvent += OnPlayerDamage;
            creature.OnKillEvent += OnPlayerKill;
            creature.OnHealEvent += OnPlayerHeal;

            // Hands
            _boundHandLeft = creature.handLeft;
            _boundHandRight = creature.handRight;
            BindHand(_boundHandLeft, ref _boundHandLeftCollision);
            BindHand(_boundHandRight, ref _boundHandRightCollision);

            // Already-grabbed items if any
            if (_boundHandLeft?.grabbedHandle?.item != null) BindHeldItem(_boundHandLeft.grabbedHandle.item);
            if (_boundHandRight?.grabbedHandle?.item != null) BindHeldItem(_boundHandRight.grabbedHandle.item);

            // Mana / SpellCasters / Telekinesis
            _boundMana = creature.mana;
            if (_boundMana != null)
            {
                _boundMana.OnMergeCastStep += OnMergeCastStep;
                _boundCasterLeft = _boundMana.casterLeft;
                _boundCasterRight = _boundMana.casterRight;
                BindCaster(_boundCasterLeft, ref _boundTkLeft);
                BindCaster(_boundCasterRight, ref _boundTkRight);
            }

            // Locomotion (creature + Player.local, deduplicated)
            _boundLocomotion = creature.locomotion;
            if (_boundLocomotion != null)
            {
                _boundLocomotion.OnGroundEvent += OnPlayerGround;
            }
            if (Player.local != null && Player.local.locomotion != null && Player.local.locomotion != _boundLocomotion)
            {
                _boundPlayerLocomotion = Player.local.locomotion;
                _boundPlayerLocomotion.OnGroundEvent += OnPlayerGround;
            }

            // WaterHandler (creature + Player.local, deduplicated)
            _boundWaterHandler = creature.waterHandler;
            if (_boundWaterHandler != null)
            {
                _boundWaterHandler.OnWaterEnter += OnPlayerWaterEnter;
            }
            if (Player.local != null && Player.local.waterHandler != null && Player.local.waterHandler != _boundWaterHandler)
            {
                _boundPlayerWaterHandler = Player.local.waterHandler;
                _boundPlayerWaterHandler.OnWaterEnter += OnPlayerWaterEnter;
            }

            // Feet for player kick impacts
            if (creature.footLeft != null && creature.footLeft.collisionHandler != null)
            {
                _boundFootLeftCollision = creature.footLeft.collisionHandler;
                _boundFootLeftCollision.OnCollisionStartEvent += OnPlayerFootCollision;
            }
            if (creature.footRight != null && creature.footRight.collisionHandler != null)
            {
                _boundFootRightCollision = creature.footRight.collisionHandler;
                _boundFootRightCollision.OnCollisionStartEvent += OnPlayerFootCollision;
            }
        }

        private void UnbindPlayerCreature()
        {
            UnbindAllHeldItems();
            _activeBowString = null;
            _lastBowPullRatio = 0f;
            _wasElectrocuted = false;
            _isAirborne = false;
            _prevImbueItemLeft = null;
            _prevImbueItemRight = null;
            _prevImbueEnergyLeft = 0f;
            _prevImbueEnergyRight = 0f;

            if (_boundFootLeftCollision != null)
            {
                _boundFootLeftCollision.OnCollisionStartEvent -= OnPlayerFootCollision;
                _boundFootLeftCollision = null;
            }
            if (_boundFootRightCollision != null)
            {
                _boundFootRightCollision.OnCollisionStartEvent -= OnPlayerFootCollision;
                _boundFootRightCollision = null;
            }

            if (_boundWaterHandler != null)
            {
                _boundWaterHandler.OnWaterEnter -= OnPlayerWaterEnter;
                _boundWaterHandler = null;
            }
            if (_boundPlayerWaterHandler != null)
            {
                _boundPlayerWaterHandler.OnWaterEnter -= OnPlayerWaterEnter;
                _boundPlayerWaterHandler = null;
            }

            if (_boundLocomotion != null)
            {
                _boundLocomotion.OnGroundEvent -= OnPlayerGround;
                _boundLocomotion = null;
            }
            if (_boundPlayerLocomotion != null)
            {
                _boundPlayerLocomotion.OnGroundEvent -= OnPlayerGround;
                _boundPlayerLocomotion = null;
            }

            UnbindCaster(ref _boundCasterLeft, ref _boundTkLeft);
            UnbindCaster(ref _boundCasterRight, ref _boundTkRight);

            if (_boundMana != null)
            {
                _boundMana.OnMergeCastStep -= OnMergeCastStep;
                _boundMana = null;
            }

            UnbindHand(ref _boundHandLeft, ref _boundHandLeftCollision);
            UnbindHand(ref _boundHandRight, ref _boundHandRightCollision);

            if (_boundCreature != null)
            {
                _boundCreature.OnDamageEvent -= OnPlayerDamage;
                _boundCreature.OnKillEvent -= OnPlayerKill;
                _boundCreature.OnHealEvent -= OnPlayerHeal;
                _boundCreature = null;
            }
        }

        private void BindHand(RagdollHand hand, ref CollisionHandler collisionField)
        {
            if (hand == null) return;
            hand.OnGrabEvent += OnPlayerHandGrab;
            hand.OnUnGrabEvent += OnPlayerHandUnGrab;
            hand.OnPunchHitEvent += OnPlayerPunchHit;

            if (hand.collisionHandler != null)
            {
                collisionField = hand.collisionHandler;
                collisionField.OnCollisionStartEvent += OnPlayerHandCollision;
            }
        }

        private void UnbindHand(ref RagdollHand hand, ref CollisionHandler collisionField)
        {
            if (collisionField != null)
            {
                collisionField.OnCollisionStartEvent -= OnPlayerHandCollision;
                collisionField = null;
            }
            if (hand != null)
            {
                hand.OnGrabEvent -= OnPlayerHandGrab;
                hand.OnUnGrabEvent -= OnPlayerHandUnGrab;
                hand.OnPunchHitEvent -= OnPlayerPunchHit;
                hand = null;
            }
        }

        private void BindCaster(SpellCaster caster, ref SpellTelekinesis tkField)
        {
            if (caster == null) return;
            caster.OnSpellCastStep += OnSpellCastStep;
            tkField = caster.telekinesis;
        }

        private void UnbindCaster(ref SpellCaster caster, ref SpellTelekinesis tkField)
        {
            tkField = null;
            if (caster != null)
            {
                caster.OnSpellCastStep -= OnSpellCastStep;
                caster = null;
            }
        }

        private void BindHeldItem(Item item)
        {
            if (item == null) return;
            for (int i = 0; i < _boundHeldItems.Count; i++)
            {
                if (_boundHeldItems[i] == item) return;
            }

            if (item.collisionHandlers != null)
            {
                for (int i = 0; i < item.collisionHandlers.Count; i++)
                {
                    CollisionHandler ch = item.collisionHandlers[i];
                    if (ch == null) continue;
                    ch.OnCollisionStartEvent += OnHeldItemCollision;
                    if (ch.damagers != null)
                    {
                        for (int d = 0; d < ch.damagers.Count; d++)
                        {
                            Damager dmg = ch.damagers[d];
                            if (dmg != null) dmg.OnUnpenetrateEvent += OnHeldItemUnpenetrate;
                        }
                    }
                }
            }

            _boundHeldItems.Add(item);
        }

        private void UnbindHeldItem(Item item)
        {
            if (item == null) return;

            if (item.collisionHandlers != null)
            {
                for (int i = 0; i < item.collisionHandlers.Count; i++)
                {
                    CollisionHandler ch = item.collisionHandlers[i];
                    if (ch == null) continue;
                    ch.OnCollisionStartEvent -= OnHeldItemCollision;
                    if (ch.damagers != null)
                    {
                        for (int d = 0; d < ch.damagers.Count; d++)
                        {
                            Damager dmg = ch.damagers[d];
                            if (dmg != null) dmg.OnUnpenetrateEvent -= OnHeldItemUnpenetrate;
                        }
                    }
                }
            }

            _boundHeldItems.Remove(item);
        }

        private void UnbindAllHeldItems()
        {
            for (int i = _boundHeldItems.Count - 1; i >= 0; i--)
            {
                UnbindHeldItem(_boundHeldItems[i]);
            }
            _boundHeldItems.Clear();
        }

        // ====================================================================
        // EventManager Callbacks
        // ====================================================================

        private void OnPossess(Creature creature, EventTime eventTime)
        {
            if (eventTime == EventTime.OnEnd && creature != null)
            {
                BindPlayerCreature(creature);
            }
        }

        private void OnUnpossess(Creature creature, EventTime eventTime)
        {
            if (eventTime == EventTime.OnStart)
            {
                UnbindPlayerCreature();
            }
        }

        private void OnLevelLoad(LevelData levelData, LevelData.Mode mode, EventTime eventTime)
        {
            if (eventTime == EventTime.OnStart)
            {
                UnbindPlayerCreature();
            }
            else if (eventTime == EventTime.OnEnd && Player.currentCreature != null)
            {
                BindPlayerCreature(Player.currentCreature);
            }
        }

        private void OnLevelUnload(LevelData levelData, LevelData.Mode mode, EventTime eventTime)
        {
            if (eventTime == EventTime.OnStart)
            {
                UnbindPlayerCreature();
            }
        }

        // ====================================================================
        // 1. Player Damage & Death
        // ====================================================================

        private void OnPlayerDamage(CollisionInstance ci, EventTime eventTime)
        {
            if (eventTime != EventTime.OnEnd || _synth == null || _boundCreature == null || ci == null) return;
            if (ci.ignoreDamage) return;

            DamageKind kind = ClassifyDamageKind(ci);
            float dmg = ci.damageStruct.damage;
            float minDmg = (kind == DamageKind.Lightning || kind == DamageKind.Fire) ? 0.1f : 0.5f;
            if (dmg < minDmg) return;

            // Ignore self-ragdoll micro-scrapes (but allow elemental Lightning/Fire status damage)
            if (kind != DamageKind.Lightning && kind != DamageKind.Fire
                && ci.sourceColliderGroup?.collisionHandler?.ragdollPart?.ragdoll?.creature == _boundCreature)
            {
                return;
            }

            UnityMathExtensions.GetPlayerTorsoFrame(_boundCreature, out Vec3 torsoCenter, out Vec3 playerForward, out float torsoHalfHeight);

            Vector3 worldHitPos = ci.contactPoint;
            if (worldHitPos.sqrMagnitude < 1e-6f)
            {
                // Fallback to source entity / weapon / caster position when contactPoint is unset (e.g. AoE/status)
                if (ci.sourceColliderGroup != null)
                {
                    worldHitPos = ci.sourceColliderGroup.transform.position;
                }
                else if (ci.SourceEntity != null)
                {
                    worldHitPos = ci.SourceEntity.Center;
                }
                else
                {
                    worldHitPos = new Vector3(torsoCenter.X + playerForward.X, torsoCenter.Y, torsoCenter.Z + playerForward.Z);
                }
            }

            BodyPartKind bodyPart = UnityMathExtensions.MapBodyPart(ci.damageStruct.hitRagdollPart);
            TcsHitPoint projected = TcsProjector.ProjectHit(
                UnityMathExtensions.ToVec3(worldHitPos) - torsoCenter,
                playerForward,
                bodyPart,
                torsoHalfHeight);

            bool deepThroughTorso = kind == DamageKind.Pierce
                && ci.damageStruct.penetration != DamageStruct.Penetration.None
                && (ci.damageStruct.penetrationDeepReached
                    || ci.damageStruct.exitOnMaxDepth
                    || ci.damageStruct.penetrationDepth >= 0.14f);

            bool massiveShockwave = ci.damageStruct.pushLevel >= 3 || dmg >= 30f;

            _synth.EmitPlayerDamage(
                in projected,
                kind,
                dmg,
                _boundCreature.maxHealth,
                deepThroughTorso,
                massiveShockwave,
                GetMonotonicMs());
        }

        private void OnPlayerKill(CollisionInstance ci, EventTime eventTime)
        {
            if (eventTime != EventTime.OnEnd || _synth == null) return;
            _synth.EmitPlayerDeath();
        }

        private void OnCreatureIgnite(Creature creature)
        {
            if (_synth == null || _boundCreature == null || creature != _boundCreature) return;
            var frontChest = new TcsHitPoint(0f, 0.15f, 1.0f, LH_ZoneHint.Torso, false);
            _synth.EmitPlayerDamage(in frontChest, DamageKind.Fire, 10f, _boundCreature.maxHealth, false, false, GetMonotonicMs());
        }

        private DamageKind ClassifyDamageKind(CollisionInstance ci)
        {
            switch (ci.damageStruct.damageType)
            {
                case DamageType.Slash: return DamageKind.Slash;
                case DamageType.Pierce: return DamageKind.Pierce;
                case DamageType.Blunt: return DamageKind.Blunt;
                case DamageType.Lightning: return DamageKind.Lightning;
                case DamageType.Fire: return DamageKind.Fire;
                case DamageType.Energy:
                {
                    string spellId = ci.casterHand?.spellInstance?.id;
                    SpellElement elem = BasHapticSynthesizer.ClassifySpellElement(spellId);
                    if (elem == SpellElement.Lightning) return DamageKind.Lightning;
                    if (elem == SpellElement.Fire) return DamageKind.Fire;
                    return DamageKind.Gravity;
                }
                default:
                {
                    if (_boundCreature != null)
                    {
                        if (_boundCreature.IsBurning) return DamageKind.Fire;
                        if (_boundCreature.HasStatus("Electrocute")) return DamageKind.Lightning;
                    }
                    return DamageKind.Blunt;
                }
            }
        }

        // ====================================================================
        // 2. Melee, Parry, Shield Block, Punch, Kick, Dismember, Unstick
        // ====================================================================

        private void OnHeldItemCollision(CollisionInstance ci)
        {
            if (_synth == null || _boundCreature == null || ci == null) return;

            Item sourceItem = ci.sourceColliderGroup?.collisionHandler?.item;
            Item heldItem = sourceItem;
            HandMask hands = GetPlayerHoldingHands(heldItem);
            bool heldIsSource = true;

            if (hands == HandMask.None)
            {
                heldItem = ci.targetColliderGroup?.collisionHandler?.item;
                hands = GetPlayerHoldingHands(heldItem);
                heldIsSource = false;
            }

            if (hands == HandMask.None || heldItem == null) return;

            ColliderGroup otherGroup = heldIsSource ? ci.targetColliderGroup : ci.sourceColliderGroup;
            MaterialData otherMaterial = heldIsSource ? ci.targetMaterial : ci.sourceMaterial;

            // Ignore self-collisions with the player's own ragdoll
            Creature otherCreature = otherGroup?.collisionHandler?.ragdollPart?.ragdoll?.creature;
            if (otherCreature == _boundCreature) return;

            float speed = ci.impactVelocity.magnitude;
            long nowMs = GetMonotonicMs();

            // Distinguish static world geometry (walls/floors/pillars) from enemies/weapons/props/breakables
            bool isStaticWorld = otherGroup == null || otherGroup.collisionHandler == null;

            // Check if this held item is a Shield receiving an attack or colliding solidly with an enemy/weapon
            bool isShield = heldItem.data != null && heldItem.data.type == ItemData.Type.Shield;
            if (isShield && !isStaticWorld && speed >= BasHapticSynthesizer.MinMeleeImpactSpeed)
            {
                bool hitByWeaponOrEnemy = otherGroup.collisionHandler.isItem
                    || (otherCreature != null && otherCreature != _boundCreature);
                if (hitByWeaponOrEnemy)
                {
                    _synth.EmitParryOrShieldBlock(hands, isShield: true, impactSpeed: speed, nowMs);
                    return;
                }
            }

            bool isMetal = !isStaticWorld && IsMetalCollision(otherMaterial, otherGroup, ci);
            if (_synth.EmitMeleeHit(hands, speed, isMetal, nowMs, isStaticWorld))
            {
                if (!isStaticWorld)
                {
                    if (hands == HandMask.Left || hands == HandMask.Both) _lastMeleeHitTimeLeftMs = nowMs;
                    if (hands == HandMask.Right || hands == HandMask.Both) _lastMeleeHitTimeRightMs = nowMs;
                }
            }
        }

        private void OnHeldItemUnpenetrate(Damager damager, CollisionInstance collision, bool wentThrough, EventTime eventTime)
        {
            if (eventTime != EventTime.OnEnd || _synth == null || _boundCreature == null || damager == null) return;
            Item item = damager.collisionHandler?.item;
            if (item == null) return;

            HandMask hands = GetPlayerHoldingHands(item);
            if (hands == HandMask.None) return;

            _synth.EmitWeaponUnstick(hands, GetMonotonicMs());
        }

        private void OnCreatureAttackParry(
            Creature parriedCreature,
            Item parriedItem,
            Creature parryingCreature,
            Item parryingItem,
            CollisionInstance ci)
        {
            if (_synth == null || _boundCreature == null || parryingCreature != _boundCreature) return;

            HandMask hands = parryingItem != null ? GetPlayerHoldingHands(parryingItem) : HandMask.Right;
            if (hands == HandMask.None) hands = HandMask.Right;

            bool isShield = parryingItem?.data != null && parryingItem.data.type == ItemData.Type.Shield;
            float speed = ci != null ? ci.impactVelocity.magnitude : 4.5f;
            _synth.EmitParryOrShieldBlock(hands, isShield, speed, GetMonotonicMs());
        }

        private void OnDeflect(Creature source, Item item, Creature target)
        {
            if (_synth == null || _boundCreature == null || target != _boundCreature) return;
            HandMask hands = item != null ? GetPlayerHoldingHands(item) : HandMask.Right;
            if (hands == HandMask.None) hands = HandMask.Right;
            bool isShield = item?.data != null && item.data.type == ItemData.Type.Shield;
            _synth.EmitParryOrShieldBlock(hands, isShield, 4.5f, GetMonotonicMs());
        }

        private void OnRagdollSliced(RagdollPart part, EventTime eventTime)
        {
            if (eventTime != EventTime.OnEnd || _synth == null || _boundCreature == null || part == null) return;
            Creature victim = part.ragdoll?.creature;
            if (victim == null || victim == _boundCreature) return;

            long nowMs = GetMonotonicMs();
            HandMask hands = HandMask.None;

            // Check victim's last damage source first
            Item weapon = victim.lastDamage?.sourceColliderGroup?.collisionHandler?.item;
            if (weapon != null)
            {
                hands = GetPlayerHoldingHands(weapon);
            }

            // Fallback: use recently-striking player hand(s) within 250 ms
            if (hands == HandMask.None)
            {
                bool recentLeft = (nowMs - _lastMeleeHitTimeLeftMs) <= 250L;
                bool recentRight = (nowMs - _lastMeleeHitTimeRightMs) <= 250L;
                if (recentLeft && recentRight) hands = HandMask.Both;
                else if (recentLeft) hands = HandMask.Left;
                else if (recentRight) hands = HandMask.Right;
            }

            if (hands != HandMask.None)
            {
                _synth.EmitMeleeDismember(hands, nowMs);
            }
        }

        private void OnPlayerPunchHit(RagdollHand hand, CollisionInstance hit, bool fist)
        {
            if (_synth == null || _boundCreature == null || hand == null || hit == null) return;
            if (hand.creature != _boundCreature) return;
            if (hit.targetColliderGroup?.collisionHandler?.ragdollPart?.ragdoll?.creature == _boundCreature) return;

            // Ignore punching/brushing static walls; trigger on creatures, items, or breakables
            bool hitEntity = hit.targetColliderGroup?.collisionHandler?.isRagdollPart == true
                          || hit.targetColliderGroup?.collisionHandler?.isItem == true
                          || hit.targetColliderGroup?.collisionHandler?.isBreakable == true;
            if (!hitEntity) return;

            bool isLeft = hand.side == Side.Left;
            _synth.EmitPunchHit(isLeft, hit.impactVelocity.magnitude, GetMonotonicMs());
        }

        private void OnPlayerHandCollision(CollisionInstance ci)
        {
            if (_synth == null || _boundCreature == null || ci == null) return;

            RagdollHand hand = ci.sourceColliderGroup?.collisionHandler?.ragdollPart as RagdollHand;
            if (hand == null || hand.creature != _boundCreature) return;
            if (hand.grabbedHandle != null) return; // Holding an item — handled by OnHeldItemCollision
            if (ci.targetColliderGroup?.collisionHandler?.ragdollPart?.ragdoll?.creature == _boundCreature) return;

            // Only emit unarmed collision punch when hitting a creature or physical item (not gentle wall touches)
            bool hitEntity = ci.targetColliderGroup?.collisionHandler?.isRagdollPart == true
                          || ci.targetColliderGroup?.collisionHandler?.isItem == true;
            if (!hitEntity) return;

            _synth.EmitPunchHit(hand.side == Side.Left, ci.impactVelocity.magnitude, GetMonotonicMs());
        }

        private void OnPlayerFootCollision(CollisionInstance ci)
        {
            if (_synth == null || _boundCreature == null || ci == null) return;
            if (ci.targetColliderGroup?.collisionHandler?.ragdollPart?.ragdoll?.creature == _boundCreature) return;

            // Filter out terrain walking steps: require enemy ragdoll or physics item/breakable
            bool hitTarget = ci.targetColliderGroup?.collisionHandler?.isRagdollPart == true
                          || ci.targetColliderGroup?.collisionHandler?.isItem == true
                          || ci.targetColliderGroup?.collisionHandler?.isBreakable == true;
            if (!hitTarget) return;

            _synth.EmitKickHit(ci.impactVelocity.magnitude, GetMonotonicMs());
        }

        // ====================================================================
        // 3. Archery (Bow)
        // ====================================================================

        private void OnBowDraw(Creature creature, BowString bowString)
        {
            if (_boundCreature != null && creature == _boundCreature)
            {
                _activeBowString = bowString;
                _lastBowPullRatio = bowString != null ? bowString.currentPullRatio : 0f;
            }
        }

        private void OnBowRelease(Creature creature, BowString bowString)
        {
            if (_boundCreature != null && creature == _boundCreature && _activeBowString == bowString)
            {
                _activeBowString = null;
                _lastBowPullRatio = 0f;
            }
        }

        private void OnBowFire(RagdollHand hand, BowString bowString, Item arrow)
        {
            if (_synth == null || _boundCreature == null || hand == null) return;
            if (hand.creature != _boundCreature) return;

            _activeBowString = null;
            _lastBowPullRatio = 0f;

            // Determine which hand holds the bow vs the bowstring
            bool bowHandIsLeft = hand.side == Side.Right;
            if (bowString?.item != null)
            {
                HandMask bowHands = GetPlayerHoldingHands(bowString.item);
                if (bowHands == HandMask.Left) bowHandIsLeft = true;
                else if (bowHands == HandMask.Right) bowHandIsLeft = false;
            }

            float pull = bowString != null ? Mathf.Max(bowString.releasePullRatio, bowString.currentPullRatio) : 0.75f;
            _synth.EmitBowRelease(bowHandIsLeft, pull);
        }

        // ====================================================================
        // 4. Magic, Merge, Telekinesis & Imbue
        // ====================================================================

        private void OnSpellCastStep(SpellCastData spell, SpellCaster.CastStep step)
        {
            if (_synth == null || _boundCreature == null || spell == null) return;

            if (step != SpellCaster.CastStep.ChargeThrow && step != SpellCaster.CastStep.SprayStart)
            {
                return;
            }

            bool isLeft = _boundCasterLeft != null && _boundCasterLeft.spellInstance == spell;
            bool isRight = _boundCasterRight != null && _boundCasterRight.spellInstance == spell;
            if (!isLeft && !isRight) return;

            SpellCaster caster = isLeft ? _boundCasterLeft : _boundCasterRight;
            SpellElement elem = BasHapticSynthesizer.ClassifySpellElement(spell.id);
            float charge = caster != null ? caster.ChargeRatio : 0.85f;
            _synth.EmitSpellCast(isLeft, elem, charge);
        }

        private void OnMergeCastStep(SpellMergeData merge, Mana.CastStep step)
        {
            if (_synth == null || merge == null) return;
            if (step == Mana.CastStep.MergeFireStart || step == Mana.CastStep.MergeCharged)
            {
                _synth.EmitSpellMergeCast(ResolveMergeElement(merge));
            }
        }

        private void OnTelekinesisRepel(SpellCaster caster, SpellTelekinesis tk, Side side, Handle handle, EventTime eventTime)
        {
            if (eventTime != EventTime.OnStart || _synth == null || _boundCreature == null) return;
            if (caster?.mana?.creature != _boundCreature) return;
            _synth.EmitTelekinesisImpulse(side == Side.Left, isPush: true);
        }

        private void OnTelekinesisPull(SpellCaster caster, SpellTelekinesis tk, Side side, Handle handle, EventTime eventTime)
        {
            if (eventTime != EventTime.OnStart || _synth == null || _boundCreature == null) return;
            if (caster?.mana?.creature != _boundCreature) return;
            _synth.EmitTelekinesisImpulse(side == Side.Left, isPush: false);
        }

        private void PollSpellCaster(SpellCaster caster, bool isLeft, long nowMs)
        {
            if (caster == null || !caster.isFiring || caster.isMerging || caster.spellInstance == null) return;

            float charge = caster.ChargeRatio;
            if (charge <= 0.04f && !caster.isSpraying) return;

            SpellElement elem = BasHapticSynthesizer.ClassifySpellElement(caster.spellInstance.id);
            _synth.TickSpellCharge(isLeft, elem, charge, caster.isSpraying, nowMs);
        }

        private void PollTelekinesis(SpellTelekinesis tk, bool isLeft, long nowMs)
        {
            if (tk == null || tk.catchedHandle == null) return;
            float mass = 2.0f;
            if (tk.catchedHandle.physicBody != null) mass = tk.catchedHandle.physicBody.mass;
            else if (tk.catchedHandle.item?.physicBody != null) mass = tk.catchedHandle.item.physicBody.mass;
            _synth.TickTelekinesisHold(isLeft, mass, nowMs);
        }

        private void PollHeldImbue(
            RagdollHand hand,
            bool isLeft,
            ref Item prevItem,
            ref float prevEnergy,
            long nowMs)
        {
            Item held = hand?.grabbedHandle?.item;
            if (held == null || held.imbues == null || held.imbues.Count == 0)
            {
                prevItem = null;
                prevEnergy = 0f;
                return;
            }

            float totalEnergy = 0f;
            float maxRatio = 0f;
            SpellElement elem = SpellElement.Generic;

            for (int i = 0; i < held.imbues.Count; i++)
            {
                Imbue imb = held.imbues[i];
                if (imb == null) continue;
                totalEnergy += imb.energy;
                if (imb.EnergyRatio > maxRatio)
                {
                    maxRatio = imb.EnergyRatio;
                    if (imb.spellCastBase != null)
                    {
                        elem = BasHapticSynthesizer.ClassifySpellElement(imb.spellCastBase.id);
                    }
                }
            }

            if (held == prevItem && totalEnergy > prevEnergy + 0.35f)
            {
                _synth.TickWeaponImbue(isLeft, elem, maxRatio, nowMs);
            }

            prevItem = held;
            prevEnergy = totalEnergy;
        }

        private static SpellElement ResolveMergeElement(SpellMergeData merge)
        {
            if (merge == null) return SpellElement.Generic;
            SpellElement elem = BasHapticSynthesizer.ClassifySpellElement(merge.id);
            if (elem != SpellElement.Generic) return elem;
            elem = BasHapticSynthesizer.ClassifySpellElement(merge.leftSpellId);
            if (elem != SpellElement.Generic) return elem;
            return BasHapticSynthesizer.ClassifySpellElement(merge.rightSpellId);
        }

        // ====================================================================
        // 5. Holsters, Grab, Heal, Landing, Water
        // ====================================================================

        private void OnHolderSnap(Holder holder)
        {
            if (_synth == null || _boundCreature == null || holder == null || holder.creature != _boundCreature) return;
            HolsterSlotKind slot = UnityMathExtensions.MapHolsterSlot(holder, _boundCreature);
            _synth.EmitHolster(slot, isSnapping: true, GetMonotonicMs());
        }

        private void OnHolderUnsnap(Holder holder)
        {
            if (_synth == null || _boundCreature == null || holder == null || holder.creature != _boundCreature) return;
            HolsterSlotKind slot = UnityMathExtensions.MapHolsterSlot(holder, _boundCreature);
            _synth.EmitHolster(slot, isSnapping: false, GetMonotonicMs());
        }

        private void OnPlayerHandGrab(Side side, Handle handle, float axisPosition, HandlePose orientation, EventTime eventTime)
        {
            if (eventTime != EventTime.OnEnd || _synth == null) return;
            if (handle?.item != null)
            {
                BindHeldItem(handle.item);
            }
            _synth.EmitGrab(side == Side.Left, GetMonotonicMs());
        }

        private void OnPlayerHandUnGrab(Side side, Handle handle, bool throwing, EventTime eventTime)
        {
            if (eventTime != EventTime.OnEnd) return;
            Item item = handle?.item;
            if (item != null && GetPlayerHoldingHands(item) == HandMask.None)
            {
                UnbindHeldItem(item);
            }
        }

        private void OnPlayerHeal(float heal, Creature healer, EventTime eventTime)
        {
            if (eventTime != EventTime.OnEnd || _synth == null) return;
            _synth.EmitHeal(heal, GetMonotonicMs());
        }

        private void OnEdibleConsumed(Item edible, Creature consumer, EventTime eventTime)
        {
            if (eventTime != EventTime.OnEnd || _synth == null || _boundCreature == null || consumer != _boundCreature) return;
            _synth.EmitHeal(12f, GetMonotonicMs());
        }

        private void OnLiquidConsumed(LiquidContainer liquidContainer, Creature consumer, EventTime eventTime)
        {
            if (eventTime != EventTime.OnEnd || _synth == null || _boundCreature == null || consumer != _boundCreature) return;
            _synth.EmitHeal(18f, GetMonotonicMs());
        }

        private void OnPlayerGround(Locomotion locomotion, Vector3 groundPoint, Vector3 velocity, Collider groundCollider)
        {
            if (_synth == null || groundCollider == null) return;

            long nowMs = GetMonotonicMs();
            bool wasTrulyAirborne = _isAirborne && (nowMs - _airborneStartMs >= 220L);
            _isAirborne = false;

            if (!wasTrulyAirborne) return;

            // Strictly downward impact velocity only (never upward/horizontal wall bumps!)
            float downSpeed = -velocity.y;
            if (downSpeed < BasHapticSynthesizer.MinLandingSpeed) return;

            _synth.EmitLandImpact(downSpeed, nowMs);
        }

        private void OnPlayerWaterEnter()
        {
            if (_synth == null || _boundCreature == null) return;
            float speed = _boundLocomotion != null ? _boundLocomotion.velocity.magnitude : 3.0f;
            _synth.EmitWaterSplash(speed, GetMonotonicMs());
        }

        // ====================================================================
        // Helpers (Zero-Allocation)
        // ====================================================================

        private HandMask GetPlayerHoldingHands(Item item)
        {
            if (item == null || _boundCreature == null || item.handlers == null) return HandMask.None;
            bool left = false;
            bool right = false;
            for (int i = 0; i < item.handlers.Count; i++)
            {
                RagdollHand h = item.handlers[i];
                if (h == null || h.creature != _boundCreature) continue;
                if (h.side == Side.Left) left = true;
                else if (h.side == Side.Right) right = true;
            }
            if (left && right) return HandMask.Both;
            if (left) return HandMask.Left;
            if (right) return HandMask.Right;
            return HandMask.None;
        }

        private static bool IsMetalCollision(MaterialData otherMaterial, ColliderGroup otherGroup, CollisionInstance ci)
        {
            if (otherMaterial != null)
            {
                if (otherMaterial.isMetal) return true;
                string mid = otherMaterial.id;
                if (!string.IsNullOrEmpty(mid)
                    && (mid.IndexOf("Metal", StringComparison.OrdinalIgnoreCase) >= 0
                        || mid.IndexOf("Plate", StringComparison.OrdinalIgnoreCase) >= 0
                        || mid.IndexOf("Blade", StringComparison.OrdinalIgnoreCase) >= 0
                        || mid.IndexOf("Armor", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    return true;
                }
            }
            if (otherGroup != null && otherGroup.isMetal) return true;
            if (ci.damageStruct.hitRagdollPart != null && ci.damageStruct.hitRagdollPart.hasMetalArmor) return true;
            return false;
        }

        private static long GetMonotonicMs()
        {
            return (Stopwatch.GetTimestamp() * 1000L) / Stopwatch.Frequency;
        }
    }
}
