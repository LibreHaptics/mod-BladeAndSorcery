# LibreHaptics for Blade & Sorcery (Nomad & PCVR)

Official 100% clean-room, MIT-licensed **LibreHaptics (ABI v1.1 + LHFX v1.1)** script mod for **Blade & Sorcery (1.0 / 1.1 Rakta)** — compiled into a single self-contained **`LibreHapticsBladeAndSorcery.dll`** that works identically on **Meta Quest Standalone (`Blade & Sorcery: Nomad`, `com.Warpfrog.BladeAndSorcery`, Scripting 2.0)** and **PCVR (Steam / Oculus)**.

## Key Architecture Highlights

- **Single DLL, Zero Harmony (`0Harmony.dll`):** Uses exclusively official `ThunderRoad` public APIs (`ThunderScript`, `EventManager`, `Creature`, `RagdollHand`, `CollisionHandler`, `Damager`, `Holder`, `BowString`, `SpellCaster`, `Mana`, `SpellTelekinesis`, `Imbue`, `Locomotion`, `WaterHandler`, `TimeManager`, `ModOption`).
- **3-Tier Zero-Allocation Transport (`ABI v1.1`):**
  1. **PCVR (Windows):** 128 KB Shared Memory (`Local\LH_SharedHapticInterface_v1`, validating `'LOOM'` magic `0x4D4F4F4C` and `ring_capacity > 0`, auto-retrying every 3 s if the daemon starts late).
  2. **Quest Nomad & PCVR Fallback:** Non-blocking `System.Net.Sockets.Socket` UDP to `127.0.0.1:19800` (configurable via VR Mod Options or `LH_UDP_HOST` / `LH_UDP_PORT`).
  3. **Nomad IL2CPP Emergency Fallback:** Automatically switches to native Android SDK `java.net.DatagramSocket` via `UnityEngine.AndroidJavaObject` if C# sockets are ever unavailable.
- **Pure 3D Torso Coordinate Space (TCS):** Projects hits onto the normalized unit torso cylinder `(ux, y, uz)` relative to live VR head horizontal yaw — zero Z-flattening, zero flank duplication, plus canonical anatomical anchors (`Head Y=+1.35`, `Arms (±1.40, 0.35, 0.25)`, `Hands (±1.80, 0.20, 0.50)`, `Feet Y=-1.25`, `Heart (-0.30, 0.65, 0.95)`).
- **Strict Explicit EMS Modality (`ABI v1.1`):** Every packet explicitly sets either `PreferEms` (sharp slashes/pierces, lightning, parries, shield blocks, weapon impacts, bow snap) or `SuppressEms` (fire, gravity shockwaves, explosions/death, unstick, bow draw, telekinesis, holsters, grab, healing, heartbeat, Focus slow-mo, landings, water/drowning), with a global **EMS Hints** toggle in Mod Options.
- **Zero Frame-Pacing Stall & Clean Level Transitions:** Zero background threads, zero `unsafe` blocks, zero per-frame heap allocations, and strict unbind-before-bind lifecycle across `onPossess` / `onUnpossess` / `onLevelLoad` / `onLevelUnload`.

---

## Installation

### Meta Quest Standalone — *Blade & Sorcery: Nomad*

#### Option A — 1-Click via LibreHaptics Player Lite (Recommended)
1. Open **LibreHaptics Player Lite** on your Meta Quest and refresh the GitHub game catalog.
2. Select **Blade & Sorcery (Nomad / PCVR)** and tap **Install**.
3. When prompted by Android Storage Access Framework (SAF), tap **Use this folder** on:
   `/sdcard/Android/data/com.Warpfrog.BladeAndSorcery/files` *(or `.../files/Mods` — Player Lite creates `Mods/LibreHaptics/` automatically)*.
4. Connect your haptic vest/arms in Player Lite and launch **Blade & Sorcery: Nomad**.

#### Option B — Manual Installation (ADB / SideQuest / File Manager)
1. Download `LibreHaptics-BladeAndSorcery-<version>.zip` from **GitHub Releases**.
2. Extract the `LibreHaptics/` folder into:
   ```text
   /sdcard/Android/data/com.Warpfrog.BladeAndSorcery/files/Mods/LibreHaptics/
   ├── manifest.json
   └── LibreHapticsBladeAndSorcery.dll
   ```
   *(Or run `./deploy_to_quest.sh` with your Quest connected via USB.)*
3. Launch **LibreHaptics Player Lite**, connect your hardware, then launch **Blade & Sorcery: Nomad**.

