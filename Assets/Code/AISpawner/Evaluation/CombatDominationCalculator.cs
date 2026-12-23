using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Standalone analytical domination forecast. This is not used by production purchase decisions.
/// A positive EOC health margin favors the player; a negative margin favors the AI.
/// </summary>
public static class CombatDominationCalculator
{
    const float ViabilityEpsilon = 0.0001f;

    public enum TeamSide
    {
        AI,
        Player
    }

    [Serializable]
    public struct UnitHealthSnapshot
    {
        public string unitId;
        public TeamSide side;
        public float initialHp;
        public float remainingHp;

        public UnitHealthSnapshot(string unitId, TeamSide side, float initialHp, float remainingHp)
        {
            this.unitId = unitId;
            this.side = side;
            this.initialHp = Mathf.Max(0f, initialHp);
            this.remainingHp = Mathf.Clamp(remainingHp, 0f, this.initialHp);
        }
    }

    [Serializable]
    public struct EngagementInput
    {
        public string engagementId;
        public ExpectedOutcomeCalculator.DetailedForecast forecast;
        public float aiMoveSpeed;
        public float playerMoveSpeed;
        public float aiDistanceToPlayerBase;
        public float playerDistanceToAiBase;
        public float virtualBaseHp;
    }

    [Serializable]
    public struct EngagementForecast
    {
        public string engagementId;
        public float signedHealthMargin;
        public float battleSeconds;
        public float aiTravelSeconds;
        public float playerTravelSeconds;
        public float aiBaseDamageSeconds;
        public float playerBaseDamageSeconds;
        public float aiLossSeconds;
        public float playerLossSeconds;
        public float aiDomination;
        public float playerDomination;
        public float netDominance;
    }

    [Serializable]
    public struct GlobalForecast
    {
        public float signedHealthMargin;
        public float aiDomination;
        public float playerDomination;
        public float netDominance;
        public int distinctAiUnitCount;
        public int distinctPlayerUnitCount;
        public List<EngagementForecast> engagements;
    }

    /// <summary>
    /// Pools unique unit health once across the supplied lane/engagement snapshots, then scores
    /// player remaining-health fraction minus AI remaining-health fraction in [-1,+1].
    /// If duplicate ids disagree, the first snapshot is authoritative for this calculation.
    /// </summary>
    public static float CalculatePooledHealthMargin(
        IEnumerable<UnitHealthSnapshot> snapshots,
        out int distinctAiUnits,
        out int distinctPlayerUnits)
    {
        distinctAiUnits = 0;
        distinctPlayerUnits = 0;
        float aiInitial = 0f, aiRemaining = 0f;
        float playerInitial = 0f, playerRemaining = 0f;
        HashSet<string> seenIds = new HashSet<string>(StringComparer.Ordinal);
        if (snapshots != null)
        {
            foreach (UnitHealthSnapshot snapshot in snapshots)
            {
                if (string.IsNullOrEmpty(snapshot.unitId) || !seenIds.Add(snapshot.unitId)) continue;
                if (snapshot.side == TeamSide.AI)
                {
                    distinctAiUnits++;
                    aiInitial += Mathf.Max(0f, snapshot.initialHp);
                    aiRemaining += Mathf.Clamp(snapshot.remainingHp, 0f, Mathf.Max(0f, snapshot.initialHp));
                }
                else
                {
                    distinctPlayerUnits++;
                    playerInitial += Mathf.Max(0f, snapshot.initialHp);
                    playerRemaining += Mathf.Clamp(snapshot.remainingHp, 0f, Mathf.Max(0f, snapshot.initialHp));
                }
            }
        }

        float aiFraction = aiInitial > 0f ? aiRemaining / aiInitial : 0f;
        float playerFraction = playerInitial > 0f ? playerRemaining / playerInitial : 0f;
        return Mathf.Clamp(playerFraction - aiFraction, -1f, 1f);
    }

