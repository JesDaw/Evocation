using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Estimates battle outcomes as a signed remaining-health margin.
/// Positive outcomes favor Player/Allies; negative outcomes favor AI/Enemy.
/// </summary>
public static class ExpectedOutcomeCalculator
{
    const float MaxOpeningLeadSeconds = 3f;
    const float MinimumClosingSpeed = 0.25f;
    const float MinimumDps = 0.01f;

    public struct CombatProfile
    {
        public float dps;
        public float hp;
        public float range;
        public float moveSpeed;
        public int maxTargets;
        public float utilityDps;
        public float threatWeight;

        public bool IsAOE => maxTargets > 1;

        public CombatProfile(
            float dps,
            float hp,
            float range,
            float moveSpeed,
            int maxTargets,
            float utilityDps = 0f,
            float threatWeight = 1f)
        {
            this.dps = Mathf.Max(0f, dps);
            this.hp = Mathf.Max(0f, hp);
            this.range = Mathf.Max(0f, range);
            this.moveSpeed = Mathf.Max(0f, moveSpeed);
            this.maxTargets = maxTargets < 0
                ? 0
                : (maxTargets > PowerMath.UnlimitedTargetsThreshold ? int.MaxValue : maxTargets);
            this.utilityDps = Mathf.Max(0f, utilityDps);
            this.threatWeight = Mathf.Clamp(threatWeight, 0.05f, 4f);
        }
    }

    public static float CalculateExpectedOutcome(
        List<Stats> aiTeam,
        List<Stats> playerTeam,
        ScriptableStats extraCharacter = null,
        int extraCharacterCopies = 1)
    {
        List<CombatProfile> aiProfiles = BuildLiveProfiles(aiTeam);

        if (extraCharacter != null && extraCharacterCopies > 0)
        {
            CombatProfile candidateProfile = BuildCandidateProfile(extraCharacter);
            int copies = Mathf.Max(0, extraCharacterCopies);
            for (int i = 0; i < copies; i++)
                aiProfiles.Add(candidateProfile);
        }

        List<CombatProfile> playerProfiles = BuildLiveProfiles(playerTeam);

        return EvaluateProfiles(aiProfiles, playerProfiles);
    }

    /// <summary>
    /// Evaluates the entire battlefield at once while weighting threats by how close they are
    /// to the AI base (EnemyBase). Closer player units have higher urgency/weight.
    /// </summary>
    public static float CalculateDistanceWeightedOutcome(
        List<Stats> allAiUnits,
        List<Stats> allPlayerUnits,
        Vector3 aiBasePos,
        float laneLength,
        ScriptableStats extraCharacter = null,
        int extraCharacterCopies = 1)
    {
        float safeLaneLength = Mathf.Max(1f, laneLength);
        List<CombatProfile> aiProfiles = new List<CombatProfile>();

        if (allAiUnits != null)
        {
            foreach (Stats unit in allAiUnits)
            {
                if (unit == null || unit._IsDead || unit.scriptableStats == null || unit._CurrentHealth <= 0f)
                    continue;

                float distToAiBase = Mathf.Abs(unit.transform.position.x - aiBasePos.x);
                float proximityRatio = 1f - Mathf.Clamp01(distToAiBase / safeLaneLength);
                float weight = Mathf.Lerp(0.35f, 1.5f, proximityRatio);

                aiProfiles.Add(BuildLiveProfile(unit, weight));
            }
        }

        if (extraCharacter != null && extraCharacterCopies > 0)
        {
            CombatProfile candidateProfile = BuildCandidateProfile(extraCharacter, threatWeight: 1.25f);
            for (int i = 0; i < extraCharacterCopies; i++)
                aiProfiles.Add(candidateProfile);
        }

        List<CombatProfile> playerProfiles = new List<CombatProfile>();
        if (allPlayerUnits != null)
        {
            foreach (Stats unit in allPlayerUnits)
            {
                if (unit == null || unit._IsDead || unit.scriptableStats == null || unit._CurrentHealth <= 0f)
                    continue;

                // Player units close to the AI base get up to 2.5x weight; units far away at Player base get 0.25x weight.
                float distToAiBase = Mathf.Abs(unit.transform.position.x - aiBasePos.x);
                float proximityRatio = 1f - Mathf.Clamp01(distToAiBase / safeLaneLength);
                float urgencyWeight = Mathf.Lerp(0.25f, 2.5f, proximityRatio * proximityRatio);

                playerProfiles.Add(BuildLiveProfile(unit, urgencyWeight));
            }
        }

        return EvaluateProfiles(aiProfiles, playerProfiles);
    }

