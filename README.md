# LibreHaptics for Blade & Sorcery (Nomad & PCVR)

Official 100% clean-room, MIT-licensed **LibreHaptics (ABI v1.1 + LHFX v1.1)** script mod for **Blade & Sorcery (1.0 / 1.1 Rakta)**, compiled into a single self-contained **`LibreHapticsBladeAndSorcery.dll`** that works identically on **Meta Quest Standalone (`Blade & Sorcery: Nomad`, `com.Warpfrog.BladeAndSorcery`, Scripting 2.0)** and **PCVR (Steam / Oculus / Linux Proton)**.

## Key Architecture Highlights

- **Single DLL, Zero Harmony (`0Harmony.dll`):** Uses exclusively official `ThunderRoad` public APIs (`ThunderScript`, `EventManager`, `Creature`, `RagdollHand`, `CollisionHandler`, `Damager`, `Holder`, `BowString`, `SpellCaster`, `Mana`, `SpellTelekinesis`, `Imbue`, `Locomotion`, `WaterHandler`, `TimeManager`, `ModOption`).
- **3-Tier Zero-Allocation Transport (`ABI v1.1`):**
  1. **PCVR (Windows & Linux Proton):** 128 KB Shared Memory (`Local\LH_SharedHapticInterface_v1` on native Windows, or file-backed `LH_SHM_PATH` / `Z:\dev\shm\librehaptics_loom_v1` under Steam Proton, validating `'LOOM'` magic `0x4D4F4F4C`, `ring_capacity > 0`, and ring-full guard, auto-retrying every 3 s if the daemon starts late).
  2. **Quest Nomad & PCVR Fallback:** Non-blocking `System.Net.Sockets.Socket` UDP to `127.0.0.1:19800` (configurable via VR Mod Options or `LH_UDP_HOST` / `LH_UDP_PORT`).
  3. **Nomad IL2CPP Emergency Fallback:** Automatically switches to native Android SDK `java.net.DatagramSocket` via `UnityEngine.AndroidJavaObject` if C# sockets are ever unavailable.
- **Pure 3D Torso Coordinate Space (TCS):** Projects hits onto the normalized unit torso cylinder `(ux, y, uz)` relative to live VR head horizontal yaw: zero Z-flattening, zero flank duplication, plus canonical anatomical anchors (`Head Y=+1.35`, `Arms (±1.40, 0.35, 0.25)`, `Hands (±1.80, 0.20, 0.50)`, `Feet Y=-1.25`, `Heart (-0.30, 0.65, 0.95)`).
- **Strict Explicit EMS Modality (`ABI v1.1`):** Every packet explicitly sets either `PreferEms` (parries, shield blocks, player Lightning sparks/casts, incoming Lightning shock, direct arm/hand damage, heavy combat strikes & dismemberment) or `SuppressEms` (torso/head/feet physical hits, arrows, light/medium melee swings, fire, gravity, bow draw/release, telekinesis, holsters, grab, healing, heartbeat, Focus slow-mo, landings, water/drowning), with a global **EMS Hints** toggle in Mod Options.
- **Zero Frame-Pacing Stall & Clean Level Transitions:** Zero background threads, zero `unsafe` blocks, zero per-frame heap allocations, and strict unbind-before-bind lifecycle across `onPossess` / `onUnpossess` / `onLevelLoad` / `onLevelUnload`.

---

## Installation

### Meta Quest Standalone: *Blade & Sorcery: Nomad*

#### Option A: In-Game Mod Manager (Recommended for Horizon OS v63+)
1. Open **Blade & Sorcery: Nomad** on your Meta Quest.
2. Go to **Mods** in the main menu, search for **`LibreHaptics`**, and install it directly inside the game *(Meta Horizon OS v63+ restricts external apps from writing to `Android/data` via SAF)*.
3. Connect your haptic vest/arms in **LibreHaptics Player Lite** and launch **Blade & Sorcery: Nomad**.

