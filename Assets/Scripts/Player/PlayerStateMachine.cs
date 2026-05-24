// -----------------------------------------------------------------------------
// PlayerStateMachine.cs
// -----------------------------------------------------------------------------
// Finite-state machine for the player. Keeps locomotion modes (Idle, Run,
// Crouch, Prone, Swim, Gather, Dead) mutually exclusive and gives each its
// own enter/tick/exit lifecycle. Stops the "twenty booleans on the controller"
// problem and makes new modes (e.g. Mounted, Vehicle) drop-in.
//
// Transitions are *requested* by the controller — the state itself never
// reaches into peer states. This avoids cycles in the state graph.
// -----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using UnityEngine;

namespace Northfall.Player
{
    public enum PlayerState : byte
    {
        Idle = 0,
        Walking,
        Running,
        Sprinting,
        Crouching,
        Prone,
        Swimming,
        Falling,
        Gathering,
        Dead,
    }

    public abstract class PlayerStateBase
    {
        protected PlayerController C;
        protected PlayerStateMachine M;
        public PlayerState Id { get; protected set; }

        public void Bind(PlayerController c, PlayerStateMachine m) { C = c; M = m; }

        public virtual void Enter(PlayerState from) { }
        public virtual void Exit(PlayerState to) { }
        public virtual void Tick(float dt, in InputFrame input) { }
        public virtual void FixedTick(float dt, in InputFrame input) { }

        // Tunables a state can override to influence the controller without
        // duplicating movement code in every state.
        public virtual float TargetSpeed => 0f;
        public virtual float Acceleration => 30f;
        public virtual float StepHeight => 0.4f;
        public virtual bool  AllowJump => true;
        public virtual bool  AllowFire => true;
        public virtual float CameraHeight => 1.7f;
        public virtual float StaminaDrainPerSec => 0f;
        public virtual float NoiseRadius => 0f;
    }

    public class PlayerStateMachine
    {
        private readonly Dictionary<PlayerState, PlayerStateBase> _states = new();
        public PlayerStateBase Current { get; private set; }
        public PlayerState CurrentId => Current?.Id ?? PlayerState.Idle;
        public event Action<PlayerState, PlayerState> Transitioned;

        public void Register(PlayerStateBase s) => _states[s.Id] = s;

        public void Init(PlayerState entry)
        {
            Current = _states[entry];
            Current.Enter(entry);
        }

        public bool TransitionTo(PlayerState next)
        {
            if (Current != null && Current.Id == next) return false;
            if (!_states.TryGetValue(next, out var n)) return false;
            var from = CurrentId;
            Current?.Exit(next);
            Current = n;
            Current.Enter(from);
            Transitioned?.Invoke(from, next);
            return true;
        }

        public void Tick(float dt, in InputFrame input)      => Current?.Tick(dt, input);
        public void FixedTick(float dt, in InputFrame input) => Current?.FixedTick(dt, input);
    }
}
