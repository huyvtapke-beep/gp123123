# NORTHFALL — Systems Overview

A per-feature deep dive complementing `ARCHITECTURE.md`.

---

## Modular Base Building

- **Sockets** are local-space transforms on every building piece, tagged by type (`FoundationEdge`, `WallTop`, `WallSide`, `FloorEdge`, `DoorwayFrame`, `RoofPeak`, `Pillar`). A `BuildingSocket` component exposes its type, world pose, and a "occupied by" reference.
- **Placement** raycasts from camera; on hit, the placement controller queries a spatial registry for the nearest compatible socket inside a tolerance volume. The ghost preview snaps to the socket pose, colored green/red by validity.
- **Stability** is a graph problem. Foundations have stability `1.0`. Every non-foundation piece inherits the *max* stability of its supporting neighbours minus a per-tier decay term. Pieces with stability ≤ 0 collapse — and trigger a propagation pass on their dependents. The solver runs **dirty-only**: only chunks containing a changed piece re-evaluate, batched once per network tick.
- **Tool Cupboard (TC)** owns a radius (~30 m) and a resource ledger. Every piece inside the radius ticks decay; if the TC ledger is empty when the tick happens, hp drains until destruction.
- **Upgrade** is a radial-menu interaction — the menu is data-driven from `BuildingTier` assets. Upgrading consumes resources from the player + bumps tier, hp, decay rate, and material.

## Vitals & Survival

Five tightly-coupled subsystems:

1. **Metabolism** — `calories` and `hydration` decay over time, scaled by activity (run = 2.5×, swim = 3×). Below thresholds, health drains.
2. **Health** — base regen requires `calories > 500` AND `hydration > 30%` AND no recent damage in 5 sec.
3. **Bleeding** — wounds carry a `bleedRate`. Bandages reduce; tourniquets stop. Visual: blood drip particle + red vignette pulse.
4. **Temperature** — driven by `(biomeAmbient + clothingInsulation - wetness*windFactor - radiationHeat)`. Hypo at <30 °C body, hyper at >39 °C. Both drain health and tunnel-vision the camera.
5. **Radiation** — accumulates inside rad zones (data driven). Cleared by anti-rad pills + over-time decay outside zones. Triggers vomit animation at high values, then health drain.

A single `VitalsSystem` orchestrates all five, exposes a clean API (`ApplyDamage`, `ApplyWetness`, `Heal`, `SetFood`), and fires events through the EventBus.

## Gunplay

- **Ballistics** is physics-based: each projectile carries `velocity`, `gravity`, `dragCoefficient`, `mass`. Integrated with sub-stepped Euler. Tracers / trails are visual-only.
- **Recoil pattern** = `AnimationCurve` per axis + procedural multiplicative jitter clamped by `ergonomics`. Designers author per-weapon `RecoilProfile` assets matching the "X-pattern" feel of competitive shooters.
- **Sway** has three layers: idle breath sway (Perlin), movement sway (velocity-driven), and ADS dampening.
- **Hit registration** is server-authoritative with lag compensation. Client shows a soft hitmarker on predicted hit; gets confirmed/cancelled by server.
- **Camera juice** on fire: micro-FOV punch, screen kick, recoil up, mag light pulse, gun-side hand IK kick.

## Gathering

- Nodes (`ResourceNode`) carry a `BonusZone` — a small collider that ramps the multiplier from 1× to 2.5× over the swing animation's anticipation window. Designers paint these so each rock has a hand-placed "sweet spot."
- Trees use a `TreeFell` component that, on hp = 0, computes a hinge direction from accumulated hit normals and triggers a `Rigidbody` log with a custom collider chain.

## Inventory & Crafting

- Slot-based with per-slot icons. Weight is computed from item × quantity. Over-encumbered halves stamina regen.
- **Crafting queue** is a priority list of `CraftJob` items ticking on a coroutine; cancelling refunds.
- **Tech tree** unlocked by feeding `BlueprintFragment` items into a `Researcher` station; Workbench level gates recipes.

---

## See Also

- `Assets/Scripts/Player/` — controller + FSM + camera juice
- `Assets/Scripts/Vitals/` — VitalsSystem
- `Assets/Scripts/Building/` — placement + stability
- `Assets/Scripts/Weapons/` — ballistics + recoil