#### Option B: Manual Installation (ADB / SideQuest / File Manager)
1. Download `LibreHaptics-BladeAndSorcery-<version>.zip` from **GitHub Releases**.
2. Extract the `LibreHaptics/` folder into:
   ```text
   /sdcard/Android/data/com.Warpfrog.BladeAndSorcery/files/Mods/LibreHaptics/
   ├── manifest.json
   └── LibreHapticsBladeAndSorcery.dll
   ```
   *(Or run `./deploy_to_quest.sh` with your Quest connected via USB.)*
3. Launch **LibreHaptics Player Lite**, connect your hardware, then launch **Blade & Sorcery: Nomad**.

### PCVR: Steam / Oculus / Linux Proton
1. Download `LibreHaptics-BladeAndSorcery-<version>.zip` from **GitHub Releases**.
2. Extract the `LibreHaptics/` folder into:
   ```text
   <Blade & Sorcery Install>/BladeAndSorcery_Data/StreamingAssets/Mods/LibreHaptics/
   ├── manifest.json
   └── LibreHapticsBladeAndSorcery.dll
   ```
3. Launch **LibreHaptics Player** (SHM or UDP `19800`), then start **Blade & Sorcery**.

---

## In-Game VR Mod Options (`Mods → LibreHaptics`)

| Category | Option | Default | Description |
|---|---|---|---|
| **General** | `Enabled` | `Enabled` | Master switch for all LibreHaptics output |
| **General** | `Global Intensity` | `1.00x` | Slider `0.25x .. 2.00x` (step `0.05`) |
| **General** | `EMS Hints` | `Enabled` | Enables `PreferEms` hints on EMS-capable vests/arms (when off, converts all packets to `SuppressEms`) |
| **Haptic Categories** | `Player Damage & Death` | `Enabled` | 3D directional damage, deep pierce exits, headshots, death |
| **Haptic Categories** | `Melee, Parry & Shield` | `Enabled` | Weapon hits, metal clangs, punches, kicks, dismemberment, unstick, parries, shield blocks |
| **Haptic Categories** | `Magic, Merge & Telekinesis` | `Enabled` | Spell charge/cast, two-handed merges, telekinesis hold/push/pull, weapon imbues |
| **Haptic Categories** | `Archery (Bow)` | `Enabled` | Bow string draw tension and arrow release recoil |
| **Haptic Categories** | `Holsters & Grab` | `Enabled` | Shoulder/hip holster snap/unsnap and grip confirmation |
| **Haptic Categories** | `Vitals & Environment` | `Enabled` | Low-HP heartbeat, healing, Focus slow-mo, landings, water splash, underwater pulses |
| **Network & Diagnostics** | `UDP Port` | `19800` | Target local UDP port (also supports `LH_UDP_HOST` / `LH_UDP_PORT` env vars) |
| **Network & Diagnostics** | `Send Test Pulse` | *(Button)* | Fires a recognizable chest + both-arms diagnostic pulse and logs the active transport (`SHM` / `UDP` / `AndroidJavaUDP`) to Unity logs |

---

## Custom `.lhfx` Overrides & `effect_hash` Reference

Every parametric packet carries a deterministic 32-bit **FNV-1a (ASCII lowercase)** `effect_hash` at byte offset `0x3C`. Without custom `.lhfx` packs installed, LibreHaptics automatically synthesizes procedural feedback. Set `spatial.default_position: null` with `spatial.mode: "tcs_point"` in a `.lhfx` asset to inherit live 3D hit coordinates, or mute all layers in a matching `.lhfx` asset to silence an individual cue.

