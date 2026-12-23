using UnityEngine;

public class CpuCombatActionState : CpuBaseState
{
    enum Phase { Startup, Cooldown, AnimationFinished, Done }
    Phase _phase;

    float _timer;

    CombatAction _action;
    int _actionIndex;

    Rigidbody2D _body;
    bool _hasTriggeredAttack;
    CpuStateManager StateManager;

    public CpuCombatActionState(CpuStateManager context) : base(context)
    {
        StateManager = context;
        _body = context._Body;
    }

    public override void EnterState()
    {

        _action = _context._CurrentAction;
        _actionIndex = _context._CurrentActionIndex;
        _context._AnimatorController.ResetAttackSignal();

        _context._Animator.SetBool("IsAttacking", true);
        _context._Animator.SetBool("IsRunning", false);

        _phase = Phase.Startup;
        _timer = 0f;
        _hasTriggeredAttack = false;
        _body.constraints = RigidbodyConstraints2D.FreezePositionX;
        _context.ReportCombatTimingDiagnostic("ActionStateEntered", _timer);
    }

    public override void UpdateState() => Tick(Time.deltaTime);

    public override void ExitState()
    {
        _context.ReportCombatTimingDiagnostic("ActionStateExited", _timer);
        _context._Animator.SetBool("IsAttacking", false);
        _context.UpdateCurrentState(CpuStateManager.State.Move);
        //_body.constraints = originalConstraints;
        _body.constraints &= ~RigidbodyConstraints2D.FreezePositionX;
        _body.constraints = RigidbodyConstraints2D.FreezeRotation;
    }

    void Tick(float deltaTime)
    {
        _timer += deltaTime * 1000f;

        switch (_phase)
        {
            case Phase.Startup:
                if (!_hasTriggeredAttack && _context._AnimatorController.ShouldAttack())
                {
                    _hasTriggeredAttack = true;

                    _context.ReportCombatTimingDiagnostic("HitboxExecutionStarted", _timer);
                    bool hitSomething = CombatLogic.CalculateHitbox(_context._Stats, _action, _context._ActionTarget);
                    _context.ReportCombatTimingDiagnostic("HitboxExecutionCompleted", _timer, hitSomething);

                    if (hitSomething && _actionIndex >= 0 && _actionIndex < _context._Stats._ActionCooldownTimers.Count)
                    {
                        float effectiveCooldown = _context._Stats._ActionCooldown * _action.castCooldown;
                        _context._Stats._ActionCooldownTimers[_actionIndex] = effectiveCooldown;
                        _context.ReportCombatTimingDiagnostic("CooldownStarted", _timer);
                    }

                    _timer = 0f;
                    _phase = Phase.Cooldown;
                }

                if (_timer > 3000f && !_hasTriggeredAttack)
                {
                    _timer = 0f;
                    _phase = Phase.Cooldown;
                }
                break;

            case Phase.Cooldown:
                AnimatorStateInfo stateInfo = _context._Animator.GetCurrentAnimatorStateInfo(0);
                bool animDone = stateInfo.normalizedTime >= 1f && !_context._Animator.IsInTransition(0);
                if (animDone)
                {
                    _context.ReportCombatTimingDiagnostic("AnimatorCompleted", _timer);
                    _phase = Phase.AnimationFinished;
                }
                break;

            case Phase.AnimationFinished:
                _context._Animator.SetBool("IsAttacking", false);
                float endlagMs = (_context._Stats._ExtraEndlag * 1000f) + _context._Stats._AnimationRecoveryTime;
                if (_timer >= endlagMs)
                {
                    _context.ReportCombatTimingDiagnostic("RecoveryCompleted", _timer);
                    _phase = Phase.Done;
                }
                break;

            case Phase.Done:
                ExitState();
                break;
        }
    }
}
