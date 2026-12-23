#if UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

public class CpuKnockbackStateTests
{
    readonly List<GameObject> _objects = new List<GameObject>();
    readonly List<Object> _assets = new List<Object>();

    [TearDown]
    public void TearDown()
    {
        foreach (GameObject go in _objects)
            if (go != null) Object.DestroyImmediate(go);
        foreach (Object asset in _assets)
            if (asset != null) Object.DestroyImmediate(asset);
        _objects.Clear();
        _assets.Clear();
    }

    [TestCase(-2f, -1f)]
    [TestCase(2f, 1f)]
    public void EnteringKnockback_FacesOppositeTheSlide(float attackerX, float expectedFacing)
    {
        CpuStateManager context = CreateContext(out Stats stats, out ScriptableStats settings);
        stats.LastHitPosition = new Vector3(attackerX, 0f, 0f);
        context.transform.position = Vector3.zero;
        settings._CpuKnockBackDuration = 2f;

        var state = new CpuKnockBackState(context);
        state.EnterState();

        Assert.That(CpuStateManager.GetHorizontalMovementDirection(context.transform), Is.EqualTo(expectedFacing));
    }

    [Test]
    public void KnockbackSlide_UsesSpeedCurveAndTicksCooldowns()
    {
        CpuStateManager context = CreateContext(out Stats stats, out ScriptableStats settings);
        stats.LastHitPosition = Vector3.left;
        stats._CastSpeedMultiplier = 1f;
        stats._ActionCooldownTimers = new List<float> { 2f };
        settings._CpuKnockBackDuration = 10f;
        settings._CpuKnockBackSpeedCurve = AnimationCurve.Linear(0f, 2f, 1f, 6f);

        var state = new CpuKnockBackState(context);
        state.EnterState();
        state.UpdateState();

        float normalizedTime = Mathf.Clamp01(Time.deltaTime / settings._CpuKnockBackDuration);
        Assert.That(context._Body.linearVelocity.x,
            Is.EqualTo(settings._CpuKnockBackSpeedCurve.Evaluate(normalizedTime)).Within(0.001f));
        Assert.That(stats._ActionCooldownTimers[0], Is.EqualTo(2f - Time.deltaTime).Within(0.001f));
    }

    [Test]
    public void KnockbackState_IgnoresFurtherKnockbackAndResetsMeterOnExit()
    {
        CpuStateManager context = CreateContext(out Stats stats, out ScriptableStats settings);
        settings._CpuKnockBackDuration = 2f;
        stats._KnockBackMaxHealth = 12f;
        stats._KnockBackHealth = 4f;

        var knockbackState = new CpuKnockBackState(context);
        context._State[CpuStateManager.State.Move] = new NoOpState(context);
        context._State[CpuStateManager.State.KnockBack] = knockbackState;
        context.UpdateCurrentState(CpuStateManager.State.KnockBack);

        stats.AlterKnockback(3f, false);
        Assert.That(stats._KnockBackHealth, Is.EqualTo(4f));

        knockbackState.ExitState();

        Assert.That(stats._KnockBackHealth, Is.EqualTo(stats._KnockBackMaxHealth));
        Assert.That(context.CurrentState, Is.EqualTo(CpuStateManager.State.Move));
    }

    CpuStateManager CreateContext(out Stats stats, out ScriptableStats settings)
    {
        var gameObject = new GameObject("CPU knockback test subject");
        _objects.Add(gameObject);
        Rigidbody2D body = gameObject.AddComponent<Rigidbody2D>();
        stats = gameObject.AddComponent<Stats>();
        settings = ScriptableObject.CreateInstance<ScriptableStats>();
        _assets.Add(settings);
        stats.scriptableStats = settings;

        CpuStateManager context = gameObject.AddComponent<CpuStateManager>();
        context._Stats = stats;
        context._Body = body;
        return context;
    }

    sealed class NoOpState : CpuBaseState
    {
        public NoOpState(CpuStateManager context) : base(context) { }
        public override void EnterState() { }
        public override void UpdateState() { }
        public override void ExitState() { }
    }
}
#endif