| Category | Effect Tag (`metadata.id`, case-insensitive) | Default EMS Mode | Notes |
|---|---|---|---|
| **Player Damage & Death** | `PlayerDamage_Slash` | `SuppressEms` (Torso) / `PreferEms` (Arm/Hand) | 4-step directional torso slash trajectory (`50 ms` cadence from real `impactVelocity`) |
| | `PlayerDamage_Pierce` | `SuppressEms` (Torso) / `PreferEms` (Arm/Hand) | Dedicated high-impact arrow/bolt & thrust punch (`130-195 ms` ERM spin-up, `BypassLimiter`) |
| | `PlayerDamage_PierceExit` | `SuppressEms` | Opposite-cylinder `(-ux, y, -uz)` exit pulse on deep sword/spear torso skewers (excluded for arrows) |
| | `PlayerDamage_Blunt` | `SuppressEms` (Torso) / `PreferEms` (Arm/Hand) | Punchy torso/head impact (`BypassLimiter`); massive shockwave for heavy/boss slams |
| | `PlayerDamage_Lightning` | `PreferEms` | Intense full-body shock (Torso + dual-arm EMS spasm, `BypassLimiter \| ActiveBraking`, high floor even on small mage ticks) |
| | `PlayerDamage_Fire` | `SuppressEms` | Warm undulating `58-92 Hz` Noise wave |
| | `PlayerDamage_Gravity` | `SuppressEms` | Soft wide directional push wave (`spread 1.40-1.95 m`) |
| | `PlayerDeath` | `SuppressEms` | Omnidirectional `(0, 0, 0)`, `spread = 1.40 m`, `BypassLimiter` |
| **Melee, Parry & Shield** | `MeleeHit_Left`, `MeleeHit_Right`, `MeleeHit_TwoHanded` | `SuppressEms` (`PreferEms` on heavy hits `>= 6.8 m/s`) | Crisp ERM-tuned combat feedback (`60-92 ms`, scaled below incoming damage; static walls `< 4.0 m/s` ignored) |
| | `MeleeHitMetal_Left`, `MeleeHitMetal_Right`, `MeleeHitMetal_TwoHanded` | `SuppressEms` (`PreferEms` on heavy metal `>= 5.2 m/s`) | Crisp `162-218 Hz` steel/armor clash |
| | `PunchHit_Left`, `PunchHit_Right` | `SuppressEms` (`PreferEms` on heavy `>= 6.0 m/s`) | Crisp hand-zone unarmed strike (ignores static walls) |
| | `KickHit` | `SuppressEms` | `Feet` zone (`Y = -1.25`) |
| | `MeleeDismember_Left`, `MeleeDismember_Right` | `PreferEms` | Heavy dismemberment/decapitation accent |
| | `WeaponUnstick_Left`, `WeaponUnstick_Right` | `SuppressEms` | Subtle blade pull-out tug |
| | `MeleeParry_Left`, `MeleeParry_Right` | `PreferEms` | Sharp weapon parry clang |
| | `ShieldBlock_Left`, `ShieldBlock_Right` | `PreferEms` (arm) + `SuppressEms` (chest) | Resonant shield block impact + grounded vest shock transfer |
| **Archery** | `BowDraw` | `SuppressEms` | Delta-driven gentle upper-back (`Z = -0.95`) + balanced front tension while actively drawing |
| | `BowRelease` | `SuppressEms` | Elastic bow-arm + string-hand release snap |
| **Magic & Telekinesis** | `SpellCharge_Fire_Left`, `SpellCharge_Fire_Right` | `SuppressEms` | Warm `62-108 Hz` charge hum |
| | `SpellCharge_Lightning_Left`, `SpellCharge_Lightning_Right` | `PreferEms` + `SuppressEms` | Continuous gentle vibro hum + crisp Anti-Tetanus-safe EMS arc sparks (`44 ms` every `>= 265 ms`) |
| | `SpellCharge_Gravity_Left`, `SpellCharge_Gravity_Right` | `SuppressEms` | Deep `30-54 Hz` gravity pulse |
| | `SpellCharge_Generic_Left`, `SpellCharge_Generic_Right` | `SuppressEms` | Safe fallback for modded spells |
| | `SpellCast_Fire_Left`, `SpellCast_Fire_Right` | `SuppressEms` | Fireball cast recoil (+ shoulder kick on full charge) |
| | `SpellCast_Lightning_Left`, `SpellCast_Lightning_Right` | `PreferEms` | Lightning surge burst |
| | `SpellCast_Gravity_Left`, `SpellCast_Gravity_Right` | `SuppressEms` | Gravity push recoil + shoulder wrap |
| | `SpellCast_Generic_Left`, `SpellCast_Generic_Right` | `SuppressEms` | Modded spell release recoil |
| | `SpellMerge_Charge` | `SuppressEms` (`PreferEms` for Lightning) | Escalating dual-arm + chest convergence |
| | `SpellMerge_Cast` | `SuppressEms` (`PreferEms` arms for Lightning) | Massive dual-arm + wide chest burst (`BypassLimiter`) |
| | `Telekinesis_Hold_Left`, `Telekinesis_Hold_Right` | `SuppressEms` | Subtle mass-scaled hand hum |
| | `Telekinesis_Push_Left`, `Telekinesis_Push_Right` | `SuppressEms` | Outward telekinetic repel impulse |
| | `Telekinesis_Pull_Left`, `Telekinesis_Pull_Right` | `SuppressEms` | Inward telekinetic pull impulse |
| | `WeaponImbue_Left`, `WeaponImbue_Right` | `SuppressEms` (`PreferEms` for Lightning) | Subtle blade charging resonance |
| **Holsters, Grab & Heal** | `Holster_BackLeft` | `SuppressEms` | Upper-left back `(-0.55, +0.65, -0.90)` |
| | `Holster_BackRight` | `SuppressEms` | Upper-right back `(+0.55, +0.65, -0.90)` |
| | `Holster_HipsLeft` | `SuppressEms` | Left hip `(-0.75, -0.70, +0.35)` |
| | `Holster_HipsRight` | `SuppressEms` | Right hip `(+0.75, -0.70, +0.35)` |
| | `Grab_Left`, `Grab_Right` | `SuppressEms` | Delicate hand grip confirmation |
| | `HealPotion` | `SuppressEms` | Warm chest healing wave (potion / food / spell heal) |
| **Vitals & Environment** | `Heartbeat` | `SuppressEms` | Crisp single-beat ERM-friendly pulse at `(-0.30, 0.65, 0.95)` below 30% HP (`68-112 BPM`, no overlap) |
| | `FocusEnter`, `FocusExit` | `SuppressEms` | Slow-motion entry & exit bass swell |
| | `LandImpact` | `SuppressEms` | Airborne-gated downward landing (`>= 3.8 m/s` Feet + `>= 7.2 m/s` lower Torso) |
| | `WaterSplash` | `SuppressEms` | Water entry splash wave |
| | `DrowningPulse` | `SuppressEms` | Escalating underwater pressure/suffocation pulse |
| | `TestPulse` | Chest: `SuppressEms`, Arms: `PreferEms` | Diagnostic Mod Options pulse |

