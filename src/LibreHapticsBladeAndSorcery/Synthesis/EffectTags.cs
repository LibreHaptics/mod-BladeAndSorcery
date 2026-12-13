using LibreHaptics.BladeAndSorcery.Protocol;

namespace LibreHaptics.BladeAndSorcery.Synthesis
{
    /// <summary>
    /// Canonical LHFX v1.1 effect tag names and precomputed 32-bit FNV-1a hashes (lowercase ASCII).
    /// Zero runtime string hashing on hot paths.
    /// </summary>
    public static class EffectTags
    {
        public const string GameId = "mod-BladeAndSorcery";

        // 1. Anatomical 3D Player Damage & Death
        public const string PlayerDamage_Slash_Name = "PlayerDamage_Slash";
        public const string PlayerDamage_Pierce_Name = "PlayerDamage_Pierce";
        public const string PlayerDamage_PierceExit_Name = "PlayerDamage_PierceExit";
        public const string PlayerDamage_Blunt_Name = "PlayerDamage_Blunt";
        public const string PlayerDamage_Lightning_Name = "PlayerDamage_Lightning";
        public const string PlayerDamage_Fire_Name = "PlayerDamage_Fire";
        public const string PlayerDamage_Gravity_Name = "PlayerDamage_Gravity";
        public const string PlayerDeath_Name = "PlayerDeath";

        // 2. Player Melee, Parry, Shield, Dismemberment, Unstick, Punch & Kick
        public const string MeleeHit_Left_Name = "MeleeHit_Left";
        public const string MeleeHit_Right_Name = "MeleeHit_Right";
        public const string MeleeHit_TwoHanded_Name = "MeleeHit_TwoHanded";
        public const string MeleeHitMetal_Left_Name = "MeleeHitMetal_Left";
        public const string MeleeHitMetal_Right_Name = "MeleeHitMetal_Right";
        public const string MeleeHitMetal_TwoHanded_Name = "MeleeHitMetal_TwoHanded";
        public const string PunchHit_Left_Name = "PunchHit_Left";
        public const string PunchHit_Right_Name = "PunchHit_Right";
        public const string KickHit_Name = "KickHit";
        public const string MeleeDismember_Left_Name = "MeleeDismember_Left";
        public const string MeleeDismember_Right_Name = "MeleeDismember_Right";
        public const string WeaponUnstick_Left_Name = "WeaponUnstick_Left";
        public const string WeaponUnstick_Right_Name = "WeaponUnstick_Right";
        public const string MeleeParry_Left_Name = "MeleeParry_Left";
        public const string MeleeParry_Right_Name = "MeleeParry_Right";
        public const string ShieldBlock_Left_Name = "ShieldBlock_Left";
        public const string ShieldBlock_Right_Name = "ShieldBlock_Right";
        public const string ShieldBlock_TwoHand_Name = "ShieldBlock_TwoHand";

        // 3. Archery
        public const string BowDraw_Name = "BowDraw";
        public const string BowRelease_Name = "BowRelease";

        // 4. Magic, Spell Merge, Telekinesis & Imbue
        public const string SpellCharge_Fire_Left_Name = "SpellCharge_Fire_Left";
        public const string SpellCharge_Fire_Right_Name = "SpellCharge_Fire_Right";
        public const string SpellCharge_Lightning_Left_Name = "SpellCharge_Lightning_Left";
        public const string SpellCharge_Lightning_Right_Name = "SpellCharge_Lightning_Right";
        public const string SpellCharge_Gravity_Left_Name = "SpellCharge_Gravity_Left";
        public const string SpellCharge_Gravity_Right_Name = "SpellCharge_Gravity_Right";
        public const string SpellCharge_Generic_Left_Name = "SpellCharge_Generic_Left";
        public const string SpellCharge_Generic_Right_Name = "SpellCharge_Generic_Right";

        public const string SpellCast_Fire_Left_Name = "SpellCast_Fire_Left";
        public const string SpellCast_Fire_Right_Name = "SpellCast_Fire_Right";
        public const string SpellCast_Lightning_Left_Name = "SpellCast_Lightning_Left";
        public const string SpellCast_Lightning_Right_Name = "SpellCast_Lightning_Right";
        public const string SpellCast_Gravity_Left_Name = "SpellCast_Gravity_Left";
        public const string SpellCast_Gravity_Right_Name = "SpellCast_Gravity_Right";
        public const string SpellCast_Generic_Left_Name = "SpellCast_Generic_Left";
        public const string SpellCast_Generic_Right_Name = "SpellCast_Generic_Right";