    /// <summary>
    /// Calculates per-engagement pressure and combines directional pressure by taking the maximum
    /// in each direction. Travel and base damage are kept separate so Unity observations can check them.
    /// </summary>
    public static GlobalForecast Calculate(
        IEnumerable<EngagementInput> inputs,
        IEnumerable<UnitHealthSnapshot> pooledHealthSnapshots = null)
    {
        GlobalForecast result = new GlobalForecast
        {
            engagements = new List<EngagementForecast>(),
            signedHealthMargin = 0f
        };
        result.signedHealthMargin = CalculatePooledHealthMargin(
            pooledHealthSnapshots, out result.distinctAiUnitCount, out result.distinctPlayerUnitCount);
        if (inputs == null) return result;

        float maxAiDomination = 0f;
        float maxPlayerDomination = 0f;
        foreach (EngagementInput input in inputs)
        {
            float baseHp = input.virtualBaseHp > 0f ? input.virtualBaseHp : 100f;
            float aiTravel = CalculateTravelSeconds(input.aiDistanceToPlayerBase, input.aiMoveSpeed,
                input.forecast.aiPredictedRemainingFraction);
            float playerTravel = CalculateTravelSeconds(input.playerDistanceToAiBase, input.playerMoveSpeed,
                input.forecast.playerPredictedRemainingFraction);
            float aiBaseDamage = CalculateBaseDamageSeconds(baseHp, input.forecast.aiEffectiveDps,
                input.forecast.aiPredictedRemainingFraction);
            float playerBaseDamage = CalculateBaseDamageSeconds(baseHp, input.forecast.playerEffectiveDps,
                input.forecast.playerPredictedRemainingFraction);
            float battleSeconds = input.forecast.predictedBattleDurationSeconds;
            float aiLoss = SumTimes(battleSeconds, aiTravel, aiBaseDamage);
            float playerLoss = SumTimes(battleSeconds, playerTravel, playerBaseDamage);
            float margin = Mathf.Clamp(input.forecast.signedHealthMargin, -1f, 1f);
            float aiDomination = margin < 0f ? SafePressure(-margin, aiLoss) : 0f;
            float playerDomination = margin > 0f ? SafePressure(margin, playerLoss) : 0f;

            result.engagements.Add(new EngagementForecast
            {
                engagementId = input.engagementId,
                signedHealthMargin = margin,
                battleSeconds = battleSeconds,
                aiTravelSeconds = aiTravel,
                playerTravelSeconds = playerTravel,
                aiBaseDamageSeconds = aiBaseDamage,
                playerBaseDamageSeconds = playerBaseDamage,
                aiLossSeconds = aiLoss,
                playerLossSeconds = playerLoss,
                aiDomination = aiDomination,
                playerDomination = playerDomination,
                netDominance = aiDomination - playerDomination
            });
            maxAiDomination = Mathf.Max(maxAiDomination, aiDomination);
            maxPlayerDomination = Mathf.Max(maxPlayerDomination, playerDomination);
        }

        result.aiDomination = maxAiDomination;
        result.playerDomination = maxPlayerDomination;
        result.netDominance = maxAiDomination - maxPlayerDomination;
        return result;
    }

    /// <summary>Proactive utility is the increase in AI domination over the fixed trial interval.</summary>
    public static float CalculateProactiveUtility(float aiDominationAtStart, float aiDominationAtEnd)
    {
        return aiDominationAtEnd - aiDominationAtStart;
    }

    /// <summary>Passive utility is player domination prevented by the defender in matched conditions.</summary>
    public static float CalculatePassiveUtility(float playerDominationWithoutDefender, float playerDominationWithDefender)
    {
        return playerDominationWithoutDefender - playerDominationWithDefender;
    }

    static float CalculateTravelSeconds(float distance, float moveSpeed, float remainingFraction)
    {
        if (remainingFraction <= ViabilityEpsilon) return float.PositiveInfinity;
        float safeDistance = Mathf.Max(0f, distance);
        if (safeDistance <= 0f) return 0f;
        if (moveSpeed <= 0f) return float.PositiveInfinity;
        return safeDistance / moveSpeed;
    }

    static float CalculateBaseDamageSeconds(float baseHp, float dps, float remainingFraction)
    {
        if (remainingFraction <= ViabilityEpsilon || dps <= 0f) return float.PositiveInfinity;
        return Mathf.Max(0f, baseHp) / dps;
    }

    static float SumTimes(float battle, float travel, float baseDamage)
    {
        if (float.IsNaN(battle) || float.IsNaN(travel) || float.IsNaN(baseDamage) ||
            float.IsInfinity(battle) || float.IsInfinity(travel) || float.IsInfinity(baseDamage))
            return float.PositiveInfinity;
        return Mathf.Max(0f, battle) + Mathf.Max(0f, travel) + Mathf.Max(0f, baseDamage);
    }

    static float SafePressure(float marginMagnitude, float lossSeconds)
    {
        if (marginMagnitude <= 0f || float.IsNaN(lossSeconds) || float.IsInfinity(lossSeconds) || lossSeconds <= 0f)
            return 0f;
        return marginMagnitude / lossSeconds;
    }
}
