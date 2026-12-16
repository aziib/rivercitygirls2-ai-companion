# River City Girls 2 — AI Companion Mod (`RCG2Companion`)

Bring an intelligent **AI Co-op Partner** into single-player **River City Girls 2** (PC).  
Built natively on RCG2's deterministic rollback simulation, the AI joins automatically as local **Player 2** and plays through real controller inputs—using your partner's full RCG2 moveset, Guard Crushes, unlocked dojo skills, accessories, stats, and level.

> **Download Release Mod:** Grab **`RCG2-AICompanion-v1.1.0.zip`** from the [**Releases page**](https://github.com/aziib/rivercitygirls2-ai-companion/releases/latest) to install without compiling.  
> *(Looking for the **River City Girls 1** version? See [**rivercitygirls-ai-companion**](https://github.com/aziib/rivercitygirls-ai-companion).)*

---

## Features

- **Automatic Co-op AI Drop-In (`F8` Toggle):** Drops in cleanly as local Player 2 in single-player campaigns without requiring a second controller. Press **`F8`** anytime to toggle the AI off/on (turning it off frees Player 2 for local co-op).
- **Live Character Swapping / Tag System (`Select` / `Tab`):**
  - Swap live gameplay control seamlessly between P1 and P2 mid-fight (suppresses the Select map shortcut while the companion is active).
  - Brief **2.5-second** 2.5D head marker (`▼ YOU ▼`) projected via RCG2's `TwoP5.Global.ProjectPos` + `GameplayCamera` whenever you swap characters (optional `AlwaysShowYouMarker` in config).
  - Automatic failover to your living partner if the character you control goes down, plus same-room death rejoin (`AllowRejoinAfterDeath`, default `10s`).
- **Manual Shop, Pause Phone & Hideout Control for AI:**
  - **Shops & Dojos (`UI_Shop`):** On the AI partner's shopping turn, Player 1's controller/keyboard natively buys, equips, stashes, or backs out when done (with optional `AutoShopHealthItem` fallback in config).
  - **Pause Phone (`UI_CellPhone`):** Press **`Tab`**, **`Heavy Attack` (`Y` / `Triangle`)**, **`Select`**, **`LT`**, or **`RT`** inside the Pause Phone to switch between P1 and P2—manually eat pocket food items, swap equipped accessories, inspect moves, or cleanly **Save & Quit** from either tab.
  - **Hideout Menus:** Character Select, Recruits, and Storage work seamlessly whether controlling P1 or P2.
- **Critical-HP Auto-Heal:** Automatically consumes the best healing food item from the AI's pocket when HP falls below `30%` (`40%` during Sabu), deducting it cleanly from save-slot inventory.
- **Full RCG2 Combat Kit, Dual Mercy Recruits & Co-op Etiquette:**
  - Light/heavy combos, **Guard Crush / Heavy** against blocking enemies, Specials, Z-dodges, enemy-grab breakout mashing, and timed Block/Parry.
  - **Dual-Slot Mercy Recruiting:** Approaches begging enemies (`BeggingIconEntity`) with a zero-twitch 2-phase front grab and recruits them into **Recruit Slots 1 & 2** instead of finishing them off.
  - Summons both **Recruit Slot 1 & Slot 2** assists (`LBumper2` / `RBumper2`) when off cooldown.
  - **Human Grab Protection:** Checks its front swing area and never punches enemies currently grabbed by you.
  - **Smart On-Screen Sight & Follow Hysteresis:** Ignores off-screen spawns; follows closely (`1.6u`) only when no enemies are in sight, and stays locked on fights unless you move far away or change floors.
  - **Ally Stomp-Revive:** Rushes over and stomps to revive you whenever you are knocked down.
- **Map-Aware Navigation:**
  - **Area & Shop Exits:** Holds continuous interact (`HoldInteractOnly`) inside exact door trigger bounds (`DoorEntity`, `ShopDoorEntity`, `TsuikoPicstaDoorEntity`) so the AI leaves areas and enters shops right with you.
  - **NavMesh, Pits & Momentum Jumps:** Combines NavMesh + `OffMeshLink`s with `PitEntity`/wall probes, Z-lane obstacle detours, and 3-phase sprint-momentum pit jumps (`Back Up → Sprint → Full Held Jump`).
  - **Ladder Climbing (`Climable`):** Tracks the exact ladder you climb to follow you up and down vertical floors.
- **Boss-Focused AI Tactics (All 10 RCG2 Boss Encounters):**  
  Prioritizes **defeating the boss over following Player 1** using RCG2's exact boss state-machine classes:
  1. **Ken (Mall):** Shelters inside Ken's shield pocket during **Panic Fire**, dodges Shooting Gallery / Gun lanes & bodyguards, Guard Crushes blocks, and bursts dizzy / tired / post-dash windows.
  2. **Marian:** Jumps onto safe `TW_PlatformEntity` platforms during **Toxic Wasted** acid floods, jumps Crasher shockwaves, dodges K.O. Cutter charges & thrown barrels, bursts wall-hit/taunt openings, and uses aerial 2-hit hit-and-run against super-armor.
  3. **Provie:** Jumps over expanding `BulletEntity_ProvieHeatWave` floor fire rings, sidesteps center lasers, spaces out breakdance spins, and bursts `Provie_Dizzy`.
  4. **Blaire:** Timed **parries** (`RBumper`) incoming `BlaireD20` dice back at her, clears *Death* zombies while her D20 shield is active, and dodges Magician, Apple Tater, and Tarot hazards.
  5. **Tsuiko:** Actively fights through **Picstaview retro stages** and exits `TsuikoPicstaDoorEntity`, escapes glowing `TsuikoElectroFloor` & `TsuikoFirewallRow`, retreats from slamming `TsuikoDronePunch` arms, dodges lasers & sky crosshairs, clears C.A.T.S. shield bots, and bursts `CheckPhone` / `StopAtStation`.
  6. **Primo:** Enforces a `3.25u` **wakeup spice standoff** on every knockdown and Knife Spin, jump-attacks him off the flying **Applause** sign, jumps floor flames, and evades Flamenco dancers, Boom Mic, and Camera Crew.
  7. **Ken & The Dragon Twins (Rematch):** Keeps primary focus strictly on **Ken** while dodging Ryuichi & Ryuji's shurikens, flying slashes, and Ken's rematch Panic Fire lobbed grenades.
  8. **Attack Helicopter ("Get Da Choppah!"):** Executes a 5-priority grenade loop—evades missiles/bombs → lines up & throws held `"Grenade"` at the chopper → picks up ground grenades → hunts grenade-carrying thugs → thins regular thugs.
  9. **Three Lab Reactors (Food / Magic / Tech):** Targets `BossOrbBreakableEntity` directly while evading `BossOrbAttackWave` / `BossOrbBallAttack` pulses and peeling crowding mobs.
  10. **Sabu (Final Boss):** Shelters behind strong **`KB_PillarEntity`** pillars (`!m_isWeakPillar`) during `Sabu_KiBlast`, bursts `Sabu_KiBlastTired` / `RagingMiss` / `KiTaunt`, escapes `Sabu_BlackholeActive` & debris, evades Raging Advance / Dive Punch / Gun Sweeps, ignores fake `SabuCloneEntity` decoys, uses disciplined 2-hit bursts, and raises critical auto-heal threshold to `40%`.

---

## Requirements

1. **River City Girls 2** (PC, 64-bit — Steam / GOG).
2. **BepInEx 5.x (`win_x64`)** — tested with **BepInEx 5.4.23.x (x64)**.  
   Download **`BepInEx_win_x64_5.4.23.x.zip`** from the official [BepInEx Releases page](https://github.com/BepInEx/BepInEx/releases) *(use BepInEx **5** x64, not BepInEx 6 or x86)*.

---

## How to Install

### Step 1 — Install BepInEx 5 (x64)
1. Open your **River City Girls 2** installation folder (the folder containing `RCG2.exe`).
   - *Steam:* Right-click **River City Girls 2** → **Manage** → **Browse local files**.
2. Extract `BepInEx_win_x64_5.4.23.x.zip` directly into that folder so `winhttp.dll`, `doorstop_config.ini`, and the `BepInEx` folder sit next to `RCG2.exe`.
3. Launch `RCG2.exe` once to the title screen and close it so BepInEx generates `BepInEx/plugins` and `BepInEx/config`.

### Step 2 — Install the AI Companion Release Mod
1. Download **`RCG2-AICompanion-v1.1.0.zip`** from [**Releases**](https://github.com/aziib/rivercitygirls2-ai-companion/releases/latest).
2. **Manual Install:** Extract the zip directly into your **River City Girls 2** game folder so `RCG2Companion.dll` sits at:
   ```text
   <RiverCityGirls2 Folder>/BepInEx/plugins/RCG2Companion/RCG2Companion.dll
   ```
3. **Mod Manager (Vortex / Mod Organizer 2):** Install `RCG2-AICompanion-v1.1.0.zip` directly—the archive is already structured as `BepInEx/plugins/RCG2Companion/RCG2Companion.dll`.

### Uninstallation
Delete `<RiverCityGirls2 Folder>/BepInEx/plugins/RCG2Companion/` (and optionally `<RiverCityGirls2 Folder>/BepInEx/config/com.claude.rcg2companion.cfg`).

---

## How to Use the Mod

### 1. Joining & Toggling the AI Partner (`F8`)
- Start or load any single-player campaign save from the main menu normally. Once gameplay starts, the AI automatically drops in on **Player 2**.
- *(Want to change which playable character the AI uses? Visit any **Hideout** in-game to swap characters for either slot!)*
- Press **`F8`** anytime to toggle the AI **OFF** or **ON**:
  - Turning it **OFF** removes the AI so a second human player can join locally.
  - Turning it **ON** drops the AI companion right back in.

### 2. Swapping Characters Mid-Fight (`Select` / `Tab`)
- During gameplay, press **`Select`** (`Back` / `View` / `Share` / `Minus` on gamepad) or **`Tab`** on keyboard to swap control between Player 1 and Player 2 live.
- A floating **`▼ YOU ▼`** head indicator appears above your newly controlled character for **2.5 seconds**.
- *(Need the map while the AI is active? Open the Pause Phone normally with `Start` / `Esc` and view the Map app, since `Select` acts as your instant character-tag button during gameplay.)*
- If the character you are controlling is defeated, control automatically shifts to your surviving partner.

### 3. Shopping & Dojos on the AI's Turn
- Enter any shop, restaurant, accessory store, or dojo.
- After you finish Player 1's shopping turn, RCG2 queues the **AI partner's turn**:
  - **Your controller/keyboard automatically drives the AI's shop menu!** Buy food to fill the AI's pocket inventory, buy/equip accessories, unlock dojo moves, or press **Back / Cancel** when done.
  - *(Prefer automatic AI shopping? Set `AllowManualShopControl = false` and `AutoShopHealthItem = true` in the config so the AI buys an affordable healing item and exits automatically.)*

### 4. Managing the AI's Pause Phone, Pocket Items & Save/Quit
- Open the Pause Phone (`Start` / `Esc`).
- Press **`Tab`** (keyboard), **`Heavy Attack`** (`Y` on Xbox / `Triangle` on PlayStation), **`Select`**, **`LT`**, or **`RT`** to switch the Pause Phone between **Player 1** and **Player 2 (AI)** (a banner at the top confirms when you are controlling the AI's phone).
- While viewing the AI's phone, you can:
  - Open **Inventory / Food** to manually heal the AI using its pocket items.
  - Open **Accessories** to equip or swap the AI's gear.
  - Check **Moves**, **Map**, or **Quests**, or select **Quit to Title** from either tab cleanly.

### 5. Combat, Dual Recruits, Auto-Heal, Doors & Boss Fights
- **Auto-Heal:** Keep food stocked in the AI's pocket—when its HP drops to `30%` or below (`40%` vs. Sabu), it automatically consumes the best healing item.
- **Dual Mercy Recruits:** When an enemy begs for mercy, the AI approaches from the front without hitting them, recruits them into **Recruit Slot 1 or 2**, and summons both assists in battle.
- **Area Exits, Ladders & Pits:** Walk into doorways, climb ladders, or sprint-jump across pits normally—the AI drops combat to hold interact at the doorway with you, climbs ladders behind you, and performs sprint-momentum jumps over gaps.
- **Boss Fights:** Against all 10 RCG2 bosses, the AI automatically prioritizes **boss mechanics and defeating the boss** over following close behind you.

---

## Controls Quick Reference

| Input (Gamepad / Keyboard) | Where | Action |
|---|---|---|
| **`F8`** | Anytime in-game | Toggle AI Companion **ON / OFF** |
| **`Select`** (`Back` / `View` / `Share` / `Minus`) or **`Tab`** | Gameplay | Swap live character control between P1 and P2 |
| **`Heavy Attack`** (`Y` / `Triangle`), **`Tab`**, **`Select`**, **`LT`**, or **`RT`** | Pause Phone | Switch Pause Phone control between P1 and P2 (AI) |
| **Standard Menu Controls** | Shop / Dojo (AI's Turn) | Buy/equip/stash items or dojo moves for the AI, or press Back to finish |

---

## Configuration

After launching the game once with the mod installed, edit:
```text
<RiverCityGirls2 Folder>/BepInEx/config/com.claude.rcg2companion.cfg
```
*(Close the game before editing.)*

| Section | Settings |
|---|---|
| **`[General]`** | `EnableOnStart` (`true`), `ToggleKey` (`F8`) |
| **`[Controls]`** | `SwapCharacterKey` (`Tab`), `AllowSelectSwapOnGamepad` (`true`) |
| **`[HUD]`** | `ShowStatusToasts` (`true`), `ShowYouMarkerOnSwap` (`true`), `AlwaysShowYouMarker` (`false`), `DebugOverlay` (`false`) |
| **`[Behaviour]`** | `FollowDistance` (`1.6`), `LeashDistance` (`7`), `ReturnDistance` (`5`), `TeleportDistance` (`14`), `BlockSkill` (`0.72`), `ComboInterval` (`0.16`), `UseSpecials` (`true`), `SpecialMeterThreshold` (`0.45`), `RecruitBeggingEnemies` (`true`), `UseRecruitSupport` (`true`), `RevivePlayer` (`true`) |
| **`[Items]`** | `AllowManualShopControl` (`true`), `AutoShopHealthItem` (`false`), `AllowManualPhoneControl` (`true`), `SwitchPhoneKey` (`Tab`), `AutoConsumeHealthItem` (`true`), `CriticalHealthThreshold` (`0.30`) |
| **`[Navigation]`** | `FollowMapExit` (`true`), `AvoidPitsAndWalls` (`true`) |
| **`[Bosses]`** | `PreferBossFocus` (`true`) |
| **`[Respawn]`** | `AllowRejoinAfterDeath` (`true`), `RejoinDelay` (`10`) |

---

## Building from Source

Requires the **.NET SDK** (targets `net472`) and an installed copy of **River City Girls 2** with **BepInEx 5 (x64)** unpacked in the game folder:

```powershell
dotnet build RCG2Companion.csproj -c Release -p:GameDir="C:\Path\To\RiverCityGirls2"
```

The built `RCG2Companion.dll` is output to `bin/Release/net472/RCG2Companion.dll` (and automatically copied to `<GameDir>/BepInEx/plugins/RCG2Companion/` when `<GameDir>/BepInEx` exists).

---

## Troubleshooting

- **AI doesn't join / mod doesn't load:**
  1. Confirm you installed **BepInEx 5 (`win_x64`)**—not `x86` and not BepInEx 6.
  2. Check that the DLL is at `<Game Folder>/BepInEx/plugins/RCG2Companion/RCG2Companion.dll`.
  3. Open `<Game Folder>/BepInEx/LogOutput.log` and confirm `RCG2 AI Companion v1.1.0 loaded!` appears.
- **Playing 2-player local co-op / online co-op:** Press **`F8`** to toggle the AI companion off (online sessions are automatically left untouched by the AI).

---

## Credits & License

- Built with [**BepInEx 5**](https://github.com/BepInEx/BepInEx) and [**HarmonyX**](https://github.com/BepInEx/HarmonyX).
- **AI Assistance Disclosure:** Code and documentation were developed with AI coding assistance (Google Antigravity / Gemini & Claude).
- **License:** [GNU General Public License v3.0 (GPL-3.0)](LICENSE). Mod source code only; no original game assets or game binaries are distributed.
