using UnityEngine;

public class CpuKnockBackState : CpuBaseState
{
    readonly Rigidbody2D _body;
    readonly Stats _stats;
    float _elapsed;
    float _duration;
    float _slideDirection;
    float _originalAnimatorSpeed = 1f;

    public CpuKnockBackState(CpuStateManager context) : base(context)
    {
        _stats = context._Stats;
        _body = context._Body != null ? context._Body : _stats.GetComponent<Rigidbody2D>();
    }

    public override void EnterState()
    {
        _elapsed = 0f;
        _duration = Mathf.Max(0.01f, _context._ScrStats._CpuKnockBackDuration);
        _slideDirection = GetDirectionAwayFromLastAttacker();

        FaceOppositeSlideDirection();

        Animator animator = _context._Animator;
        if (animator != null)
        {
            _originalAnimatorSpeed = animator.speed;
            animator.SetBool("IsAttacking", false);
            animator.SetBool("IsRunning", false);
            animator.SetBool("IsKnockback", true);
            animator.Play("Knockback", 0, 0f);
            animator.Update(0f);

            float clipDuration = animator.GetCurrentAnimatorStateInfo(0).length;
            animator.speed = clipDuration > 0f ? clipDuration / _duration : _originalAnimatorSpeed;
        }

        if (_body != null)
        {
            _body.constraints = RigidbodyConstraints2D.FreezeRotation;
            _body.linearVelocity = new Vector2(0f, Mathf.Min(0f, _body.linearVelocity.y));
        }
    }

    public override void UpdateState()
    {
        _stats.TickActionCooldowns(Time.deltaTime);

        _elapsed += Time.deltaTime;
        float normalizedTime = Mathf.Clamp01(_elapsed / _duration);
        float speed = _context._ScrStats.GetCpuKnockBackSpeed(normalizedTime);

        if (_body != null)
            _body.linearVelocity = new Vector2(_slideDirection * speed, _body.linearVelocity.y);

        if (_elapsed >= _duration)
            ExitState();
    }

    public override void ExitState()
    {
        if (_body != null)
            _body.linearVelocity = new Vector2(0f, _body.linearVelocity.y);

        if (_context._Animator != null)
        {
            _context._Animator.SetBool("IsKnockback", false);
            _context._Animator.speed = _originalAnimatorSpeed;
        }

        _stats._KnockBackHealth = _stats._KnockBackMaxHealth;

        if (_stats._IsDead)
        {
            _context.gameObject.SetActive(false);
            Object.Destroy(_context.gameObject);
            return;
        }

        _context.UpdateCurrentState(CpuStateManager.State.Move);
    }

    float GetDirectionAwayFromLastAttacker()
    {
        float deltaX = _context.transform.position.x - _stats.LastHitPosition.x;
        if (Mathf.Abs(deltaX) > 0.001f)
            return Mathf.Sign(deltaX);

        float currentForward = CpuStateManager.GetHorizontalMovementDirection(_context.transform);
        return currentForward == 0f ? 1f : -Mathf.Sign(currentForward);
    }

    void FaceOppositeSlideDirection()
    {
        // CPU forward is the negative local-right axis. A 0/180 degree yaw keeps
        // its forward axis pointed against the lane direction of the slide.
        float yaw = _slideDirection > 0f ? 0f : 180f;
        _context.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
    }
}
