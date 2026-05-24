// -----------------------------------------------------------------------------
// PlayerController.cs
// -----------------------------------------------------------------------------
// Production-grade first-person controller for NORTHFALL.
//
// Responsibilities:
//   * Read input (via PlayerInputReader) and drive the state machine
//   * Kinematic capsule motor with slope handling, step-up, ground snap
//   * Air control, jump with coyote-time + jump buffer
//   * Swim / wade detection via Water Volume triggers
//   * Stamina pool driven by current state's drain
//   * Head bob, breathing sway, landing impact handed to CameraJuice
//   * Gather input piping to held tool
//   * Death pipeline (ragdoll handoff)
//   * Client-side prediction friendly: all motion is computed from an InputFrame
//     and the resulting state can be re-simulated for reconciliation.
//
// Design choices:
//   * We do NOT use Unity's CharacterController. Its slope/step quirks make
//     game-feel tuning painful. Instead we use a kinematic Rigidbody with a
//     capsule and our own collide-and-slide pipeline.
//   * Movement velocity is split into horizontal + vertical components so we
//     can apply distinct accelerations (ground accel vs gravity).
//   * Floats use World units (meters), seconds, degrees.
// -----------------------------------------------------------------------------

using System.Collections.Generic;
using UnityEngine;
using Northfall.Core;
using Northfall.Vitals;