        public const string SpellMerge_Charge_Name = "SpellMerge_Charge";
        public const string SpellMerge_Cast_Name = "SpellMerge_Cast";

        public const string Telekinesis_Hold_Left_Name = "Telekinesis_Hold_Left";
        public const string Telekinesis_Hold_Right_Name = "Telekinesis_Hold_Right";
        public const string Telekinesis_Push_Left_Name = "Telekinesis_Push_Left";
        public const string Telekinesis_Push_Right_Name = "Telekinesis_Push_Right";
        public const string Telekinesis_Pull_Left_Name = "Telekinesis_Pull_Left";
        public const string Telekinesis_Pull_Right_Name = "Telekinesis_Pull_Right";

        public const string WeaponImbue_Left_Name = "WeaponImbue_Left";
        public const string WeaponImbue_Right_Name = "WeaponImbue_Right";

        // 5. Holsters, Grab & Healing
        public const string Holster_BackLeft_Name = "Holster_BackLeft";
        public const string Holster_BackRight_Name = "Holster_BackRight";
        public const string Holster_HipsLeft_Name = "Holster_HipsLeft";
        public const string Holster_HipsRight_Name = "Holster_HipsRight";
        public const string Grab_Left_Name = "Grab_Left";
        public const string Grab_Right_Name = "Grab_Right";
        public const string HealPotion_Name = "HealPotion";

        // 6. Vitals, Environment & Diagnostics
        public const string Heartbeat_Name = "Heartbeat";
        public const string FocusEnter_Name = "FocusEnter";
        public const string FocusExit_Name = "FocusExit";
        public const string LandImpact_Name = "LandImpact";
        public const string WaterSplash_Name = "WaterSplash";
        public const string DrowningPulse_Name = "DrowningPulse";
        public const string TestPulse_Name = "TestPulse";

        // Precomputed FNV-1a 32-bit hashes
        public static readonly uint PlayerDamage_Slash = LhFnv1a.Compute(PlayerDamage_Slash_Name);
        public static readonly uint PlayerDamage_Pierce = LhFnv1a.Compute(PlayerDamage_Pierce_Name);
        public static readonly uint PlayerDamage_PierceExit = LhFnv1a.Compute(PlayerDamage_PierceExit_Name);
        public static readonly uint PlayerDamage_Blunt = LhFnv1a.Compute(PlayerDamage_Blunt_Name);
        public static readonly uint PlayerDamage_Lightning = LhFnv1a.Compute(PlayerDamage_Lightning_Name);
        public static readonly uint PlayerDamage_Fire = LhFnv1a.Compute(PlayerDamage_Fire_Name);
        public static readonly uint PlayerDamage_Gravity = LhFnv1a.Compute(PlayerDamage_Gravity_Name);
        public static readonly uint PlayerDeath = LhFnv1a.Compute(PlayerDeath_Name);

        public static readonly uint MeleeHit_Left = LhFnv1a.Compute(MeleeHit_Left_Name);
        public static readonly uint MeleeHit_Right = LhFnv1a.Compute(MeleeHit_Right_Name);
        public static readonly uint MeleeHit_TwoHanded = LhFnv1a.Compute(MeleeHit_TwoHanded_Name);
        public static readonly uint MeleeHitMetal_Left = LhFnv1a.Compute(MeleeHitMetal_Left_Name);
        public static readonly uint MeleeHitMetal_Right = LhFnv1a.Compute(MeleeHitMetal_Right_Name);
        public static readonly uint MeleeHitMetal_TwoHanded = LhFnv1a.Compute(MeleeHitMetal_TwoHanded_Name);
        public static readonly uint PunchHit_Left = LhFnv1a.Compute(PunchHit_Left_Name);
        public static readonly uint PunchHit_Right = LhFnv1a.Compute(PunchHit_Right_Name);
        public static readonly uint KickHit = LhFnv1a.Compute(KickHit_Name);
        public static readonly uint MeleeDismember_Left = LhFnv1a.Compute(MeleeDismember_Left_Name);
        public static readonly uint MeleeDismember_Right = LhFnv1a.Compute(MeleeDismember_Right_Name);
        public static readonly uint WeaponUnstick_Left = LhFnv1a.Compute(WeaponUnstick_Left_Name);
        public static readonly uint WeaponUnstick_Right = LhFnv1a.Compute(WeaponUnstick_Right_Name);
        public static readonly uint MeleeParry_Left = LhFnv1a.Compute(MeleeParry_Left_Name);
        public static readonly uint MeleeParry_Right = LhFnv1a.Compute(MeleeParry_Right_Name);
        public static readonly uint ShieldBlock_Left = LhFnv1a.Compute(ShieldBlock_Left_Name);
        public static readonly uint ShieldBlock_Right = LhFnv1a.Compute(ShieldBlock_Right_Name);
        public static readonly uint ShieldBlock_TwoHand = LhFnv1a.Compute(ShieldBlock_TwoHand_Name);

