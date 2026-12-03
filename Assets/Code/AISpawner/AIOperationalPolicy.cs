// AIOperationalPolicy.cs -- Stage 1 posture math.  Pure C#, no UnityEngine.
//
//   R   = Clamp01(R0 + adaptation * threat)                    (provisional canonical formula)
//   A   = Clamp01(f(baseActivity, adaptation, Cthreat*Cwallet))  f is OPEN (D2) -> swappable
//   spendRate = 2 * A * income                                  (USER-APPROVED)
//
// Proposed default for f (NOT user-approved, D2):
//   A = Clamp01(baseActivity + adaptation * (curveProduct - 1))
//   Rationale : with both curves authored as 1.0 the clan plays exactly at its baseActivity;
//               a product above 1 (danger, wallet near cap) raises spending urgency; below 1
//               suppresses it; adaptation 0 freezes the clan at baseActivity.
//   Acceptance: see AICoreTests  (Activity_* tests).
using System;
using System.Collections.Generic;

namespace AIEnemy
{
    public delegate float ActivityFunction(float baseActivity, float adaptation, float curveProduct);

    public static class AIOperationalPolicy
    {
        public static float ComputeReactivity(float baseReactivity, float adaptation, float threat01)
        {
            return AIMath.Clamp01(baseReactivity + adaptation * AIMath.Clamp01(threat01));
        }

        /// <summary>PROPOSED default f (D2).  Replace by assigning AIOperationalPolicy.ActivityF.</summary>
        public static float DefaultActivityFunction(float baseActivity, float adaptation, float curveProduct)
        {
            return AIMath.Clamp01(baseActivity + adaptation * (curveProduct - 1f));
        }

        public static ActivityFunction ActivityF = DefaultActivityFunction;

        public static float ComputeActivity(float baseActivity, float adaptation, float threatCurveValue, float walletCurveValue)
        {
            float product = threatCurveValue * walletCurveValue;
            if (!AIMath.IsFinite(product)) product = 1f;
            return AIMath.Clamp01(ActivityF(AIMath.Clamp01(baseActivity), adaptation, product));
        }

        /// <summary>USER-APPROVED: activity 0.5 funds the allowance at 1x income, activity 1 at 2x.</summary>
        public static float SpendRate(float activity, float incomePerSecond)
        {
            return 2f * AIMath.Clamp01(activity) * Math.Max(0f, incomePerSecond);
        }

        public static float WalletSaturation(int money, int capacity)
        {
            return capacity <= 0 ? 0f : AIMath.Clamp01((float)money / capacity);
        }
    }

    /// <summary>
    /// AI-side bookkeeping of "permission to commit money".  It is NEVER a wallet: Money remains
    /// authoritative.  Allowance is clamped to actual money; only a successful purchase spends it.
    /// </summary>
    public sealed class SpendAllowanceLedger
    {
        public float Allowance { get; private set; }
        public float Reserved { get; private set; }
        public float Unreserved { get { return Math.Max(0f, Allowance - Reserved); } }

        public void Reset(float initialAllowance, float actualMoney)
        {
            Allowance = Math.Max(0f, initialAllowance);
            Reserved = 0f;
            ClampToMoney(actualMoney);
        }

        /// <summary>allowanceDelta = 2*A*income*dt, then clamped to the real wallet.</summary>
        public void Accrue(float dtSeconds, float activity, float incomePerSecond, float actualMoney)
        {
            if (dtSeconds > 0f)
                Allowance += AIOperationalPolicy.SpendRate(activity, incomePerSecond) * dtSeconds;
            ClampToMoney(actualMoney);
        }

        public void ClampToMoney(float actualMoney)
        {
            Allowance = AIMath.Clamp(Allowance, 0f, Math.Max(0f, actualMoney));
            if (Reserved > Allowance) Reserved = Allowance;
        }

        /// <summary>Logical reservation for the committed goal; never exceeds what exists.</summary>
        public void SetReserve(float goal)
        {
            Reserved = AIMath.Clamp(goal, 0f, Allowance);
        }