namespace Northfall.Player
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Rigidbody))]
    [RequireComponent(typeof(CapsuleCollider))]
    public class PlayerController : MonoBehaviour
    {
        // -----------------------------------------------------------------
        // INSPECTOR TUNABLES
        // -----------------------------------------------------------------

        [Header("References")]
        [SerializeField] private Transform cameraRig;          // empty under root, pitches up/down
        [SerializeField] private Transform cameraPivot;        // camera lives here, gets juice offsets
        [SerializeField] private PlayerInputReader inputReader;
        [SerializeField] private CameraJuice juice;
        [SerializeField] private VitalsSystem vitals;
        [SerializeField] private Transform groundCheck;        // origin for ground sphere cast
        [SerializeField] private LayerMask groundMask = ~0;
        [SerializeField] private LayerMask waterMask = 0;

        [Header("Capsule")]
        [SerializeField] private float capsuleRadius = 0.35f;
        [SerializeField] private float standHeight = 1.85f;
        [SerializeField] private float crouchHeight = 1.20f;
        [SerializeField] private float proneHeight = 0.60f;
        [SerializeField] private float capsuleSkin = 0.02f;

        [Header("Ground")]
        [SerializeField] private float maxSlopeDeg = 50f;
        [SerializeField] private float stepHeight = 0.42f;
        [SerializeField] private float groundSnapDistance = 0.35f;
        [SerializeField] private int maxCollideSlideIterations = 5;

        [Header("Jump / Gravity")]
        [SerializeField] private float gravity = -19.6f;
        [SerializeField] private float jumpVelocity = 5.6f;
        [SerializeField] private float coyoteTime = 0.12f;
        [SerializeField] private float fallSafe = 4f;        // below this, no damage
        [SerializeField] private float fallLethal = 15f;     // at this distance, lethal
        [SerializeField] private float terminalVel = -55f;

        [Header("Camera")]
        [SerializeField] private float pitchMin = -89.5f;
        [SerializeField] private float pitchMax = 89.5f;
        [SerializeField] private float crouchTransitionSpeed = 8f;

        [Header("Stamina")]
        [SerializeField] private float staminaMax = 100f;
        [SerializeField] private float staminaRegenIdle = 18f;
        [SerializeField] private float staminaRegenMoving = 6f;
        [SerializeField] private float staminaRegenDelay = 1.2f;

        [Header("Interaction")]
        [SerializeField] private float interactRange = 2.6f;
        [SerializeField] private LayerMask interactMask = ~0;

        // -----------------------------------------------------------------
        // RUNTIME
        // -----------------------------------------------------------------

        private Rigidbody _rb;
        private CapsuleCollider _capsule;
        private PlayerStateMachine _fsm;

        private Vector3 _velocity;                  // world-space, m/s
        private float _yaw, _pitch;
        private float _lastGroundedTime = -10f;
        private float _lastJumpRequestedTime = -10f;
        private float _staminaRegenLockUntil;
        private float _currentCapsuleHeight;
        private float _targetCapsuleHeight;
        private float _fallStartY;
        private bool _wasGroundedLastTick;
        private int _waterVolumeCount;
        private Vector3 _externalImpulse;            // explosions, big hits

        private readonly RaycastHit[] _hitBuf = new RaycastHit[8];
        private readonly Collider[] _overlapBuf = new Collider[8];

        // -----------------------------------------------------------------
        // PUBLIC API (consumed by states + weapons + animator)
        // -----------------------------------------------------------------

        public Vector3 Velocity => _velocity;
        public bool Grounded => Time.time - _lastGroundedTime < 0.01f;
        public bool RecentlyGrounded => Time.time - _lastGroundedTime < coyoteTime;
        public bool InWater => _waterVolumeCount > 0;
        public float Stamina { get; private set; }
        public float StaminaNormalized => Stamina / staminaMax;
        public float NoiseRadius => _fsm.Current?.NoiseRadius ?? 0f;
        public Transform CameraRig => cameraRig;
        public PlayerState State => _fsm.CurrentId;
        public bool IsDead { get; private set; }
        public float CurrentHeight => _currentCapsuleHeight;

        // -----------------------------------------------------------------
        // UNITY LIFECYCLE
        // -----------------------------------------------------------------

        private void Awake()
        {
            _rb = GetComponent<Rigidbody>();
            _capsule = GetComponent<CapsuleCollider>();
            _rb.isKinematic = false;
            _rb.useGravity = false;            // we apply our own
            _rb.constraints = RigidbodyConstraints.FreezeRotation;
            _rb.interpolation = RigidbodyInterpolation.Interpolate;
            _rb.collisionDetectionMode = CollisionDetectionMode.Continuous;
            _capsule.height = standHeight;
            _capsule.radius = capsuleRadius;
            _capsule.center = new Vector3(0f, standHeight * 0.5f, 0f);

            _currentCapsuleHeight = _targetCapsuleHeight = standHeight;
            Stamina = staminaMax;

            _fsm = new PlayerStateMachine();
            void R(PlayerStateBase s) { s.Bind(this, _fsm); _fsm.Register(s); }
            R(new IdleState());
            R(new WalkingState());
            R(new RunningState());
            R(new SprintingState());
            R(new CrouchingState());
            R(new ProneState());
            R(new SwimmingState());
            R(new FallingState());
            R(new GatheringState());
            R(new DeadState());
            _fsm.Init(PlayerState.Idle);
            _fsm.Transitioned += (from, to) => juice?.OnStateChanged(from, to);

            if (vitals != null)
            {
                vitals.OnDied += HandleDeath;
            }
        }

        private void OnDestroy()
        {
            if (vitals != null) vitals.OnDied -= HandleDeath;
        }

        // -----------------------------------------------------------------
        // UPDATE (camera, input gating)
        // -----------------------------------------------------------------

        private void Update()
        {
            if (IsDead) { ApplyCameraTransform(0f); return; }
            float dt = Time.deltaTime;

            var input = inputReader.Read();
            ApplyMouseLook(input.Look, dt);
            _fsm.Tick(dt, input);
            TickHeightTransition(dt);
            TickStamina(dt);
            HandleInteract(input);
            ApplyCameraTransform(dt);
        }

        // -----------------------------------------------------------------
        // FIXED UPDATE (motor)
        // -----------------------------------------------------------------

        private void FixedUpdate()
        {
            if (IsDead) { _rb.linearVelocity = Vector3.zero; return; }
            float dt = Time.fixedDeltaTime;

            var input = inputReader.Read();
            DetectGround(dt);
            _fsm.FixedTick(dt, input);

            // Air / ground transition into the falling state when we lose ground for >tiny epsilon.
            if (!Grounded && _fsm.CurrentId != PlayerState.Falling
                          && _fsm.CurrentId != PlayerState.Swimming
                          && _fsm.CurrentId != PlayerState.Dead)
            {
                _fsm.TransitionTo(PlayerState.Falling);
            }

            ApplyMovement(dt, input);

            // Fall damage on landing
            if (Grounded && !_wasGroundedLastTick)
            {
                HandleLanding();
            }
            _wasGroundedLastTick = Grounded;
        }

        // -----------------------------------------------------------------
        // CAMERA + LOOK
        // -----------------------------------------------------------------

        private void ApplyMouseLook(Vector2 look, float dt)
        {
            _yaw += look.x;
            _pitch -= look.y;
            _pitch = Mathf.Clamp(_pitch, pitchMin, pitchMax);
            transform.rotation = Quaternion.Euler(0f, _yaw, 0f);
            if (cameraRig) cameraRig.localRotation = Quaternion.Euler(_pitch, 0f, 0f);
        }

        private void ApplyCameraTransform(float dt)
        {
            if (cameraRig == null) return;
            // Camera vertical follows capsule height: we want the eye-line to
            // smoothly drop into crouch / rise out of it, not snap.
            float eye = Mathf.Max(0.3f, _currentCapsuleHeight - 0.18f);
            cameraRig.localPosition = new Vector3(0f, eye, 0f);
            juice?.Tick(dt, this);
        }

        // -----------------------------------------------------------------
        // CAPSULE HEIGHT TRANSITION (crouch / prone)
        // -----------------------------------------------------------------

        private void TickHeightTransition(float dt)
        {
            // Target height = state's preferred CameraHeight mapped back to capsule.
            float targetCam = _fsm.Current.CameraHeight;
            _targetCapsuleHeight = _fsm.CurrentId switch
            {
                PlayerState.Prone => proneHeight,
                PlayerState.Crouching => crouchHeight,
                PlayerState.Swimming => crouchHeight,
                _ => standHeight,
            };

            // Block "stand up" if there's a ceiling above. Prevents clipping.
            if (_targetCapsuleHeight > _currentCapsuleHeight && HeadIsBlocked())
                _targetCapsuleHeight = _currentCapsuleHeight;

            _currentCapsuleHeight = Mathf.MoveTowards(_currentCapsuleHeight, _targetCapsuleHeight, crouchTransitionSpeed * dt);
            _capsule.height = _currentCapsuleHeight;
            _capsule.center = new Vector3(0f, _currentCapsuleHeight * 0.5f, 0f);
        }

        private bool HeadIsBlocked()
        {
            Vector3 origin = transform.position + Vector3.up * (_currentCapsuleHeight - capsuleRadius);
            return Physics.SphereCast(origin, capsuleRadius * 0.95f, Vector3.up,
                                      out _, (standHeight - _currentCapsuleHeight) + 0.05f,
                                      groundMask, QueryTriggerInteraction.Ignore);
        }

        // -----------------------------------------------------------------
        // STAMINA
        // -----------------------------------------------------------------

        private void TickStamina(float dt)
        {
            float drain = _fsm.Current.StaminaDrainPerSec;
            if (drain > 0f)
            {
                Stamina -= drain * dt;
                _staminaRegenLockUntil = Time.time + staminaRegenDelay;
            }
            else if (Time.time >= _staminaRegenLockUntil)
            {
                bool moving = _fsm.CurrentId is PlayerState.Walking or PlayerState.Crouching or PlayerState.Prone;
                float regen = moving ? staminaRegenMoving : staminaRegenIdle;
                Stamina += regen * dt;
            }
            Stamina = Mathf.Clamp(Stamina, 0f, staminaMax);

            // Vitals exhaustion further multiplies stamina drain.
            if (vitals != null && vitals.Calories < 200f) Stamina = Mathf.Min(Stamina, staminaMax * 0.5f);
        }

        // -----------------------------------------------------------------
        // GROUND DETECTION
        // -----------------------------------------------------------------

        private RaycastHit _groundHit;

        private void DetectGround(float dt)
        {
            // Sphere cast just below the capsule. The "skin" lets us recognise
            // ground when standing on a slope (small downward bias) without
            // sticking when we want to jump.
            Vector3 origin = groundCheck ? groundCheck.position : transform.position + Vector3.up * capsuleRadius;
            float dist = groundSnapDistance + capsuleSkin;
            if (Physics.SphereCast(origin, capsuleRadius * 0.9f, Vector3.down, out _groundHit, dist,
                                   groundMask, QueryTriggerInteraction.Ignore))
            {
                float angle = Vector3.Angle(_groundHit.normal, Vector3.up);
                if (angle <= maxSlopeDeg)
                {
                    _lastGroundedTime = Time.time;
                    // Snap velocity onto slope plane so we don't bounce going downhill.
                    if (_velocity.y < 0f)
                    {
                        _velocity.y = 0f;
                    }
                }
            }
        }

        // -----------------------------------------------------------------
        // MOVEMENT
        // -----------------------------------------------------------------

        private void ApplyMovement(float dt, in InputFrame input)
        {
            var state = _fsm.Current;

            // Desired horizontal velocity in world space, framed by camera yaw.
            Vector3 wishDir = transform.right * input.Move.x + transform.forward * input.Move.y;
            if (wishDir.sqrMagnitude > 1f) wishDir.Normalize();
            float wishSpeed = state.TargetSpeed;

            // Apply movement vitals modifiers (encumbrance, wounds, temperature stiffness)
            if (vitals != null)
            {
                wishSpeed *= vitals.MovementMultiplier;
            }

            Vector3 wishVel = wishDir * wishSpeed;

            // Horizontal acceleration toward wishVel.
            float accel = state.Acceleration * (Grounded ? 1f : 0.35f);
            Vector3 horiz = new Vector3(_velocity.x, 0f, _velocity.z);
            horiz = Vector3.MoveTowards(horiz, wishVel, accel * dt);

            // Gravity / vertical
            float vy = _velocity.y;
            if (Grounded)
            {
                if (vy < 0f) vy = -2f; // slight downward stick
                if (input.JumpPressed && state.AllowJump && Stamina > 5f)
                {
                    vy = jumpVelocity;
                    _fallStartY = transform.position.y;
                    Stamina -= 8f;
                    _staminaRegenLockUntil = Time.time + staminaRegenDelay;
                    inputReader.ConsumeJump();
                    juice?.OnJump();
                }
            }
            else if (InWater)
            {
                // Buoyancy + slower fall
                vy = Mathf.MoveTowards(vy, -1.2f, 4f * dt);
                if (input.JumpHeld) vy = Mathf.Min(vy + 6f * dt, 2.0f);
            }
            else
            {
                vy += gravity * dt;
                if (vy < terminalVel) vy = terminalVel;
                if (vy > 0f && !input.JumpHeld) vy *= 0.96f; // variable jump height
            }

            _velocity = new Vector3(horiz.x, vy, horiz.z) + _externalImpulse;
            _externalImpulse = Vector3.zero;

            // Track fall start for damage calc.
            if (Grounded || InWater) _fallStartY = transform.position.y;
            else if (_fallStartY < transform.position.y) _fallStartY = transform.position.y;

            // Collide-and-slide.
            Vector3 motion = _velocity * dt;
            Vector3 final = CollideAndSlide(transform.position, motion, maxCollideSlideIterations);
            _rb.MovePosition(final);

            // Re-derive velocity from achieved motion so collisions feed back.
            Vector3 achieved = (final - transform.position) / Mathf.Max(dt, 1e-5f);
            _velocity = new Vector3(achieved.x, vy, achieved.z);
        }

        // Iterative collide-and-slide. Robust against corners, slopes, and steps.
        private Vector3 CollideAndSlide(Vector3 pos, Vector3 motion, int iterations)
        {
            for (int i = 0; i < iterations && motion.sqrMagnitude > 1e-7f; i++)
            {
                Vector3 p1 = pos + Vector3.up * capsuleRadius;
                Vector3 p2 = pos + Vector3.up * (_currentCapsuleHeight - capsuleRadius);
                Vector3 dir = motion.normalized;
                float dist = motion.magnitude + capsuleSkin;

                if (Physics.CapsuleCast(p1, p2, capsuleRadius, dir, out var hit, dist,
                                        groundMask, QueryTriggerInteraction.Ignore))
                {
                    // Try to step up if obstacle is below stepHeight and the ledge is flat enough.
                    if (TryStepUp(pos, motion, hit, out var stepped))
                    {
                        pos = stepped;
                        // Remaining motion: project on horizontal plane.
                        motion = Vector3.ProjectOnPlane(motion, Vector3.up) * Mathf.Max(0f, dist - hit.distance) / Mathf.Max(dist, 1e-5f);
                        continue;
                    }

                    float advance = Mathf.Max(hit.distance - capsuleSkin, 0f);
                    pos += dir * advance;
                    // Slide along surface plane.
                    motion = Vector3.ProjectOnPlane(motion - dir * advance, hit.normal);

                    // Prevent climbing surfaces steeper than maxSlope by killing upward component.
                    float ang = Vector3.Angle(hit.normal, Vector3.up);
                    if (ang > maxSlopeDeg && motion.y > 0f) motion.y = 0f;
                }
                else
                {
                    pos += motion;
                    motion = Vector3.zero;
                }
            }
            return pos;
        }

        private bool TryStepUp(Vector3 pos, Vector3 motion, RaycastHit blocker, out Vector3 stepped)
        {
            stepped = pos;
            if (!Grounded) return false;
            if (motion.y > 0.01f) return false;
            if (blocker.normal.y > 0.4f) return false; // mostly flat hit -> floor, not a step

            Vector3 upTo = pos + Vector3.up * stepHeight;
            Vector3 p1 = upTo + Vector3.up * capsuleRadius;
            Vector3 p2 = upTo + Vector3.up * (_currentCapsuleHeight - capsuleRadius);
            Vector3 dir = new Vector3(motion.x, 0f, motion.z).normalized;
            float dist = Mathf.Max(0.05f, new Vector3(motion.x, 0f, motion.z).magnitude + capsuleSkin);

            // Probe forward at stepped-up height.
            if (Physics.CapsuleCast(p1, p2, capsuleRadius, dir, out _, dist,
                                    groundMask, QueryTriggerInteraction.Ignore))
                return false;

            // Drop back down onto the step surface.
            Vector3 dropFrom = upTo + dir * dist;
            if (Physics.Raycast(dropFrom + Vector3.up * 0.05f, Vector3.down, out var floor, stepHeight + 0.1f,
                                groundMask, QueryTriggerInteraction.Ignore))
            {
                stepped = floor.point;
                return true;
            }
            return false;
        }

        // -----------------------------------------------------------------
        // LANDING + FALL DAMAGE
        // -----------------------------------------------------------------

        private void HandleLanding()
        {
            float fallDist = Mathf.Max(0f, _fallStartY - transform.position.y);
            if (fallDist <= fallSafe) { juice?.OnLand(fallDist / fallSafe); return; }
            float t = Mathf.InverseLerp(fallSafe, fallLethal, fallDist);
            float dmg = Mathf.Lerp(5f, 100f, t * t);
            juice?.OnLand(Mathf.Clamp01(t + 0.2f));
            if (vitals != null) vitals.ApplyDamage(dmg, DamageType.Fall, transform.position, Vector3.up, false, null);
        }

        // -----------------------------------------------------------------
        // INTERACTION
        // -----------------------------------------------------------------

        private IInteractable _hoveredInteractable;

        private void HandleInteract(in InputFrame input)
        {
            if (cameraRig == null) return;
            Ray ray = new Ray(cameraRig.position, cameraRig.forward);
            if (Physics.Raycast(ray, out var hit, interactRange, interactMask, QueryTriggerInteraction.Collide))
            {
                var newHover = hit.collider.GetComponentInParent<IInteractable>();
                if (newHover != _hoveredInteractable)
                {
                    _hoveredInteractable?.OnHoverEnd(this);
                    _hoveredInteractable = newHover;
                    _hoveredInteractable?.OnHoverBegin(this);
                }
                if (input.InteractPressed && _hoveredInteractable != null)
                {
                    _hoveredInteractable.OnInteract(this);
                }
            }
            else if (_hoveredInteractable != null)
            {
                _hoveredInteractable.OnHoverEnd(this);
                _hoveredInteractable = null;
            }
        }

        // -----------------------------------------------------------------
        // WATER VOLUMES
        // -----------------------------------------------------------------

        private void OnTriggerEnter(Collider other)
        {
            if (((1 << other.gameObject.layer) & waterMask) != 0)
            {
                _waterVolumeCount++;
                vitals?.ApplyWetness(0.6f);
                if (_fsm.CurrentId != PlayerState.Dead) _fsm.TransitionTo(PlayerState.Swimming);
            }
        }

        private void OnTriggerExit(Collider other)
        {
            if (((1 << other.gameObject.layer) & waterMask) != 0)
            {
                _waterVolumeCount = Mathf.Max(0, _waterVolumeCount - 1);
            }
        }

        // -----------------------------------------------------------------
        // EXTERNAL IMPULSES (knockback, explosions)
        // -----------------------------------------------------------------

        public void ApplyImpulse(Vector3 velocity)
        {
            _externalImpulse += velocity;
            _staminaRegenLockUntil = Time.time + staminaRegenDelay;
        }

        // -----------------------------------------------------------------
        // DEATH
        // -----------------------------------------------------------------

        private void HandleDeath(DeathEvent evt)
        {
            if (IsDead) return;
            IsDead = true;
            _fsm.TransitionTo(PlayerState.Dead);
            _velocity = Vector3.zero;
            _rb.linearVelocity = Vector3.zero;
            _rb.isKinematic = true;
            juice?.OnDeath();
        }

        public void OnEnteredDead()
        {
            // Hook for ragdoll handoff; the RagdollController listens to DeathEvent
            // already, this is just for any controller-local cleanup.
        }
    }

    public interface IInteractable
    {
        string HoverPrompt { get; }
        void OnHoverBegin(PlayerController p);
        void OnHoverEnd(PlayerController p);
        void OnInteract(PlayerController p);
    }
}
