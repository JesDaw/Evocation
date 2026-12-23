// AIUtilityModel.cs -- Stage 1 candidate scoring and selection.  Pure C#.
//
// FINAL UTILITY IS NONNEGATIVE so that multiplicative decision noise is well defined (D4):
//
//   combat   = Reff*nR + (1-Reff)*nP            nR,nP in [0,1)  (negative/zero marginal gains -> 0)
//   spawn U  = combat * econ                     econ = exp(-fundingDelay/tau) * (1 - w*cost/maxRosterCost)
//   upgrade U= clamp01(roiValue+capacity+unlock) * (1 - dangerWeight*threat) * patience * exp(-delay/tau)
//   noisy U  = U * Uniform(1-n,1) * (1 + continuationBonus if it is the active commitment)
//
//   * nR and nP blend existing tanh with fixed half-gain rational normalization.
//     The blend defaults to 0.35 (conservative); 1 gives pure rational, 0 preserves
//     old values. No per-tick min/max affects purchasing. Relative ranks are diagnostics.
//   * Cost is charged ONCE: through the financing delay.  The legacy cheap-unit preference
//     (1-cost/maxRosterCost) is available as costPreferenceWeight but is OFF by default (open D5).
//   * Reactive weight is forced to 0 when the player has no live forces (reactive value undefined);
//     otherwise a dead reactive term would uniformly shrink every combat utility and bias the
//     comparison against upgrades.
using System;
using System.Collections.Generic;

namespace AIEnemy
{
    [Serializable]
    public sealed class UtilityConfig
    {
        // Existing tanh scales are retained for backward-compatible scoring and serialization.
        // Smooth blend transitions toward rational normalization without suddenly changing
        // the balance between military candidates and upgrades before the playtest.
        public float reactiveScale = 0.35f;
        public float proactiveScale = 0.35f;
        public float reactiveHalfGain = 0.25f;         // ExpectedOutcomeCalculator now returns signed health fractions; 0.25 = quarter-health improvement at half normalized gain.
        public float proactiveHalfGain = 1.5f;         // PROVISIONAL; calibrate with Stage 0 data
        public float rationalNormalizationBlend = 0.35f; // 0 = legacy tanh, 1 = rational; safe pre-playtest default
        public float fundingDelayTauSeconds = 20f;     // financing-delay discount.  PROVISIONAL
        public float costPreferenceWeight = 0f;        // legacy 1-cost/maxRosterCost, OFF (open D5)
        public float continuationBonus = 0.25f;        // utility multiplier bonus for the active commitment
        public float upgradeContinuationBonus = 0.35f; // larger for long-term upgrade commitments
        public float continuationDecayIntervalSeconds = 5f; // each interval keeps 75% of bonus
        public float continuationDecayRetention = 0.75f;
        public float fundingContinuationBonusFloor = 0.03f; // tiny preference while funding (not lock)
        public float upgradeFundingTauSeconds = 90f; // PROVISIONAL: upgrades can require much longer saving
        public float upgradeDangerWeight = 1f;         // threat suppresses upgrades
        public float patienceBias = 0.5f;              // passive clans value future income more
        public float capacityBenefitWeight = 0.3f;     // wasted income when the wallet is nearly full
        public float unlockBenefitWeight = 0.3f;       // upgrade unlocks a roster unit that does not fit now
        public float epsilon = 1e-6f;
    }

    public struct FundingEstimate
    {
        public FundingStatus status;
        public float delaySeconds;
        public string note;
    }

    public struct UpgradeInputs
    {
        public float walletSaturation;      // money / capacity
        public bool unlocksRosterUnit;      // some roster unit costs more than the current capacity
        public float threat;                // [0,1]
        public float activity;              // [0,1]
    }

    public static class AIUtilityModel
    {
        // ---------------------------------------------------------------- normalization

        /// <summary>Fixed half-gain rational normalization into [0,1). Never saturates as early as tanh.</summary>
        public static float NormalizeGain(float raw, float scale)
        {
            if (!AIMath.IsFinite(raw) || raw <= 0f) return 0f;
            return raw / (raw + Math.Max(1e-3f, scale));
        }