### PCVR — Steam / Oculus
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
| **Player Damage & Death** | `PlayerDamage_Slash` | `PreferEms` | Sharp 125–168 Hz directional cut (`ActiveBraking`) |
| | `PlayerDamage_Pierce` | `PreferEms` | Tight `0.14–0.22 m` spread pierce (`ActiveBraking`) |
| | `PlayerDamage_PierceExit` | `SuppressEms` | Opposite-cylinder `(-ux, y, -uz)` exit pulse on deep torso penetration |
| | `PlayerDamage_Blunt` | `PreferEms` / `SuppressEms` | `PreferEms` for normal hits; `BypassLimiter \| SuppressEms` for heavy/boss slams |
| | `PlayerDamage_Lightning` | `PreferEms` | Intense full-body shock (Torso + dual-arm EMS spasm, `BypassLimiter \| ActiveBraking`, high floor even on small mage ticks) |
| | `PlayerDamage_Fire` | `SuppressEms` | Warm undulating `58–92 Hz` Noise wave |
| | `PlayerDamage_Gravity` | `SuppressEms` | Wide `1.25–1.80 m` low-frequency shockwave |
| | `PlayerDeath` | `SuppressEms` | Omnidirectional `(0, 0, 0)`, `spread = 1.40 m`, `BypassLimiter` |
| **Melee, Parry & Shield** | `MeleeHit_Left`, `MeleeHit_Right`, `MeleeHit_TwoHanded` | `PreferEms` (2H torso & wall taps: `SuppressEms`) | Crisp kinetic feedback (`>= 1.6 m/s`, scaled clearly below incoming damage; static wall bumps `< 4.0 m/s` ignored) |
| | `MeleeHitMetal_Left`, `MeleeHitMetal_Right`, `MeleeHitMetal_TwoHanded` | `PreferEms` (2H torso: `SuppressEms`) | Crisp `162–218 Hz` steel/armor clash |
| | `PunchHit_Left`, `PunchHit_Right` | `PreferEms` | Crisp hand-zone unarmed strike (ignores static walls) |
| | `KickHit` | `SuppressEms` | `Feet` zone (`Y = -1.25`) |
| | `MeleeDismember_Left`, `MeleeDismember_Right` | `PreferEms` | Crisp dismemberment/decapitation accent |
| | `WeaponUnstick_Left`, `WeaponUnstick_Right` | `SuppressEms` | Subtle blade pull-out tug |
| | `MeleeParry_Left`, `MeleeParry_Right` | `PreferEms` | Sharp weapon parry clang |
| | `ShieldBlock_Left`, `ShieldBlock_Right` | `PreferEms` | Resonant shield block impact |
| **Archery** | `BowDraw` | `SuppressEms` | Delta-driven gentle upper-back (`Z = -0.95`) + balanced front tension while actively drawing |
| | `BowRelease` | `PreferEms` | Elastic bow-arm + string-hand release snap |
| **Magic & Telekinesis** | `SpellCharge_Fire_Left`, `SpellCharge_Fire_Right` | `SuppressEms` | Warm `62–108 Hz` charge hum |
| | `SpellCharge_Lightning_Left`, `SpellCharge_Lightning_Right` | `PreferEms` + `SuppressEms` | Continuous gentle vibro hum + crisp Anti-Tetanus-safe EMS arc sparks (`44 ms` every `>= 265 ms`) |
| | `SpellCharge_Gravity_Left`, `SpellCharge_Gravity_Right` | `SuppressEms` | Deep `30–54 Hz` gravity pulse |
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
| **Vitals & Environment** | `Heartbeat` | `SuppressEms` | Crisp single-beat ERM-friendly pulse at `(-0.30, 0.65, 0.95)` below 30% HP (`68–112 BPM`, no overlap) |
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

### 2. Populate Local `refs/` (Never Committed — Ignored by `.gitignore`)
Copy the following assemblies from your **PCVR** install (`BladeAndSorcery_Data/Managed/`) — or locally generated stub DLLs from your **Quest Nomad** APK — into `refs/`:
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
- `dist/LibreHaptics-BladeAndSorcery-1.0.0.zip` (containing strictly `LibreHaptics/manifest.json` + `LibreHaptics/LibreHapticsBladeAndSorcery.dll`)
- `dist/LibreHaptics-BladeAndSorcery-1.0.0.zip.sha256`

### 4. Deploy Directly to Connected Meta Quest (USB ADB)
```bash
./deploy_to_quest.sh
```

---

## License

This project is 100% clean-room open source under the **MIT License** — see [LICENSE](LICENSE).
No proprietary Warpfrog / Unity assemblies, APKs, or game assets are included or distributed.