        public void ReleaseReserve() { Reserved = 0f; }

        /// <summary>Can this purchase proceed?  Reserved allowance is only usable by its owner.</summary>
        public bool CanSpend(float cost, bool ownerOfReserve)
        {
            float usable = ownerOfReserve ? Allowance : Unreserved;
            return cost <= usable + 1e-4f;
        }

        /// <summary>Called exactly once per SUCCESSFUL purchase.</summary>
        public void Spend(float cost)
        {
            Allowance = Math.Max(0f, Allowance - Math.Max(0f, cost));
            if (Reserved > Allowance) Reserved = Allowance;
        }

        /// <summary>Seconds until `cost` of allowance exists (infinite if the spend rate is 0).</summary>
        public float SecondsUntilAllowance(float cost, float spendRate, bool ownerOfReserve)
        {
            float usable = ownerOfReserve ? Allowance : Unreserved;
            float missing = cost - usable;
            if (missing <= 0f) return 0f;
            return spendRate > 1e-6f ? missing / spendRate : float.PositiveInfinity;
        }
    }

    // ------------------------------------------------------------------ D1: provisional threat policy

    [Serializable]
    public sealed class ThreatPolicyParams
    {
        /// <summary>Strength of one "typical" unit; the adapter sets it from the phase roster. 1 = unit-less.</summary>
        public float referenceStrength = 1f;
        /// <summary>Urgency time constant: u(t)=exp(-t/tau).  Provisional.</summary>
        public float tauSeconds = 15f;
        /// <summary>Saturation gain in T = 1-exp(-k*S).  Provisional (one typical unit at the door ~ 0.45).</summary>
        public float k = 0.6f;
        /// <summary>The base's useful attack distance (world units).  Provisional.</summary>
        public float baseReach = 3f; // provisional base collider/contact padding; not the attacker's range
        public bool includeAttackerReach = true; // incoming unit can hit the base before standing on its X
        public float speedFloor = 0.25f;
        /// <summary>EOC-scale softness of the defender-containment transform.  Provisional.</summary>
        public float containmentScale = 1f;
        /// <summary>Urgency used for every unit when the real base position is unavailable.</summary>
        public float fallbackUrgency = 0.5f;
        /// <summary>At zero base HP, multiply the threat saturation slope by 1+factor.</summary>
        public float baseHpSensitivity = 1f; // provisional, 0 disables the new HP adjustment
        public float baseHpExponent = 2f;
    }

    /// <summary>
    /// Provisional, swappable approximate danger model (D1).  Not a survivor-HP prediction.
    ///   strength_i = (dps*hp + 0.1*hp) / referenceStrength        (same shape as one EOC unit)
    ///   t_i        = max(0, dist_i - baseContactPadding - attackerReach) / max(speed_i, floor)
    ///   u_i        = exp(-t_i / tau)                              (close = urgent; never averaged)
    ///   containment= clamp01(0.5 - 0.5*tanh(zoneOutcome/scale))   (AI-favored zone contains more)
    ///   hpGain     = 1 + baseHpSensitivity * (1-baseHpFraction)^baseHpExponent
    ///   T          = 1 - exp(-k * hpGain * sum_i (1-containment_i) * strength_i * u_i)
    /// </summary>
    public sealed class DefaultThreatPolicy : IAIThreatPolicy
    {
        public ThreatPolicyParams p = new ThreatPolicyParams();

        public static float UnitStrength(float dps, float hp)
        {
            hp = Math.Max(0f, hp); dps = Math.Max(0f, dps);
            return dps * hp + 0.1f * hp;
        }

        public float Containment(float zoneOutcomeRaw)
        {
            float s = Math.Max(1e-3f, p.containmentScale);
            return AIMath.Clamp01(0.5f - 0.5f * AIMath.Tanh(zoneOutcomeRaw / s));
        }

        public float Evaluate(AISnapshot snap, out bool usedFallback, out string note)
        {
            ThreatDiagnostic trace;
            return EvaluateDetailed(snap, out usedFallback, out note, out trace);
        }