        public static float LegacyNormalizeGain(float raw, float scale)
        {
            if (!AIMath.IsFinite(raw) || raw <= 0f) return 0f;
            return AIMath.Tanh(raw / Math.Max(1e-6f, scale));
        }

        public static float CombatBlend(float reactivity, bool reactiveAvailable, float nR, float nP)
        {
            float r = reactiveAvailable ? AIMath.Clamp01(reactivity) : 0f;
            return r * nR + (1f - r) * nP;
        }

        public static float FundingDiscount(float delaySeconds, float tau)
        {
            if (float.IsNaN(delaySeconds)) return 0f;
            if (float.IsInfinity(delaySeconds)) return 0f;
            if (delaySeconds <= 0f) return 1f;
            return AIMath.Exp(-delaySeconds / Math.Max(1e-3f, tau));
        }

        // ---------------------------------------------------------------- funding feasibility

        static float SecondsToReach(float cost, float have, float income)
        {
            float missing = cost - have;
            if (missing <= 0f) return 0f;
            return income > 1e-6f ? missing / income : float.PositiveInfinity;
        }

        /// <summary>
        /// Eligibility is not affordability.  An expensive unit stays a legitimate candidate while it is
        /// fundable by waiting or by a wallet upgrade; it is Impossible only when no tier could hold it.
        /// </summary>
        public static FundingEstimate EstimateFunding(float cost, float cooldownRemaining,
            AISnapshot s, SpendAllowanceLedger ledger, float spendRate, bool ownsReserve)
        {
            FundingEstimate e = new FundingEstimate();
            if (!AIMath.IsFinite(cost) || cost < 0f)
            { e.status = FundingStatus.Impossible; e.delaySeconds = float.PositiveInfinity; e.note = "invalid cost"; return e; }

            int hardCap = Math.Max(s.walletCapacity, s.maxWalletCapacity);
            if (cost > hardCap)
            { e.status = FundingStatus.Impossible; e.delaySeconds = float.PositiveInfinity;
              e.note = "cost " + cost + " exceeds the top wallet tier " + hardCap; return e; }

            if (cost > s.walletCapacity)
            {
                if (!s.canUpgradeWalletTier)
                { e.status = FundingStatus.Impossible; e.delaySeconds = float.PositiveInfinity;
                  e.note = "cost exceeds capacity and no wallet upgrade remains"; return e; }

                if (s.walletTiers.Count == 0 || s.currentWalletTierIndex >= s.walletTiers.Count)
                { e.status = FundingStatus.NeedsUpgradeFirst; e.delaySeconds = float.PositiveInfinity;
                  e.note = "upgrade path unknown: expose wallet tiers before enabling candidate"; return e; }
                float wallet = s.money, allowance = s.allowance;
                float income = Math.Max(0f, s.incomePerSecond);
                float allowanceRate = Math.Max(0f, spendRate);
                float seconds = 0f;
                int tier = Math.Max(0, s.currentWalletTierIndex);
                while (tier < s.walletTiers.Count - 1 && s.walletTiers[tier].capacity < cost)
                {
                    float price = s.walletTiers[tier].priceToNext;
                    if (!AIMath.IsFinite(price) || price < 0f || price > s.walletTiers[tier].capacity)
                    { e.status = FundingStatus.Impossible; e.delaySeconds = float.PositiveInfinity;
                      e.note = "invalid wallet upgrade cost/capacity path"; return e; }
                    float wait = Math.Max(SecondsToReach(price, wallet, income),
                        SecondsToReach(price, allowance, allowanceRate));
                    if (float.IsInfinity(wait))
                    { e.status = FundingStatus.NeedsUpgradeFirst; e.delaySeconds = float.PositiveInfinity;
                      e.note = "upgrade funding stalled at current income/activity"; return e; }
                    seconds += wait;
                    wallet = wallet + income * wait - price;
                    allowance = Math.Min(wallet, allowance + allowanceRate * wait - price);
                    tier++;
                    income = s.walletTiers[tier].incomePerSecond;
                    allowanceRate = Math.Max(0f, spendRate); // current posture held constant, conservative
                }
                if (s.walletTiers[tier].capacity < cost)
                { e.status = FundingStatus.Impossible; e.delaySeconds = float.PositiveInfinity;
                  e.note = "unit exceeds all reachable wallet tiers"; return e; }
                float unitWait = Math.Max(SecondsToReach(cost, wallet, income),
                    SecondsToReach(cost, allowance, allowanceRate));
                e.status = FundingStatus.NeedsUpgradeFirst;
                e.delaySeconds = seconds + Math.Max(unitWait, Math.Max(0f, cooldownRemaining));
                e.note = "needs " + (tier - s.currentWalletTierIndex) + " wallet upgrade(s); forecast is provisional";
                return e;
            }

            float moneyDelay = SecondsToReach(cost, s.money, s.incomePerSecond);
            float allowDelay = ledger.SecondsUntilAllowance(cost, spendRate, ownsReserve);
            float delay = Math.Max(Math.Max(moneyDelay, allowDelay), Math.Max(0f, cooldownRemaining));
            e.delaySeconds = delay;
            e.status = delay <= 0f ? FundingStatus.AffordableNow : FundingStatus.NeedsSaving;
            e.note = "money " + FormatDelay(moneyDelay) + ", allowance " + FormatDelay(allowDelay)
                   + ", cooldown " + FormatDelay(cooldownRemaining);
            return e;
        }