    /// <summary>
    /// Pure-math entry point for matchup tests.
    /// Returns the predicted signed difference in remaining team health fractions:
    /// Player fraction minus AI fraction, bounded to [-1, 1].
    /// </summary>
    public static float EvaluateProfiles(
        List<CombatProfile> aiTeam,
        List<CombatProfile> playerTeam)
    {
        if (aiTeam == null) aiTeam = new List<CombatProfile>();
        if (playerTeam == null) playerTeam = new List<CombatProfile>();

        float aiHp = TotalHp(aiTeam);
        float playerHp = TotalHp(playerTeam);

        if (aiHp <= 0f && playerHp <= 0f)
            return 0f;

        if (aiHp <= 0f)
            return 1f;

        if (playerHp <= 0f)
            return -1f;

        float aiDps = CalculateEffectiveDps(aiTeam, playerTeam.Count);
        float playerDps = CalculateEffectiveDps(playerTeam, aiTeam.Count);
        if (aiDps <= 0f && playerDps <= 0f)
            return 0f;

        float initialAiHp = aiHp;
        float initialPlayerHp = playerHp;

        // Model a range advantage as damage dealt before both sides can attack.
        // This keeps the output in the same health-fraction units as battle results.
        float aiOpeningLead = CalculateTeamOpeningLead(aiTeam, playerTeam);
        float playerOpeningLead = CalculateTeamOpeningLead(playerTeam, aiTeam);
        if (aiOpeningLead > playerOpeningLead)
            playerHp = Mathf.Max(0f, playerHp - aiDps * (aiOpeningLead - playerOpeningLead));
        else if (playerOpeningLead > aiOpeningLead)
            aiHp = Mathf.Max(0f, aiHp - playerDps * (playerOpeningLead - aiOpeningLead));

        float remainingAiFraction;
        float remainingPlayerFraction;
        if (aiHp <= 0f)
        {
            remainingAiFraction = 0f;
            remainingPlayerFraction = playerHp / initialPlayerHp;
        }
        else if (playerHp <= 0f)
        {
            remainingAiFraction = aiHp / initialAiHp;
            remainingPlayerFraction = 0f;
        }
        else
        {
            // Constant DPS is exact for one attacker against one target. For larger groups,
            // team DPS and health pools provide a simple, bounded first-order estimate.
            float aiKillTime = playerDps > MinimumDps ? aiHp / playerDps : float.PositiveInfinity;
            float playerKillTime = aiDps > MinimumDps ? playerHp / aiDps : float.PositiveInfinity;
            float fightEndTime = Mathf.Min(aiKillTime, playerKillTime);
            if (float.IsInfinity(fightEndTime))
                return 0f;

            remainingAiFraction = Mathf.Clamp01((aiHp - playerDps * fightEndTime) / initialAiHp);
            remainingPlayerFraction = Mathf.Clamp01((playerHp - aiDps * fightEndTime) / initialPlayerHp);
        }

        return Mathf.Clamp(remainingPlayerFraction - remainingAiFraction, -1f, 1f);
    }

    /// <summary>
    /// Scores an observed battle with Team A negative and Team B positive, using
    /// the difference in their remaining health fractions. A tie is zero.
    /// </summary>
    public static float CalculateSignedRemainingHealthMargin(
        float teamAInitialHp,
        float teamBInitialHp,
        float teamARemainingHp,
        float teamBRemainingHp)
    {
        float teamAFraction = Mathf.Clamp01(Mathf.Max(0f, teamARemainingHp) / Mathf.Max(1f, teamAInitialHp));
        float teamBFraction = Mathf.Clamp01(Mathf.Max(0f, teamBRemainingHp) / Mathf.Max(1f, teamBInitialHp));
        return teamBFraction - teamAFraction;
    }

