# Project: NORTHFALL

A modular, AAA-indie scoped **3D Survival Sandbox** blueprint inspired by *Rust*, *DayZ*, and *The Forest*. This repository contains the **technical architecture** and the **core foundational codebase** for the most performance-critical and design-defining systems of the game.

> **Engine target:** Unity 2022.3 LTS+ (HDRP recommended) with Mirror / Fish-Networking for replication.
> Code is engine-agnostic in spirit — the architectural patterns translate to Unreal/Godot with minor adaptation.

---

## What's inside

| Path | Purpose |
| --- | --- |
| [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md) | High-level system breakdown, data flow, multiplayer model, threading model, juice principles. |
| [`docs/SYSTEMS_OVERVIEW.md`](docs/SYSTEMS_OVERVIEW.md) | Per-feature deep dive (building, vitals, gunplay, gathering, crafting). |
| `Assets/Scripts/Core/` | Event bus, service locator, deterministic time, pools, math utilities. |
| `Assets/Scripts/Player/` | First-person controller, FSM, camera juice, input. |
| `Assets/Scripts/Vitals/` | Metabolism, temperature, radiation, bleeding, damage pipeline. |
| `Assets/Scripts/Building/` | Socket snapping, stability solver, placement, tool cupboard, decay. |
| `Assets/Scripts/Weapons/` | Physics-based ballistics, recoil patterns, ADS, weapon sway. |
| `Assets/Scripts/Networking/` | Lag compensation, server-auth damage, predicted movement. |

The four scripts the task brief explicitly asks for are delivered in **production-grade** form (no truncation, no placeholders):

1. **Player Controller + Vitals** → `PlayerController.cs`, `PlayerStateMachine.cs`, `VitalsSystem.cs`, `CameraJuice.cs`
2. **Modular Building & Snap System** → `BuildingPlacementController.cs`, `StabilitySystem.cs`, `BuildingSocket.cs`, `BuildingPiece.cs`
3. **Ballistic Weapon System** → `RangedWeapon.cs`, `BallisticsSimulator.cs`, `RecoilPattern.cs`, `WeaponSwayController.cs`

See [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md) for the full breakdown.