        static string FormatDelay(float d) { return float.IsInfinity(d) ? "never" : d.ToString("F1") + "s"; }

        // ---------------------------------------------------------------- scoring

        /// <summary>Scores a unit-purchase style candidate in place (SpawnSingle / package / authored family).</summary>
        public static void ScoreMilitary(InvestmentCandidate c, OperationalState op, UtilityConfig cfg,
            float maxRosterCost, bool applyCombatFromRaw)
        {
            if (applyCombatFromRaw)
            {
                // Preserve the old live-asset utility scale while making stronger candidates
                // distinguishable. Full rational mode had a large offline investment impact.
                float blend = AIMath.Clamp01(cfg.rationalNormalizationBlend);
                c.normReactive = AIMath.Lerp(
                    LegacyNormalizeGain(c.rawReactive, cfg.reactiveScale),
                    NormalizeGain(c.rawReactive, cfg.reactiveHalfGain), blend);
                c.normProactive = AIMath.Lerp(
                    LegacyNormalizeGain(c.rawProactive, cfg.proactiveScale),
                    NormalizeGain(c.rawProactive, cfg.proactiveHalfGain), blend);
                c.combat = CombatBlend(op.reactivity, op.reactiveAvailable, c.normReactive, c.normProactive);
            }
            float costNorm = maxRosterCost > 0f ? AIMath.Clamp01(c.totalCost / maxRosterCost) : 0f;
            float pref = 1f - AIMath.Clamp01(cfg.costPreferenceWeight) * costNorm;
            c.economic = FundingDiscount(c.fundingDelaySeconds, cfg.fundingDelayTauSeconds) * pref;
            c.utility = Sanitize(c.combat * c.economic, c);
        }

        public static void ScoreUpgrade(InvestmentCandidate c, UpgradeInputs u, AISnapshot s, UtilityConfig cfg)
        {
            float dIncome = Math.Max(0f, s.nextIncomePerSecond - s.incomePerSecond);
            float price = Math.Max(0f, s.nextUpgradePrice);
            float net = UpgradeMath.NetGain(dIncome, s.usefulRemainingSeconds, price);
            float roi = price > 0f ? net / price : 0f;
            float roiValue = roi <= 0f ? 0f : roi / (roi + 1f);

            float capacity = cfg.capacityBenefitWeight * (float)Math.Pow(AIMath.Clamp01(u.walletSaturation), 2.0);
            float unlock = u.unlocksRosterUnit ? cfg.unlockBenefitWeight : 0f;
            float value = AIMath.Clamp01(roiValue + capacity + unlock);
            c.upgradeValue = value;

            float danger = Math.Max(0f, 1f - cfg.upgradeDangerWeight * AIMath.Clamp01(u.threat));
            float patience = Math.Max(0f, 1f + cfg.patienceBias * (0.5f - AIMath.Clamp01(u.activity)));
            c.economic = FundingDiscount(c.fundingDelaySeconds, cfg.upgradeFundingTauSeconds);
            c.combat = 0f;
            c.utility = Sanitize(value * danger * patience * c.economic, c);
            c.fundingNote = (c.fundingNote.Length > 0 ? c.fundingNote + "; " : "")
                + "dIncome=" + dIncome.ToString("F2") + "/s net=" + net.ToString("F1")
                + " roiValue=" + roiValue.ToString("F3") + " capacity=" + capacity.ToString("F3")
                + " unlock=" + unlock.ToString("F2") + " danger=" + danger.ToString("F3") + " patience=" + patience.ToString("F3");
        }

