// AIStallInvestmentPlanner.cs -- bounded, explicitly provisional stall -> save -> purchase comparison.
// No combat coefficient changes, no wallet mutations. Requires a real base-health reading and
// a plausible intercept. This is NOT a validated stall-time predictor; inspect its diagnostics.
using System;

namespace AIEnemy
{
    [Serializable]
    public sealed class StallPlanSettings
    {
        public bool enabled = true;
        public int maxGoals = 2;
        public int maxBlockers = 3;
        public int maxPlans = 6;
        public float maxGoalDelaySeconds = 60f;
        public float maxPredictedStallSeconds = 12f;
        public float stallConfidence = 0.5f;
        public float minimumNetTimeBenefit = 0.25f;
        public float goalCombatWeight = 0.75f;
        public float goalFundingTimeConstant = 45f;
        public float netStallUtilityWeight = 0.2f;
        public float minCombatAdvantageRatio = 1.08f;
    }

    public struct StallPlanningInputs
    {
        public float now;
        public float actualMoney, allowance, incomePerSecond, allowancePerSecond;
        public float baseCurrentHp, incomingDps, earliestEnemyArrivalSeconds;
        public float spawnToEnemyDistance;
    }

    public struct StallPlanForecast
    {
        public bool feasible;
        public float blockerArrivalSeconds;
        public float predictedStallSeconds, addedFundingSeconds, netStallSeconds;
        public float goalFundedAfterSeconds, baseLossDeadlineSeconds;
        public float utility;
        public string reason;
    }

    public static class AIStallInvestmentPlanner
    {
        static float Wait(float missing, float income)
        {
            if (missing <= 0f) return 0f;
            return income > 1e-5f ? missing / income : float.PositiveInfinity;
        }

        /// <summary>One cheap, immediately available blocker followed by one expensive goal.
        /// Forecast ignores future combat kills, income upgrades, other lanes, and simultaneous hits.
        /// If these assumptions are invalid, the option is rejected instead of granting free synergy.</summary>
        public static StallPlanForecast Evaluate(StallPlanningInputs x, float blockerCost, float blockerHp,
            float blockerSpeed, float blockerReach, float blockerCombat, float goalCost,
            float goalCombat, float goalDirectFundingSeconds, StallPlanSettings cfg)
        {
            StallPlanForecast r = new StallPlanForecast { reason = "not evaluated" };
            if (cfg == null || !cfg.enabled || x.baseCurrentHp <= 0f || x.incomingDps <= 0f ||
                !AIMath.IsFinite(x.earliestEnemyArrivalSeconds) ||
                !AIMath.IsFinite(goalDirectFundingSeconds) ||
                blockerCost < 0f || goalCost <= blockerCost ||
                x.actualMoney + 1e-4f < blockerCost || x.allowance + 1e-4f < blockerCost ||
                blockerHp <= 0f || blockerSpeed <= 0f ||
                goalDirectFundingSeconds <= 0f || goalDirectFundingSeconds > cfg.maxGoalDelaySeconds)
            { r.reason = "missing base/incoming data, unaffordable blocker, or invalid goal horizon"; return r; }

            if (goalCombat < blockerCombat * Math.Max(1f, cfg.minCombatAdvantageRatio))
            { r.reason = "expensive goal has insufficient combat improvement over blocker"; return r; }

            r.blockerArrivalSeconds = Math.Max(0f, x.spawnToEnemyDistance - blockerReach) / blockerSpeed;
            // If the interceptor cannot reach the approaching unit before the base is destroyed,
            // it should receive no theoretical stalling credit.
            r.baseLossDeadlineSeconds = Math.Max(0f, x.earliestEnemyArrivalSeconds)
                + x.baseCurrentHp / Math.Max(0.001f, x.incomingDps);
            if (r.blockerArrivalSeconds > r.baseLossDeadlineSeconds)
            { r.reason = "blocker cannot intercept before estimated base-loss deadline"; return r; }

            r.predictedStallSeconds = Math.Min(Math.Max(0f, cfg.maxPredictedStallSeconds),
                Math.Max(0f, cfg.stallConfidence) * blockerHp / x.incomingDps);
            float cashAfter = Math.Max(0f, x.actualMoney - blockerCost);
            float allowanceAfter = Math.Max(0f, x.allowance - blockerCost);
            // No fantasy income: spend allowance and real funds must BOTH refill.
            r.goalFundedAfterSeconds = Math.Max(goalDirectFundingSeconds,
                Math.Max(Wait(goalCost - cashAfter, x.incomePerSecond),
                    Wait(goalCost - allowanceAfter, x.allowancePerSecond)));
            r.addedFundingSeconds = Math.Max(0f, r.goalFundedAfterSeconds - goalDirectFundingSeconds);
            r.netStallSeconds = r.predictedStallSeconds - r.addedFundingSeconds;
            if (r.netStallSeconds < cfg.minimumNetTimeBenefit)
            { r.reason = "stall buys less time than the blocker adds to goal funding"; return r; }
            if (r.goalFundedAfterSeconds > r.baseLossDeadlineSeconds + r.predictedStallSeconds)
            { r.reason = "goal would be funded after estimated base-loss deadline even with stall"; return r; }

            // Compare on the same nonnegative candidate scale.  This is an explicit bounded
            // investment heuristic, NOT a claim of actual survival probability.
            float w = AIMath.Clamp01(cfg.goalCombatWeight);
            float future = goalCombat * AIMath.Exp(-r.goalFundedAfterSeconds /
                Math.Max(1f, cfg.goalFundingTimeConstant));
            float benefit = Math.Min(1f, Math.Max(0f, r.netStallSeconds) /
                Math.Max(1f, cfg.maxPredictedStallSeconds));
            r.utility = AIMath.Clamp01((1f - w) * blockerCombat + w * future
                + Math.Max(0f, cfg.netStallUtilityWeight) * benefit);
            r.feasible = true;
            r.reason = "provisional stall estimate; compare actual delay, contact, and base HP in Unity";
            return r;
        }
    }
}