---

## Building & Testing Locally

### 1. Run Unit & UDP Loopback Tests (No Game Files Required)
```bash
dotnet test tests/LibreHapticsBladeAndSorcery.Tests/LibreHapticsBladeAndSorcery.Tests.csproj
```

### 2. Populate Local `refs/` (Never Committed, Ignored by `.gitignore`)
Copy the following assemblies from your **PCVR** install (`BladeAndSorcery_Data/Managed/`), or locally generated stub DLLs from your **Quest Nomad** APK, into `refs/`:
- `ThunderRoad.dll`
- `UnityEngine.dll`
- `UnityEngine.CoreModule.dll`
- `UnityEngine.PhysicsModule.dll`
- `UnityEngine.AndroidJNIModule.dll`
- `Unity.Mathematics.dll` *(optional)*

### 3. Build & Package Release ZIP + `.sha256`
```bash
./build_bas_lh.sh
```
Outputs:
- `dist/LibreHaptics-BladeAndSorcery-<version>.zip` (containing strictly `LibreHaptics/manifest.json` + `LibreHaptics/LibreHapticsBladeAndSorcery.dll`)
- `dist/LibreHaptics-BladeAndSorcery-<version>.zip.sha256`

### 4. Deploy Directly to Connected Meta Quest (USB ADB)
```bash
./deploy_to_quest.sh
```

---

## Disclaimer

This is an unofficial community mod and is not affiliated with, endorsed by, or sponsored by WarpFrog. All trademarks belong to their respective owners.

---

## License

This project is 100% clean-room open source under the **MIT License** - see [LICENSE](LICENSE).
No proprietary Warpfrog / Unity assemblies, APKs, or game assets are included or distributed.