        static float Sanitize(float v, InvestmentCandidate c)
        {
            if (!AIMath.IsFinite(v) || v < 0f)
            {
                c.rejectReason = (c.rejectReason.Length > 0 ? c.rejectReason + "; " : "") + "non-finite or negative utility forced to 0";
                return 0f;
            }
            return v;
        }

        // ---------------------------------------------------------------- selection

        /// <summary>
        /// Applies per-candidate keyed noise and the continuation bonus, ranks the eligible candidates
        /// (stable by original order on ties) and returns the winner's index, or -1 if nothing is beneficial.
        /// Impossible/ineligible candidates are never selectable, at any noise level.
        /// </summary>
        public static float DecayedContinuationBonus(float baseBonus, float elapsedSeconds,
            bool stillFunding, UtilityConfig cfg)
        {
            if (baseBonus <= 0f) return 0f;
            float interval = Math.Max(0.1f, cfg.continuationDecayIntervalSeconds);
            double steps = Math.Floor(Math.Max(0f, elapsedSeconds) / interval);
            float retained = AIMath.Clamp01(cfg.continuationDecayRetention);
            float decayed = baseBonus * (float)Math.Pow(retained, steps);
            float floor = stillFunding ? Math.Max(0f, cfg.fundingContinuationBonusFloor) : 0f;
            return Math.Min(baseBonus, Math.Max(floor, decayed));
        }

        public static int Select(List<InvestmentCandidate> list, float decisionNoise, ulong seed, int decisionSerial,
            bool hasActiveCommitment, int activeCandidateKey, UtilityConfig cfg, int activeDecisionSerial = -1,
            float activeCommitmentAgeSeconds = 0f, bool activeIsFunding = false)
        {
            int best = -1;
            float bestScore = 0f;
            for (int i = 0; i < list.Count; i++)
            {
                InvestmentCandidate c = list[i];
                c.selected = false;
                c.rank = 0;
                if (!c.eligible || c.funding == FundingStatus.Impossible)
                { c.noisyUtility = 0f; continue; }

                int noiseSerial = hasActiveCommitment && c.rngKey == activeCandidateKey && activeDecisionSerial > 0
                    ? activeDecisionSerial : decisionSerial;
                c.noiseFactor = AIRng.DecisionNoiseFactor(seed, noiseSerial, c.rngKey, decisionNoise);
                c.continuationBonusApplied = 0f;
                if (hasActiveCommitment && c.rngKey == activeCandidateKey)
                {
                    float baseBonus = c.kind == CandidateKind.Upgrade ? cfg.upgradeContinuationBonus : cfg.continuationBonus;
                    c.continuationBonusApplied = DecayedContinuationBonus(baseBonus,
                        activeCommitmentAgeSeconds, activeIsFunding, cfg);
                }
                c.noisyUtility = c.utility * c.noiseFactor * (1f + c.continuationBonusApplied);

                if (c.noisyUtility > cfg.epsilon && (best < 0 || c.noisyUtility > bestScore))
                { best = i; bestScore = c.noisyUtility; }
            }

            // stable ranks by noisy utility
            List<int> order = new List<int>(list.Count);
            for (int i = 0; i < list.Count; i++) order.Add(i);
            order.Sort(delegate (int a, int b)
            {
                int cmp = list[b].noisyUtility.CompareTo(list[a].noisyUtility);
                return cmp != 0 ? cmp : a.CompareTo(b);
            });
            for (int r = 0; r < order.Count; r++) list[order[r]].rank = r + 1;

            if (best >= 0) list[best].selected = true;
            return best;
        }
    }

