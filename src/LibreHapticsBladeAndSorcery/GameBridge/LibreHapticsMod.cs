using System;
using System.Collections.Generic;
using System.Diagnostics;
using LibreHaptics.BladeAndSorcery.Protocol;
using LibreHaptics.BladeAndSorcery.Spatial;
using LibreHaptics.BladeAndSorcery.Synthesis;
using ThunderRoad;
using ThunderRoad.Skill.Spell;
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

        // Track spawned NPC mages & their Gravity spells so zero-damage Gravity pushes still trigger 3D shockwaves
        private readonly List<Mana> _boundNpcManas = new List<Mana>(16);
        private readonly List<SpellCastGravity> _boundNpcGravitySpells = new List<SpellCastGravity>(16);

        // Continuous state tracking (zero GC allocations per frame)
        private BowString _activeBowString;
        private float _lastBowPullRatio;
        private long _lastBowFullHoldMs = -10000L;
        private bool _wasInSlowMo;
        private bool _wasElectrocuted;
        private long _lastElectrocuteStatusPulseMs = -10000L;
        private bool _wasFloating;
        private float _lastSeenGravityPushTime = -1f;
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
            _transport.SendSetActiveGame(EffectTags.GameId);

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
            if (TimeManager.isPaused)
            {
                _synth.StopAllSustained();
                return;
            }

            long nowMs = GetMonotonicMs();
            bool isDead = _boundCreature.isKilled || _boundCreature.currentHealth <= 0f;

            // 0. Advance active multi-step torso slash trajectories and expire idle sustained loops
            _synth.TickSustainedExpiry(nowMs);
            if (!isDead)
            {
                _synth.TickPendingPaths(nowMs);
            }

            // 1. Dynamic low-HP heartbeat
            _synth.TickHeartbeat(_boundCreature.currentHealth, _boundCreature.maxHealth, isDead, nowMs);

            // 2. Underwater resistance / drowning pulse
            _synth.TickUnderwater(_boundCreature.eyesUnderwater, isDead, nowMs);

            // 2b. Active Electrocute & Gravity Push / Floating detection (zero-HP-damage elemental shocks)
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

                // Gravity Push variable check (written by SpellCastGravity / Staff Slam / Golem Gravity Push)
                if (_boundCreature.TryGetVariable(SpellCastGravity.LastPushTimeVariable, out float gravPushTime)
                    && gravPushTime > _lastSeenGravityPushTime + 0.01f)
                {
                    _lastSeenGravityPushTime = gravPushTime;
                    if (_boundCreature.TryGetVariable(SpellCastGravity.LastPushDirection, out Vector3 pushDir) && pushDir.sqrMagnitude > 1e-4f)
                    {
                        EmitDirectionalGravityPush(-pushDir, 22f, nowMs);
                    }
                    else
                    {
                        var centerHit = new TcsHitPoint(0f, 0.10f, 0.0f, LH_ZoneHint.Torso, false);
                        _synth.EmitPlayerDamage(in centerHit, DamageKind.Gravity, 22f, _boundCreature.maxHealth, false, false, nowMs);
                    }
                }

                // Gravity Floating status rising edge (e.g. Gravity Merge Bubble / Gravity push status)
                bool floating = _boundCreature.HasStatus("Floating");
                if (floating && !_wasFloating)
                {
                    var centerHit = new TcsHitPoint(0f, 0.10f, 0.0f, LH_ZoneHint.Torso, false);
                    _synth.EmitPlayerDamage(in centerHit, DamageKind.Gravity, 20f, _boundCreature.maxHealth, false, false, nowMs);
                }
                _wasFloating = floating;
            }
            else
            {
                _wasElectrocuted = false;
                _wasFloating = false;
            }

            // 3. Track actual airborne state so wall bumps / steps never fake-trigger LandImpact
            Locomotion activeLoco = _boundPlayerLocomotion != null ? _boundPlayerLocomotion : _boundLocomotion;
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
            EventManager.onCreatureSpawn += OnNpcCreatureSpawn;
            EventManager.onCreatureDespawn += OnNpcCreatureDespawn;
            EventManager.OnSpellUsed += OnAnySpellUsed;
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
            EventManager.onCreatureSpawn -= OnNpcCreatureSpawn;
            EventManager.onCreatureDespawn -= OnNpcCreatureDespawn;
            EventManager.OnSpellUsed -= OnAnySpellUsed;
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
            Item leftHeldInit = GetHeldItem(_boundHandLeft);
            if (leftHeldInit != null) BindHeldItem(leftHeldInit);
            Item rightHeldInit = GetHeldItem(_boundHandRight);
            if (rightHeldInit != null) BindHeldItem(rightHeldInit);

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

            // Initialize LastPushTime baseline so an existing timestamp doesn't trigger spuriously on bind
            if (creature.TryGetVariable(SpellCastGravity.LastPushTimeVariable, out float existingPushTime))
            {
                _lastSeenGravityPushTime = existingPushTime;
            }
            else
            {
                _lastSeenGravityPushTime = -1f;
            }

            // Bind any already-active NPC mages for direct Gravity Push detection
            BindAllActiveNpcMages();
        }

        private void UnbindPlayerCreature()
        {
            UnbindAllHeldItems();
            UnbindAllNpcMages();
            _activeBowString = null;
            _lastBowPullRatio = 0f;
            _wasElectrocuted = false;
            _wasFloating = false;
            _lastSeenGravityPushTime = -1f;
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
            else if (eventTime == EventTime.OnEnd)
            {
                _transport?.SendSetActiveGame(EffectTags.GameId);
                if (Player.currentCreature != null)
                {
                    BindPlayerCreature(Player.currentCreature);
                }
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
            bool isArrow = IsArrowOrBolt(ci);
            if (isArrow && kind != DamageKind.Fire && kind != DamageKind.Lightning)
            {
                kind = DamageKind.Pierce;
            }

            float dmg = ci.damageStruct.damage;
            float minDmg = (kind == DamageKind.Lightning || kind == DamageKind.Fire || isArrow) ? 0.1f : 0.5f;
            if (dmg < minDmg) return;

            // Ignore self-ragdoll micro-scrapes (but allow elemental Lightning/Fire status damage)
            if (kind != DamageKind.Lightning && kind != DamageKind.Fire
                && GetCreature(ci.sourceColliderGroup) == _boundCreature)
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

            // Arrows embed in the torso and do NOT exit out the back; only true through-body sword/spear skewers emit PierceExit
            bool deepThroughTorso = kind == DamageKind.Pierce
                && !isArrow
                && ci.damageStruct.penetration != DamageStruct.Penetration.None
                && (ci.damageStruct.penetration == DamageStruct.Penetration.Skewer
                    || (ci.damageStruct.exitOnMaxDepth && ci.damageStruct.penetrationDeepReached)
                    || ci.damageStruct.penetrationDepthReached >= 0.28f);

            bool massiveShockwave = ci.damageStruct.pushLevel >= 3 || dmg >= 30f;

            // Project real blade sweep direction onto torso tangent cylinder for moving Slash Path
            float slashDirAz = 0f;
            float slashDirY = 0f;
            bool hasSlashDir = false;
            if (kind == DamageKind.Slash && projected.ZoneHint == LH_ZoneHint.Torso)
            {
                TcsProjector.ProjectSlashTangent(
                    in projected,
                    UnityMathExtensions.ToVec3(ci.impactVelocity),
                    playerForward,
                    out slashDirAz,
                    out slashDirY);
                hasSlashDir = true;
            }

            _synth.EmitPlayerDamage(
                in projected,
                kind,
                dmg,
                _boundCreature.maxHealth,
                deepThroughTorso,
                massiveShockwave,
                GetMonotonicMs(),
                isArrowOrBolt: isArrow,
                slashDirAzimuth: slashDirAz,
                slashDirY: slashDirY,
                hasSlashDirection: hasSlashDir);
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
                    string spellId = (ci.casterHand != null && ci.casterHand.spellInstance != null) ? ci.casterHand.spellInstance.id : null;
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

            Item sourceItem = GetItem(ci.sourceColliderGroup);
            Item heldItem = sourceItem;
            HandMask hands = GetPlayerHoldingHands(heldItem);
            bool heldIsSource = true;

            if (hands == HandMask.None)
            {
                heldItem = GetItem(ci.targetColliderGroup);
                hands = GetPlayerHoldingHands(heldItem);
                heldIsSource = false;
            }

            if (hands == HandMask.None || heldItem == null) return;

            ColliderGroup otherGroup = heldIsSource ? ci.targetColliderGroup : ci.sourceColliderGroup;
            MaterialData otherMaterial = heldIsSource ? ci.targetMaterial : ci.sourceMaterial;

            // Ignore self-collisions with the player's own ragdoll
            Creature otherCreature = GetCreature(otherGroup);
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
            ClassifyHeldMeleeWeapon(heldItem, hands, ci, out MeleeWeaponClass weaponClass, out bool isBlunt);
            if (_synth.EmitMeleeHit(hands, speed, isMetal, nowMs, isStaticWorld, weaponClass, isBlunt))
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
            Item item = damager.collisionHandler != null ? damager.collisionHandler.item : null;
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

            bool isShield = parryingItem != null && parryingItem.data != null && parryingItem.data.type == ItemData.Type.Shield;
            float speed = ci != null ? ci.impactVelocity.magnitude : 4.5f;
            _synth.EmitParryOrShieldBlock(hands, isShield, speed, GetMonotonicMs());
        }

        private void OnDeflect(Creature source, Item item, Creature target)
        {
            if (_synth == null || _boundCreature == null || target != _boundCreature) return;
            HandMask hands = item != null ? GetPlayerHoldingHands(item) : HandMask.Right;
            if (hands == HandMask.None) hands = HandMask.Right;
            bool isShield = item != null && item.data != null && item.data.type == ItemData.Type.Shield;
            _synth.EmitParryOrShieldBlock(hands, isShield, 4.5f, GetMonotonicMs());
        }

        private void OnRagdollSliced(RagdollPart part, EventTime eventTime)
        {
            if (eventTime != EventTime.OnEnd || _synth == null || _boundCreature == null || part == null) return;
            Creature victim = part.ragdoll != null ? part.ragdoll.creature : null;
            if (victim == null || victim == _boundCreature) return;

            long nowMs = GetMonotonicMs();
            HandMask hands = HandMask.None;

            // Check victim's last damage source first
            Item weapon = victim.lastDamage != null ? GetItem(victim.lastDamage.sourceColliderGroup) : null;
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
            if (GetCreature(hit.targetColliderGroup) == _boundCreature) return;

            // Ignore punching/brushing static walls; trigger on creatures, items, or breakables
            CollisionHandler punchHandler = GetHandler(hit.targetColliderGroup);
            bool hitEntity = punchHandler != null && (punchHandler.isRagdollPart || punchHandler.isItem || punchHandler.isBreakable);
            if (!hitEntity) return;

            bool isLeft = hand.side == Side.Left;
            _synth.EmitPunchHit(isLeft, hit.impactVelocity.magnitude, GetMonotonicMs());
        }

        private void OnPlayerHandCollision(CollisionInstance ci)
        {
            if (_synth == null || _boundCreature == null || ci == null) return;

            CollisionHandler srcHandler = GetHandler(ci.sourceColliderGroup);
            RagdollHand hand = srcHandler != null ? srcHandler.ragdollPart as RagdollHand : null;
            if (hand == null || hand.creature != _boundCreature) return;
            if (hand.grabbedHandle != null) return; // Holding an item - handled by OnHeldItemCollision
            if (GetCreature(ci.targetColliderGroup) == _boundCreature) return;

            // Only emit unarmed collision punch when hitting a creature or physical item (not gentle wall touches)
            CollisionHandler targetHandler = GetHandler(ci.targetColliderGroup);
            bool hitEntity = targetHandler != null && (targetHandler.isRagdollPart || targetHandler.isItem);
            if (!hitEntity) return;

            _synth.EmitPunchHit(hand.side == Side.Left, ci.impactVelocity.magnitude, GetMonotonicMs());
        }

        private void OnPlayerFootCollision(CollisionInstance ci)
        {
            if (_synth == null || _boundCreature == null || ci == null) return;
            if (GetCreature(ci.targetColliderGroup) == _boundCreature) return;

            // Filter out terrain walking steps: require enemy ragdoll or physics item/breakable
            CollisionHandler footHandler = GetHandler(ci.targetColliderGroup);
            bool hitTarget = footHandler != null && (footHandler.isRagdollPart || footHandler.isItem || footHandler.isBreakable);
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
                _synth?.StopBowDraw();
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
            if (bowString != null && bowString.item != null)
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
            // Fire ONLY on MergeFireStart so full-charge + cast never double-triggers EmitSpellMergeCast.
            if (step == Mana.CastStep.MergeFireStart)
            {
                _synth.EmitSpellMergeCast(ResolveMergeElement(merge));
            }
        }

        private void OnTelekinesisRepel(SpellCaster caster, SpellTelekinesis tk, Side side, Handle handle, EventTime eventTime)
        {
            if (eventTime != EventTime.OnStart || _synth == null || _boundCreature == null) return;
            if (GetCasterCreature(caster) != _boundCreature) return;
            _synth.EmitTelekinesisImpulse(side == Side.Left, isPush: true);
        }

        private void OnTelekinesisPull(SpellCaster caster, SpellTelekinesis tk, Side side, Handle handle, EventTime eventTime)
        {
            if (eventTime != EventTime.OnStart || _synth == null || _boundCreature == null) return;
            if (GetCasterCreature(caster) != _boundCreature) return;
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
            else if (tk.catchedHandle.item != null && tk.catchedHandle.item.physicBody != null) mass = tk.catchedHandle.item.physicBody.mass;
            _synth.TickTelekinesisHold(isLeft, mass, nowMs);
        }

        private void PollHeldImbue(
            RagdollHand hand,
            bool isLeft,
            ref Item prevItem,
            ref float prevEnergy,
            long nowMs)
        {
            Item held = GetHeldItem(hand);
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
            if (handle != null && handle.item != null)
            {
                BindHeldItem(handle.item);
            }
            _synth.EmitGrab(side == Side.Left, GetMonotonicMs());
        }

        private void OnPlayerHandUnGrab(Side side, Handle handle, bool throwing, EventTime eventTime)
        {
            if (eventTime != EventTime.OnEnd) return;
            Item item = handle != null ? handle.item : null;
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
        // NPC Gravity Push Detection (Zero-HP Knockback Shockwaves)
        // ====================================================================

        private void BindAllActiveNpcMages()
        {
            if (Creature.allActive == null) return;
            for (int i = 0; i < Creature.allActive.Count; i++)
            {
                Creature c = Creature.allActive[i];
                if (c != null && !c.isPlayer && c != _boundCreature)
                {
                    BindNpcMage(c);
                }
            }
        }

        private void BindNpcMage(Creature npc)
        {
            if (npc == null || npc.isPlayer || npc == _boundCreature || npc.mana == null) return;

            Mana mana = npc.mana;
            bool alreadyBound = false;
            for (int i = 0; i < _boundNpcManas.Count; i++)
            {
                if (_boundNpcManas[i] == mana)
                {
                    alreadyBound = true;
                    break;
                }
            }

            if (!alreadyBound)
            {
                mana.OnSpellLoadEvent += OnNpcSpellLoad;
                mana.OnSpellUnloadEvent += OnNpcSpellUnload;
                _boundNpcManas.Add(mana);
            }

            BindNpcGravitySpell(GetGravitySpell(mana.casterLeft));
            BindNpcGravitySpell(GetGravitySpell(mana.casterRight));
        }

        private void UnbindNpcMage(Creature npc)
        {
            if (npc == null || npc.mana == null) return;
            Mana mana = npc.mana;

            UnbindNpcGravitySpell(GetGravitySpell(mana.casterLeft));
            UnbindNpcGravitySpell(GetGravitySpell(mana.casterRight));

            mana.OnSpellLoadEvent -= OnNpcSpellLoad;
            mana.OnSpellUnloadEvent -= OnNpcSpellUnload;
            _boundNpcManas.Remove(mana);
        }

        private void BindNpcGravitySpell(SpellCastGravity grav)
        {
            if (grav == null) return;
            if (GetCasterCreature(grav.spellCaster) == _boundCreature) return;

            for (int i = 0; i < _boundNpcGravitySpells.Count; i++)
            {
                if (_boundNpcGravitySpells[i] == grav) return;
            }

            grav.OnPushEvent += OnNpcGravityPush;
            grav.OnPostPushEvent += OnNpcGravityPostPush;
            _boundNpcGravitySpells.Add(grav);
        }

        private void UnbindNpcGravitySpell(SpellCastGravity grav)
        {
            if (grav == null) return;
            grav.OnPushEvent -= OnNpcGravityPush;
            grav.OnPostPushEvent -= OnNpcGravityPostPush;
            _boundNpcGravitySpells.Remove(grav);
        }

        private void UnbindAllNpcMages()
        {
            for (int i = _boundNpcGravitySpells.Count - 1; i >= 0; i--)
            {
                SpellCastGravity grav = _boundNpcGravitySpells[i];
                if (grav != null)
                {
                    grav.OnPushEvent -= OnNpcGravityPush;
                    grav.OnPostPushEvent -= OnNpcGravityPostPush;
                }
            }
            _boundNpcGravitySpells.Clear();

            for (int i = _boundNpcManas.Count - 1; i >= 0; i--)
            {
                Mana mana = _boundNpcManas[i];
                if (mana != null)
                {
                    mana.OnSpellLoadEvent -= OnNpcSpellLoad;
                    mana.OnSpellUnloadEvent -= OnNpcSpellUnload;
                }
            }
            _boundNpcManas.Clear();
        }

        private void OnNpcCreatureSpawn(Creature creature)
        {
            if (creature != null && !creature.isPlayer && creature != _boundCreature)
            {
                BindNpcMage(creature);
            }
        }

        private void OnNpcCreatureDespawn(Creature creature, EventTime eventTime)
        {
            if (eventTime == EventTime.OnStart && creature != null && !creature.isPlayer)
            {
                UnbindNpcMage(creature);
            }
        }

        private void OnNpcSpellLoad(SpellData spellInstance, SpellCaster caster)
        {
            if (GetCasterCreature(caster) == _boundCreature) return;
            if (spellInstance is SpellCastGravity grav)
            {
                BindNpcGravitySpell(grav);
            }
        }

        private void OnNpcSpellUnload(SpellData spellInstance, SpellCaster caster)
        {
            if (spellInstance is SpellCastGravity grav)
            {
                UnbindNpcGravitySpell(grav);
            }
        }

        private void OnAnySpellUsed(string spellId, Creature creature, Side side)
        {
            if (creature == null || creature.isPlayer || creature == _boundCreature) return;
            if (BasHapticSynthesizer.ClassifySpellElement(spellId) == SpellElement.Gravity)
            {
                BindNpcMage(creature);
            }
        }

        private void OnNpcGravityPush(SpellCastGravity spell, Vector3 pushVector, Collider[] colliders, int collidersCount)
        {
            if (_synth == null || _boundCreature == null || spell == null) return;
            if (GetCasterCreature(spell.spellCaster) == _boundCreature) return;

            bool hitPlayer = false;
            Collider playerCapsule = (Player.local != null && Player.local.locomotion != null) ? Player.local.locomotion.capsuleCollider : null;

            if (colliders != null && collidersCount > 0)
            {
                int limit = collidersCount < colliders.Length ? collidersCount : colliders.Length;
                for (int i = 0; i < limit; i++)
                {
                    Collider col = colliders[i];
                    if (col == null) continue;
                    if (playerCapsule != null && col == playerCapsule)
                    {
                        hitPlayer = true;
                        break;
                    }
                    if (_boundCreature.ragdoll != null && _boundCreature.ragdoll.rootPart != null
                        && col.transform.IsChildOf(_boundCreature.transform))
                    {
                        hitPlayer = true;
                        break;
                    }
                }
            }

            // Spatial cone fallback in case Player locomotion collider wasn't in the Physics.OverlapSphere mask
            if (!hitPlayer && spell.spellCaster != null && spell.spellCaster.magicSource != null)
            {
                Vector3 origin = spell.spellCaster.magicSource.position;
                Vector3 playerPos = _boundCreature.Center;
                Vector3 toPlayer = playerPos - origin;
                float radius = spell.halfSphereRadius > 0.5f ? spell.halfSphereRadius + 1.5f : 5.5f;
                if (toPlayer.sqrMagnitude <= radius * radius && pushVector.sqrMagnitude > 1e-4f)
                {
                    float dot = Vector3.Dot(toPlayer.normalized, pushVector.normalized);
                    if (dot > 0.25f)
                    {
                        hitPlayer = true;
                    }
                }
            }

            if (hitPlayer)
            {
                Vector3 incomingFrom = pushVector.sqrMagnitude > 1e-4f
                    ? -pushVector
                    : (((spell.spellCaster != null && spell.spellCaster.magicSource != null) ? spell.spellCaster.magicSource.position : Vector3.zero) - _boundCreature.Center);
                EmitDirectionalGravityPush(incomingFrom, 22f, GetMonotonicMs());
            }
        }

        private void OnNpcGravityPostPush(SpellCastGravity spell, Vector3 pushVector, HashSet<Item> items, HashSet<Creature> creatures)
        {
            if (_synth == null || _boundCreature == null || spell == null) return;
            if (GetCasterCreature(spell.spellCaster) == _boundCreature) return;
            if (creatures == null || !creatures.Contains(_boundCreature)) return;

            Vector3 incomingFrom = pushVector.sqrMagnitude > 1e-4f
                ? -pushVector
                : (((spell.spellCaster != null && spell.spellCaster.magicSource != null) ? spell.spellCaster.magicSource.position : Vector3.zero) - _boundCreature.Center);
            EmitDirectionalGravityPush(incomingFrom, 24f, GetMonotonicMs());
        }

        private void EmitDirectionalGravityPush(Vector3 worldIncomingDelta, float equivalentDamage, long nowMs)
        {
            if (_synth == null || _boundCreature == null) return;

            UnityMathExtensions.GetPlayerTorsoFrame(_boundCreature, out _, out Vec3 playerForward, out _);
            TcsHitPoint hit = TcsProjector.ProjectDirection(
                UnityMathExtensions.ToVec3(worldIncomingDelta),
                playerForward);

            _synth.EmitPlayerDamage(
                in hit,
                DamageKind.Gravity,
                equivalentDamage,
                _boundCreature.maxHealth,
                deepThroughTorso: false,
                isMassiveShockwave: true,
                nowMs);
        }

        private static bool IsArrowOrBolt(CollisionInstance ci)
        {
            if (ci == null) return false;

            Item srcItem = GetItem(ci.sourceColliderGroup);
            if (srcItem != null)
            {
                if (ContainsArrowOrBolt(srcItem.itemId)) return true;
                if (srcItem.data != null)
                {
                    if (ContainsArrowOrBolt(srcItem.data.category) || ContainsArrowOrBolt(srcItem.data.slot))
                    {
                        return true;
                    }
                }
            }

            if (ci.sourceColliderGroup != null && ContainsArrowOrBolt(ci.sourceColliderGroup.name))
            {
                return true;
            }

            return false;
        }

        private static bool ContainsArrowOrBolt(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            return text.IndexOf("Arrow", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("Bolt", StringComparison.OrdinalIgnoreCase) >= 0;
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

        private static void ClassifyHeldMeleeWeapon(
            Item heldItem,
            HandMask hands,
            CollisionInstance ci,
            out MeleeWeaponClass weaponClass,
            out bool isBlunt)
        {
            isBlunt = ci.damageStruct.damageType == DamageType.Blunt;
            weaponClass = MeleeWeaponClass.Medium;

            string id = heldItem != null && heldItem.itemId != null ? heldItem.itemId : string.Empty;
            string category = (heldItem != null && heldItem.data != null && heldItem.data.category != null) ? heldItem.data.category : string.Empty;

            if (ContainsAnyCI(id, "Hammer", "Maul", "Mace", "Club", "Morningstar", "Staff", "Flail") ||
                ContainsAnyCI(category, "Blunt", "Mace", "Maul", "Hammer", "Staff"))
            {
                isBlunt = true;
            }

            if (ContainsAnyCI(id, "Dagger", "Knife", "Shortsword", "Dirk", "Hatchet", "Kunai", "Shiv") ||
                ContainsAnyCI(category, "Dagger", "Knife"))
            {
                weaponClass = MeleeWeaponClass.Light;
                return;
            }

            if (hands == HandMask.Both ||
                ContainsAnyCI(id, "Greatsword", "Claymore", "Battleaxe", "Warhammer", "Maul", "Halberd", "Bardiche", "Spear", "Pike", "Great") ||
                ContainsAnyCI(category, "Greatsword", "TwoHanded", "Polearm", "Heavy"))
            {
                weaponClass = MeleeWeaponClass.Heavy;
                return;
            }

            float mass = (heldItem != null && heldItem.physicBody != null) ? heldItem.physicBody.mass : 0f;
            if (mass > 0.05f)
            {
                if (mass < 1.15f) weaponClass = MeleeWeaponClass.Light;
                else if (mass >= 2.20f) weaponClass = MeleeWeaponClass.Heavy;
            }
        }

        private static bool ContainsAnyCI(string source, params string[] needles)
        {
            if (string.IsNullOrEmpty(source)) return false;
            for (int i = 0; i < needles.Length; i++)
            {
                if (source.IndexOf(needles[i], StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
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


        // UnityEngine.Object-safe null helpers (avoid C# ?. / ?? bypassing Unity fake-null == operator)
        private static CollisionHandler GetHandler(ColliderGroup group)
        {
            return group != null ? group.collisionHandler : null;
        }

        private static Creature GetCreature(ColliderGroup group)
        {
            CollisionHandler handler = GetHandler(group);
            if (handler == null || handler.ragdollPart == null || handler.ragdollPart.ragdoll == null) return null;
            return handler.ragdollPart.ragdoll.creature;
        }

        private static Item GetItem(ColliderGroup group)
        {
            CollisionHandler handler = GetHandler(group);
            return handler != null ? handler.item : null;
        }

        private static Item GetHeldItem(RagdollHand hand)
        {
            if (hand == null || hand.grabbedHandle == null) return null;
            return hand.grabbedHandle.item;
        }

        private static Creature GetCasterCreature(SpellCaster caster)
        {
            if (caster == null || caster.mana == null) return null;
            return caster.mana.creature;
        }

        private static SpellCastGravity GetGravitySpell(SpellCaster caster)
        {
            if (caster == null) return null;
            return caster.spellInstance as SpellCastGravity;
        }

        private static long GetMonotonicMs()
        {
            return (Stopwatch.GetTimestamp() * 1000L) / Stopwatch.Frequency;
        }
    }
}
