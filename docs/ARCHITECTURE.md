# NORTHFALL — Technical Architecture

> Target: AAA-indie scope, Unity 2022.3+ / HDRP, server-authoritative multiplayer with client prediction, ~100 concurrent players per shard.

---

## 1. Architectural Philosophy

We use a **hybrid Component + Service + Event** architecture:

- **MonoBehaviours** are the unit of composition. Each behaviour owns one concern (vitals, inventory, equipment, building, networking).
- **Pure C# services** live behind interfaces and are resolved via a lightweight `ServiceLocator`. They are unit-testable, headless-runnable, and survive scene loads.
- **A typed `EventBus`** decouples cross-cutting concerns. The damage system never references the UI; the UI subscribes to `DamageReceivedEvent` and updates itself. This keeps the dependency graph acyclic.
- **ScriptableObject data assets** describe items, recipes, building tiers, weapon ballistics, biomes. Designers tune values without touching code.
- **State Machines** (`Player/States/`) encode behaviour graphs. Each state owns enter/exit/tick — no booleans piling up.
- **Server-authoritative** is the rule. Clients predict; the server reconciles. Damage, resource granting, and structure placement are *always* validated server-side.

```
+---------------------+        +-----------------------+
|   Unity Scene       |        |   Pure C# Services    |
|  (MonoBehaviours)   |<------>|  (ServiceLocator)     |
|                     |        |  - SaveService        |
|  Player, World,     |        |  - WorldClock         |
|  Building, Mobs     |        |  - LootTableService   |
+----------+----------+        |  - NetworkService     |
           |                   +-----------+-----------+
           v                               |
       +-------+                           v
       |EventBus|<--- typed pub/sub --->[UI / Audio / Analytics / Quests]
       +-------+
```

---

## 2. System Interaction Map

### 2.1 Frame-tick order (client)

1. **Input** (raw + buffered) → `InputService`
2. **Player FSM tick** → state decides locomotion, gathering, ADS, etc.
3. **`PlayerController.Move()`** → kinematic character motor, predicted on client
4. **`WeaponController.Tick()`** → fire, reload, sway, recoil
5. **`VitalsSystem.Tick()`** → metabolism delta over `Time.deltaTime` (capped)
6. **Camera juice** → recoil kick, breath sway, hit shake, footstep bob, FOV punch
7. **UI poll** → reads vitals, ammo, hotbar from cached snapshots

### 2.2 Server tick (20 Hz authoritative)

1. Apply client input commands (with timestamp + sequence #)
2. Run physics step (deterministic substep for projectiles)
3. Validate placement / damage requests
4. Run stability solver for dirty building chunks
5. Snapshot world → delta-compress → broadcast
6. Persist dirty entities to save store every N seconds

### 2.3 Cross-system events (selected)

| Producer | Event | Consumers |
|---|---|---|
| `Projectile` | `HitEvent` | `DamageReceiver`, `HitMarkerUI`, `AudioOneShot`, `Analytics` |
| `VitalsSystem` | `DeathEvent` | `RagdollController`, `LootSpawner`, `Respawn UI`, `EventBus` |
| `BuildingPlacement` | `PiecePlacedEvent` | `StabilitySystem`, `TerritoryService`, `SaveService` |
| `Weapon.Fire` | `MuzzleFlashEvent` | `CameraJuice`, `AudioSystem`, `NPCAlertness` |
| `Temperature` | `WetnessChanged` | `Vitals` (hypothermia rate), `ClothingRenderer` |

---

## 3. Multiplayer Model

- **Server-authoritative** with **client-side prediction** for movement and a **lag-compensated hit registry** for combat.
- Movement uses sequence-stamped `MoveCommand` packets; the server re-simulates from the last acknowledged state on misprediction.
- Projectiles are **simulated on both client (visual) and server (authoritative)**. Hit confirmation is server-side; clients show "soft hits" (predicted hitmarker) confirmed/cancelled on next ack.
- **Lag compensation:** server stores a 1 sec ring buffer of hitbox transforms per player. On a hit request at client time `t`, the server rewinds hitboxes to `t - rtt/2 - interpolationDelay` before raycasting.
- **Interest management:** spatial grid (64m cells); a player receives updates for entities in their cell + 1-ring neighbours.

---

## 4. Data Model (selected ScriptableObjects)

```
ItemDefinition           : id, displayName, icon, weight, maxStack, durabilityMax, category
ToolDefinition : Item    : gatherMultipliers[ResourceType], hitDamage, attackRate
WeaponDefinition: Item   : BallisticProfile, RecoilProfile, magSize, fireMode, ergonomics, audio
BuildingTier             : tier, hpMax, decayRate, upgradeCost[], materialIcon, footprint
RecipeDefinition         : inputs[], output, craftSeconds, requiredWorkbench
BiomeDefinition          : ambientTemp, humidity, radiationBase, fog, postFXProfile
```

Designers iterate by tweaking these without recompiling.

---

## 5. Performance Budget (per 16.6 ms frame, 60 fps target)

| Subsystem | Budget (ms) |
|---|---|
| Rendering | 7.0 |
| Physics | 2.0 |
| AI + animation | 2.5 |
| Networking | 1.0 |
| Gameplay scripts | 2.0 |
| GC + misc | 0.5 |
| Headroom | 1.6 |

Hot loops use `Burst` + `Jobs` where possible (stability solver, projectile sweep, terrain LOD).

---

## 6. The "Juice" Principles

Game feel rules followed throughout the code:

1. **Every player action emits a multi-channel feedback pulse**: animation, sound, particle, haptic, screen shake, post-FX. Never one without the others.
2. **Anticipation + impact + follow-through.** Animation curves use ease-out for impact, ease-in for windup.
3. **Critical hits are LOUD.** Headshot ≠ bodyshot — different sound, different shake amplitude, different hitmarker.
4. **No silent failures.** Can't place a structure? Red ghost + denial blip. Out of ammo? Distinctive click. Cold? Breath fog + UI tremor.
5. **Punchy first 100 ms.** Recoil kick, FOV snap, and camera roll all peak inside 80 ms of trigger pull, then settle on a curve.

---

## 7. Testing & Tooling

- **EditMode tests** for vitals math, stability solver, recoil pattern playback, inventory weight.
- **PlayMode tests** for placement collision, snapping correctness, damage propagation.
- **Headless server harness** for load tests (200 simulated bots).
- **Debug overlays** toggled via `~`: stability graph, hitbox view, projectile traces, FSM state, vitals graph, net jitter.

---

## 8. What's implemented in this drop

The four scripts the brief explicitly requests are delivered in **production form**. They are deeply commented, edge-case hardened, allocate near-zero per frame, and assume a server-authoritative context. See `Assets/Scripts/` and the per-file headers.

Files exist as plain `.cs` source — the Unity scenes / prefabs / .meta files are intentionally out of scope for this blueprint drop.