    // ---------------------------------------------------------------- upgrade math (Stage 3 owns valuation, Stage 1 uses it)

    public static class UpgradeMath
    {
        /// <summary>grossGain = deltaIncomePerSecond * usefulTime</summary>
        public static float GrossGain(float deltaIncomePerSecond, float usefulSeconds)
        { return Math.Max(0f, deltaIncomePerSecond) * Math.Max(0f, usefulSeconds); }

        /// <summary>netGain = grossGain - upgradeCost   (may be negative)</summary>
        public static float NetGain(float deltaIncomePerSecond, float usefulSeconds, float upgradeCost)
        { return GrossGain(deltaIncomePerSecond, usefulSeconds) - Math.Max(0f, upgradeCost); }

        /// <summary>payback = cost / deltaIncome; +inf when the upgrade adds no income.</summary>
        public static float PaybackSeconds(float deltaIncomePerSecond, float upgradeCost)
        { return deltaIncomePerSecond > 1e-6f ? Math.Max(0f, upgradeCost) / deltaIncomePerSecond : float.PositiveInfinity; }

        /// <summary>cost/netGain with a defined result for nonpositive net (returns +inf = never worthwhile).</summary>
        public static float CostPerNetGain(float deltaIncomePerSecond, float usefulSeconds, float upgradeCost)
        {
            float net = NetGain(deltaIncomePerSecond, usefulSeconds, upgradeCost);
            return net > 1e-6f ? Math.Max(0f, upgradeCost) / net : float.PositiveInfinity;
        }
    }

    // ---------------------------------------------------------------- D3: proactive reference construction

    public static class AIProactiveReference
    {
        /// <summary>
        /// Equal-cost mixture over the phase roster: every roster unit receives an equal share of
        /// `totalCost`.  Returns whole copies per unit (at least 1 for any unit that fits the budget's
        /// share at all is NOT forced; units whose price exceeds their share get 1 copy so the mixture
        /// always contains every roster unit exactly as the roster defines it).
        /// PROPOSED default for D3; replaceable and cacheable per (phase, rosterRevision).
        /// </summary>
        public static int[] EqualCostCopies(float[] unitCosts, float totalCost)
        {
            int n = unitCosts == null ? 0 : unitCosts.Length;
            int[] copies = new int[n];
            if (n == 0) return copies;
            float remaining = Math.Max(0f, totalCost);
            // First cover as many distinct roster members as the budget can afford.
            // Larger budgets (>= sum costs) include every unit at least once.
            List<int> order = new List<int>();
            for (int i = 0; i < n; i++)
                if (AIMath.IsFinite(unitCosts[i]) && unitCosts[i] > 0f) order.Add(i);
            order.Sort(delegate (int a, int b)
            {
                int cmp = unitCosts[a].CompareTo(unitCosts[b]);
                return cmp != 0 ? cmp : a.CompareTo(b);
            });
            foreach (int i in order)
            {
                if (unitCosts[i] <= remaining + 1e-4f)
                { copies[i]++; remaining -= unitCosts[i]; }
            }
            // Allocate residual money to whichever unit currently has the lowest spend,
            // while respecting the hard total-cost budget and a bounded search.
            int guard = 10000;
            while (guard-- > 0)
            {
                int best = -1;
                float spent = float.PositiveInfinity;
                foreach (int i in order)
                {
                    if (unitCosts[i] > remaining + 1e-4f) continue;
                    float amt = copies[i] * unitCosts[i];
                    if (amt < spent - 1e-4f) { best = i; spent = amt; }
                }
                if (best < 0) break;
                copies[best]++; remaining -= unitCosts[best];
            }
            return copies;
        }

        public static float MixtureCost(float[] unitCosts, int[] copies)
        {
            float t = 0f;
            for (int i = 0; i < unitCosts.Length; i++) t += unitCosts[i] * copies[i];
            return t;
        }
    }
}