        public float EvaluateDetailed(AISnapshot snap, out bool usedFallback,
            out string note, out ThreatDiagnostic trace)
        {
            usedFallback = !snap.baseDistanceKnown;
            trace = new ThreatDiagnostic {
                basePositionKnown = snap.baseDistanceKnown, baseHealthKnown = snap.baseHealthKnown,
                baseX = snap.aiBaseX, baseHp = snap.baseCurrentHp, baseMaxHp = snap.baseMaxHp,
                baseHpFraction = snap.baseHealthKnown ? AIMath.Clamp01(snap.baseHealthFraction) : float.NaN,
                referenceStrength = Math.Max(1e-6f, p.referenceStrength)
            };
            float nearestT = float.PositiveInfinity;
            foreach (UnitSnap u in snap.playerUnits)
            {
                if (u == null || u.hp <= 0f) continue;
                float distance = snap.baseDistanceKnown ? Math.Abs(u.x - snap.aiBaseX) : float.NaN;
                float arrival = snap.baseDistanceKnown
                    ? Math.Max(0f, distance - p.baseReach - (p.includeAttackerReach ? Math.Max(0f, u.reach) : 0f)) / Math.Max(Math.Max(0f, u.speed), p.speedFloor)
                    : float.NaN;
                if (snap.baseDistanceKnown && arrival < nearestT) nearestT = arrival;
                float urgency = snap.baseDistanceKnown
                    ? AIMath.Exp(-arrival / Math.Max(1e-3f, p.tauSeconds))
                    : AIMath.Clamp01(p.fallbackUrgency);
                float zoneOutcome = snap.zoneOutcomeRaw;
                bool zoneFallback = u.zoneId < 0 || !snap.zoneOutcomeById.TryGetValue(u.zoneId, out zoneOutcome);
                if (zoneFallback) zoneOutcome = snap.zoneOutcomeRaw;
                float containment = Containment(zoneOutcome);
                float residual = 1f - containment;
                float strength = UnitStrength(u.dps, u.hp) / trace.referenceStrength;
                float contribution = strength * residual * urgency;
                trace.units.Add(new ThreatUnitDiagnostic {
                    unitId = u.instanceId, zoneId = u.zoneId, unitName = u.name ?? "",
                    hp = u.hp, dps = u.dps, speed = u.speed, reach = u.reach,
                    distanceToBase = distance, arrivalSeconds = arrival,
                    strength = strength, zoneOutcome = zoneOutcome, zoneFallback = zoneFallback,
                    containment = containment, residual = residual, urgency = urgency,
                    contribution = contribution
                });
                trace.rawPressure += contribution;
                trace.attackersCount++;
            }
            float hpGain = snap.baseHealthKnown
                ? 1f + Math.Max(0f, p.baseHpSensitivity) * (float)Math.Pow(
                    1f - AIMath.Clamp01(snap.baseHealthFraction), Math.Max(0.01f, p.baseHpExponent))
                : 1f;
            trace.baseSensitivity = hpGain;
            trace.normalizedThreat = AIMath.Clamp01(1f - AIMath.Exp(
                -Math.Max(0f, p.k) * hpGain * Math.Max(0f, trace.rawPressure)));
            note = "attackers=" + trace.attackersCount + " rawPressure=" + trace.rawPressure.ToString("F3")
                + " referenceStrength=" + trace.referenceStrength.ToString("F1")
                + " hp=" + (snap.baseHealthKnown ? snap.baseCurrentHp.ToString("F0") + "/" + snap.baseMaxHp.ToString("F0") : "MISSING Stats")
                + " hpSensitivity=" + hpGain.ToString("F2")
                + (snap.baseDistanceKnown ? " nearestETA=" + (float.IsInfinity(nearestT) ? "none" : nearestT.ToString("F1") + "s") : " base position unknown");
            trace.note = note;
            return trace.normalizedThreat;
        }

    }
}
