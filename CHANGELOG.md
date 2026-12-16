# Changelog — RCG2 AI Companion (River City Girls 2)

## v1.1.0
- Fixed `▼ YOU ▼` head indicator to display for 2.5 seconds after swapping characters (matching RCG1) and hide automatically during cutscenes, loading screens, pause menus, boss VS screens, and Game Over (`AlwaysShowYouMarker` optional in config).
- Fixed area door/shop exiting by using continuous hold-interact (`HoldInteractOnly`) without air-punching, exact spherical door trigger overlap (`BoxIntersectSphere`), team-exit filtering (`DoorEntity`, `ShopDoorEntity`, `TsuikoPicstaDoorEntity`), and simulation-side door countdown fallback.
- Restored full RCG1 parity on RCG2's rollback engine: on-screen camera enemy filtering, follow vs. combat distance hysteresis, zero-twitch 2-phase mercy recruiting into **Recruit Slots 1 & 2**, dual recruit assist calls, human-grab swing protection, `Climable` ladder tracking, 3-phase sprint-momentum pit jumps, `Heavy / Y / Triangle` + `Tab` Pause Phone switching, optional `AutoShopHealthItem`, and same-room death rejoin (`AllowRejoinAfterDeath`).
- Upgraded all 10 RCG2 boss encounters to target RCG2's exact boss state-machine classes while prioritizing defeating the boss over following Player 1 (**Ken**, **Marian**, **Provie**, **Blaire**, **Tsuiko**, **Primo**, **Ken & The Dragon Twins**, **Attack Helicopter**, **Three Lab Reactors**, and **Sabu**).

## v1.0.0
- Initial port of RCG AI Companion onto River City Girls 2's deterministic rollback simulation (`BoltLinker` / `SimulationIteration`).