    public static CombatProfile BuildCandidateProfile(
        ScriptableStats candidate,
        float threatWeight = 1f)
    {
        if (candidate == null)
            return new CombatProfile();

        PowerMath.UnitProfile profile = PowerMath.GetProfile(candidate);
        float utility = PowerMath.GetUtilityPower(candidate);

        return new CombatProfile(
            PowerMath.GetDPS(profile),
            profile.HP,
            profile.Range,
            profile.Move,
            profile.MaxTargets,
            utility,
            threatWeight);
    }

    static CombatProfile BuildLiveProfile(Stats unit, float threatWeight = 1f)
    {
        PowerMath.UnitProfile profile = PowerMath.GetProfile(unit);
        float currentHp = Mathf.Max(0f, unit._CurrentHealth);
        float utility = PowerMath.GetUtilityPower(unit);

        return new CombatProfile(
            PowerMath.GetDPS(profile),
            currentHp,
            profile.Range,
            profile.Move,
            profile.MaxTargets,
            utility,
            threatWeight);
    }

    static List<CombatProfile> BuildLiveProfiles(List<Stats> team)
    {
        List<CombatProfile> profiles = new List<CombatProfile>();
        if (team == null) return profiles;

        foreach (Stats unit in team)
        {
            if (unit == null || unit._IsDead || unit.scriptableStats == null)
                continue;

            float currentHp = Mathf.Max(0f, unit._CurrentHealth);
            if (currentHp <= 0f)
                continue;

            profiles.Add(BuildLiveProfile(unit, 1f));
        }

        return profiles;
    }

    static float CalculateEffectiveDps(List<CombatProfile> team, int opposingUnitCount)
    {
        float total = 0f;
        int safeOpposingCount = Mathf.Max(0, opposingUnitCount);
        int allyCountForSupport = Mathf.Max(0, team.Count - 1);
        foreach (CombatProfile attacker in team)
        {
            float supportMultiplier = allyCountForSupport > 0
                ? Mathf.Min(allyCountForSupport, 4) * 0.5f
                : 0.1f;
            float supportContribution = attacker.utilityDps * supportMultiplier;
            float offensiveContribution = attacker.dps * EffectiveTargetCount(attacker, safeOpposingCount);
            total += (offensiveContribution + supportContribution) * attacker.threatWeight;
        }
        return total;
    }

    static float CalculateTeamOpeningLead(List<CombatProfile> attackers, List<CombatProfile> defenders)
    {
        if (attackers == null || defenders == null || attackers.Count == 0 || defenders.Count == 0)
            return 0f;

        float total = 0f;
        foreach (CombatProfile attacker in attackers)
        {
            float lead = 0f;
            foreach (CombatProfile defender in defenders)
                lead += CalculateOpeningLead(attacker, defender.range, defender.moveSpeed);
            total += lead / defenders.Count;
        }
        return total / attackers.Count;
    }

    static float EffectiveTargetCount(
        CombatProfile attacker,
        int opposingUnitCount)
    {
        if (opposingUnitCount <= 0 || attacker.maxTargets <= 0)
            return 0f;

        if (!attacker.IsAOE)
            return 1f;

        return Mathf.Min(opposingUnitCount, attacker.maxTargets);
    }

    static float CalculateOpeningLead(
        CombatProfile attacker,
        float defenderRange,
        float defenderSpeed)
    {
        float rangeAdvantage = attacker.range - defenderRange;
        if (rangeAdvantage <= 0f)
            return 0f;

        float closingSpeed = Mathf.Max(
            MinimumClosingSpeed,
            attacker.moveSpeed + defenderSpeed);

        return Mathf.Clamp(
            rangeAdvantage / closingSpeed,
            0f,
            MaxOpeningLeadSeconds);
    }

    static float TotalHp(List<CombatProfile> team)
    {
        float total = 0f;
        foreach (CombatProfile unit in team)
            total += Mathf.Max(0f, unit.hp) * unit.threatWeight;

        return total;
    }
}