        public static readonly uint BowDraw = LhFnv1a.Compute(BowDraw_Name);
        public static readonly uint BowRelease = LhFnv1a.Compute(BowRelease_Name);

        public static readonly uint SpellCharge_Fire_Left = LhFnv1a.Compute(SpellCharge_Fire_Left_Name);
        public static readonly uint SpellCharge_Fire_Right = LhFnv1a.Compute(SpellCharge_Fire_Right_Name);
        public static readonly uint SpellCharge_Lightning_Left = LhFnv1a.Compute(SpellCharge_Lightning_Left_Name);
        public static readonly uint SpellCharge_Lightning_Right = LhFnv1a.Compute(SpellCharge_Lightning_Right_Name);
        public static readonly uint SpellCharge_Gravity_Left = LhFnv1a.Compute(SpellCharge_Gravity_Left_Name);
        public static readonly uint SpellCharge_Gravity_Right = LhFnv1a.Compute(SpellCharge_Gravity_Right_Name);
        public static readonly uint SpellCharge_Generic_Left = LhFnv1a.Compute(SpellCharge_Generic_Left_Name);
        public static readonly uint SpellCharge_Generic_Right = LhFnv1a.Compute(SpellCharge_Generic_Right_Name);

        public static readonly uint SpellCast_Fire_Left = LhFnv1a.Compute(SpellCast_Fire_Left_Name);
        public static readonly uint SpellCast_Fire_Right = LhFnv1a.Compute(SpellCast_Fire_Right_Name);
        public static readonly uint SpellCast_Lightning_Left = LhFnv1a.Compute(SpellCast_Lightning_Left_Name);
        public static readonly uint SpellCast_Lightning_Right = LhFnv1a.Compute(SpellCast_Lightning_Right_Name);
        public static readonly uint SpellCast_Gravity_Left = LhFnv1a.Compute(SpellCast_Gravity_Left_Name);
        public static readonly uint SpellCast_Gravity_Right = LhFnv1a.Compute(SpellCast_Gravity_Right_Name);
        public static readonly uint SpellCast_Generic_Left = LhFnv1a.Compute(SpellCast_Generic_Left_Name);
        public static readonly uint SpellCast_Generic_Right = LhFnv1a.Compute(SpellCast_Generic_Right_Name);

        public static readonly uint SpellMerge_Charge = LhFnv1a.Compute(SpellMerge_Charge_Name);
        public static readonly uint SpellMerge_Cast = LhFnv1a.Compute(SpellMerge_Cast_Name);

        public static readonly uint Telekinesis_Hold_Left = LhFnv1a.Compute(Telekinesis_Hold_Left_Name);
        public static readonly uint Telekinesis_Hold_Right = LhFnv1a.Compute(Telekinesis_Hold_Right_Name);
        public static readonly uint Telekinesis_Push_Left = LhFnv1a.Compute(Telekinesis_Push_Left_Name);
        public static readonly uint Telekinesis_Push_Right = LhFnv1a.Compute(Telekinesis_Push_Right_Name);
        public static readonly uint Telekinesis_Pull_Left = LhFnv1a.Compute(Telekinesis_Pull_Left_Name);
        public static readonly uint Telekinesis_Pull_Right = LhFnv1a.Compute(Telekinesis_Pull_Right_Name);

        public static readonly uint WeaponImbue_Left = LhFnv1a.Compute(WeaponImbue_Left_Name);
        public static readonly uint WeaponImbue_Right = LhFnv1a.Compute(WeaponImbue_Right_Name);

