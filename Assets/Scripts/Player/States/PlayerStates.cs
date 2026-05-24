// -----------------------------------------------------------------------------
// PlayerStates.cs
// -----------------------------------------------------------------------------
// All concrete locomotion states. Kept in one file for easy comparison — each
// is small and stateless aside from a couple of timers.
// -----------------------------------------------------------------------------

using UnityEngine;

namespace Northfall.Player
{
    public sealed class IdleState : PlayerStateBase
    {
        public IdleState() { Id = PlayerState.Idle; }
        public override float TargetSpeed => 0f;
        public override float CameraHeight => 1.7f;
        public override void Tick(float dt, in InputFrame input)
        {
            if (input.Move.sqrMagnitude > 0.01f)
            {
                M.TransitionTo(input.SprintHeld ? PlayerState.Sprinting : PlayerState.Walking);
            }
            else if (input.CrouchToggled) M.TransitionTo(PlayerState.Crouching);
            else if (input.ProneToggled)  M.TransitionTo(PlayerState.Prone);
        }
    }

    public sealed class WalkingState : PlayerStateBase
    {
        public WalkingState() { Id = PlayerState.Walking; }
        public override float TargetSpeed => 2.6f;
        public override float Acceleration => 35f;
        public override float CameraHeight => 1.7f;
        public override float StaminaDrainPerSec => 0f;
        public override float NoiseRadius => 6f;
        public override void Tick(float dt, in InputFrame input)
        {
            if (input.Move.sqrMagnitude < 0.01f) M.TransitionTo(PlayerState.Idle);
            else if (input.SprintHeld && C.Stamina > 0.05f) M.TransitionTo(PlayerState.Sprinting);
            else if (input.CrouchToggled) M.TransitionTo(PlayerState.Crouching);
        }
    }

    public sealed class RunningState : PlayerStateBase
    {
        public RunningState() { Id = PlayerState.Running; }
        public override float TargetSpeed => 4.5f;
        public override float Acceleration => 30f;
        public override float NoiseRadius => 12f;
    }

    public sealed class SprintingState : PlayerStateBase
    {
        public SprintingState() { Id = PlayerState.Sprinting; }
        public override float TargetSpeed => 6.2f;
        public override float Acceleration => 28f;
        public override float StaminaDrainPerSec => 12f;
        public override float NoiseRadius => 18f;

        public override void Tick(float dt, in InputFrame input)
        {
            if (!input.SprintHeld || C.Stamina <= 0.01f) M.TransitionTo(PlayerState.Walking);
            else if (input.Move.sqrMagnitude < 0.01f) M.TransitionTo(PlayerState.Idle);
        }
    }

    public sealed class CrouchingState : PlayerStateBase
    {
        public CrouchingState() { Id = PlayerState.Crouching; }
        public override float TargetSpeed => 1.6f;
        public override float Acceleration => 25f;
        public override float CameraHeight => 1.1f;
        public override float NoiseRadius => 2f;
        public override bool  AllowJump => false;

        public override void Tick(float dt, in InputFrame input)
        {
            if (input.CrouchToggled) M.TransitionTo(input.Move.sqrMagnitude > 0.01f ? PlayerState.Walking : PlayerState.Idle);
            else if (input.ProneToggled) M.TransitionTo(PlayerState.Prone);
        }
    }

    public sealed class ProneState : PlayerStateBase
    {
        public ProneState() { Id = PlayerState.Prone; }
        public override float TargetSpeed => 0.9f;
        public override float Acceleration => 14f;
        public override float CameraHeight => 0.45f;
        public override float NoiseRadius => 0.5f;
        public override bool  AllowJump => false;

        public override void Tick(float dt, in InputFrame input)
        {
            if (input.ProneToggled) M.TransitionTo(PlayerState.Crouching);
            else if (input.SprintHeld && input.Move.sqrMagnitude > 0.01f) M.TransitionTo(PlayerState.Sprinting);
        }
    }

    public sealed class SwimmingState : PlayerStateBase
    {
        public SwimmingState() { Id = PlayerState.Swimming; }
        public override float TargetSpeed => 2.2f;
        public override float Acceleration => 8f;
        public override float CameraHeight => 1.4f;
        public override bool  AllowJump => false;
        public override float StaminaDrainPerSec => 6f;

        public override void Tick(float dt, in InputFrame input)
        {
            // Controller signals exit when we leave water volume.
            if (!C.InWater) M.TransitionTo(PlayerState.Idle);
        }
    }

    public sealed class FallingState : PlayerStateBase
    {
        public float TimeInState;
        public FallingState() { Id = PlayerState.Falling; }
        public override float TargetSpeed => 5.0f;     // air control speed
        public override float Acceleration => 6f;       // very low air accel
        public override bool  AllowJump => false;
        public override void Enter(PlayerState from) { TimeInState = 0f; }
        public override void Tick(float dt, in InputFrame input)
        {
            TimeInState += dt;
            if (C.Grounded) M.TransitionTo(input.Move.sqrMagnitude > 0.01f ? PlayerState.Walking : PlayerState.Idle);
            else if (C.InWater) M.TransitionTo(PlayerState.Swimming);
        }
    }

    public sealed class GatheringState : PlayerStateBase
    {
        public float SwingTimer;
        public GatheringState() { Id = PlayerState.Gathering; }
        public override float TargetSpeed => 1.4f;
        public override bool  AllowFire => false;
        public override float NoiseRadius => 14f;

        public override void Enter(PlayerState from)
        {
            SwingTimer = 0f;
        }

        public override void Tick(float dt, in InputFrame input)
        {
            SwingTimer += dt;
            if (!input.FireHeld && SwingTimer > 0.35f)
                M.TransitionTo(input.Move.sqrMagnitude > 0.01f ? PlayerState.Walking : PlayerState.Idle);
        }
    }

    public sealed class DeadState : PlayerStateBase
    {
        public DeadState() { Id = PlayerState.Dead; }
        public override float TargetSpeed => 0f;
        public override bool  AllowJump => false;
        public override bool  AllowFire => false;
        public override float CameraHeight => 0.2f;
        public override void Enter(PlayerState from)
        {
            C.OnEnteredDead();
        }
    }
}