        public static readonly uint Holster_BackLeft = LhFnv1a.Compute(Holster_BackLeft_Name);
        public static readonly uint Holster_BackRight = LhFnv1a.Compute(Holster_BackRight_Name);
        public static readonly uint Holster_HipsLeft = LhFnv1a.Compute(Holster_HipsLeft_Name);
        public static readonly uint Holster_HipsRight = LhFnv1a.Compute(Holster_HipsRight_Name);
        public static readonly uint Grab_Left = LhFnv1a.Compute(Grab_Left_Name);
        public static readonly uint Grab_Right = LhFnv1a.Compute(Grab_Right_Name);
        public static readonly uint HealPotion = LhFnv1a.Compute(HealPotion_Name);

        public static readonly uint Heartbeat = LhFnv1a.Compute(Heartbeat_Name);
        public static readonly uint FocusEnter = LhFnv1a.Compute(FocusEnter_Name);
        public static readonly uint FocusExit = LhFnv1a.Compute(FocusExit_Name);
        public static readonly uint LandImpact = LhFnv1a.Compute(LandImpact_Name);
        public static readonly uint WaterSplash = LhFnv1a.Compute(WaterSplash_Name);
        public static readonly uint DrowningPulse = LhFnv1a.Compute(DrowningPulse_Name);
        public static readonly uint TestPulse = LhFnv1a.Compute(TestPulse_Name);

        /// <summary>
        /// Complete list of all canonical effect tag names (used by unit tests to verify 0 hash collisions).
        /// </summary>
        public static readonly string[] AllNames =
        {
            PlayerDamage_Slash_Name,
            PlayerDamage_Pierce_Name,
            PlayerDamage_PierceExit_Name,
            PlayerDamage_Blunt_Name,
            PlayerDamage_Lightning_Name,
            PlayerDamage_Fire_Name,
            PlayerDamage_Gravity_Name,
            PlayerDeath_Name,
            MeleeHit_Left_Name,
            MeleeHit_Right_Name,
            MeleeHit_TwoHanded_Name,
            MeleeHitMetal_Left_Name,
            MeleeHitMetal_Right_Name,
            MeleeHitMetal_TwoHanded_Name,
            PunchHit_Left_Name,
            PunchHit_Right_Name,
            KickHit_Name,
            MeleeDismember_Left_Name,
            MeleeDismember_Right_Name,
            WeaponUnstick_Left_Name,
            WeaponUnstick_Right_Name,
            MeleeParry_Left_Name,
            MeleeParry_Right_Name,
            ShieldBlock_Left_Name,
            ShieldBlock_Right_Name,
            ShieldBlock_TwoHand_Name,
            BowDraw_Name,
            BowRelease_Name,
            SpellCharge_Fire_Left_Name,
            SpellCharge_Fire_Right_Name,
            SpellCharge_Lightning_Left_Name,
            SpellCharge_Lightning_Right_Name,
            SpellCharge_Gravity_Left_Name,
            SpellCharge_Gravity_Right_Name,
            SpellCharge_Generic_Left_Name,
            SpellCharge_Generic_Right_Name,
            SpellCast_Fire_Left_Name,
            SpellCast_Fire_Right_Name,
            SpellCast_Lightning_Left_Name,
            SpellCast_Lightning_Right_Name,
            SpellCast_Gravity_Left_Name,
            SpellCast_Gravity_Right_Name,
            SpellCast_Generic_Left_Name,
            SpellCast_Generic_Right_Name,
            SpellMerge_Charge_Name,
            SpellMerge_Cast_Name,
            Telekinesis_Hold_Left_Name,
            Telekinesis_Hold_Right_Name,
            Telekinesis_Push_Left_Name,
            Telekinesis_Push_Right_Name,
            Telekinesis_Pull_Left_Name,
            Telekinesis_Pull_Right_Name,
            WeaponImbue_Left_Name,
            WeaponImbue_Right_Name,
            Holster_BackLeft_Name,
            Holster_BackRight_Name,
            Holster_HipsLeft_Name,
            Holster_HipsRight_Name,
            Grab_Left_Name,
            Grab_Right_Name,
            HealPotion_Name,
            Heartbeat_Name,
            FocusEnter_Name,
            FocusExit_Name,
            LandImpact_Name,
            WaterSplash_Name,
            DrowningPulse_Name,
            TestPulse_Name
        };
    }
}
