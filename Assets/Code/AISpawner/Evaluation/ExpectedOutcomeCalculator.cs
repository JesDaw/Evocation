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
    const float OutcomeEpsilon = 0.0001f;

    public enum ForecastWinner
    {
        DrawOrUndetermined,
        AI,
        Player
    }

    /// <summary>
    /// Detailed forecast. Aggregate team calls retain the legacy DPS approximation. Positioned 1v1
    /// validation calls use the explicit offensive-action hit schedule and model movement, knockback,
    /// action recovery, and projectile travel before scoring remaining health.
    /// </summary>
    public struct DetailedForecast
    {
        public float signedHealthMargin;
        public ForecastWinner winner;
        public float aiInitialHp;
        public float playerInitialHp;
        public float aiPredictedRemainingHp;
        public float playerPredictedRemainingHp;
        public float aiPredictedRemainingFraction;
        public float playerPredictedRemainingFraction;
        public float aiEffectiveDps;
        public float playerEffectiveDps;
        public float aiAverageCycleSeconds;
        public float playerAverageCycleSeconds;
        public float aiFirstHitStartupSeconds;
        public float playerFirstHitStartupSeconds;
        public float aiOpeningLeadSeconds;
        public float playerOpeningLeadSeconds;
        public float openingLeadDurationSeconds;
        public float aiOpeningDamage;
        public float playerOpeningDamage;
        public float predictedBattleDurationSeconds;
        public float predictedFirstPostKnockbackHitDelaySeconds;
        public float predictedEngagementReentryDelaySeconds;
        public int predictedHitCount;
        public int predictedKnockbackCount;
        public bool usesPositionedDuelSimulation;
        public bool usesAggregateTeamApproximation;
        public bool durationIsFinite;
        public List<DuelEventTrace> eventTrace;
    }

    [System.Serializable]
    public class DuelEventTrace
    {
        public float timeFromTrialStartSeconds;
        public float timeFromFirstAttackSeconds;
        public string eventType;
        public string actorSide;
        public string targetSide;
        public string actionName;
        public float actorX;
        public float targetX;
        public float separation;
        public float engagementRange;
        public float attackHitRange;
        public float actorMoveSpeed;
        public float targetMoveSpeed;
        public float attackStartupSeconds;
        public float attackRecoverySeconds;
        public float configuredCooldownSeconds;
        public float cooldownBeforeSeconds;
        public float cooldownAfterSeconds;
        public float projectileTravelSeconds;
        public float damage;
        public float actorHpBefore;
        public float actorHpAfter;
        public float targetHpBefore;
        public float targetHpAfter;
        public float knockbackAmount;
        public float targetKnockbackMeterBefore;
        public float targetKnockbackMeterAfter;
        public float knockbackThreshold;
        public float knockbackDurationSeconds;
        public float knockbackSlideDistance;
        public float observedActionStateElapsedSeconds;
        public float animatorNormalizedTime;
        public float cooldownRemainingSeconds;
        public bool animatorInTransition;
        public bool hitboxFoundTarget;
    }

    public struct OffensiveActionProfile
    {
        public string actionName;
        public int priority;
        public float hitRange;
        public float damagePerHit;
        public float knockbackPerHit;
        public float cooldownSeconds;
        public bool isProjectile;
        public float projectileSpeed;
        public float projectileMaxTravelTime;
        public AnimationCurve projectileSpeedCurve;

        public OffensiveActionProfile(
            string actionName,
            int priority,
            float hitRange,
            float damagePerHit,
            float knockbackPerHit,
            float cooldownSeconds,
            bool isProjectile = false,
            float projectileSpeed = 0f,
            float projectileMaxTravelTime = 0f,
            AnimationCurve projectileSpeedCurve = null)
        {
            this.actionName = actionName ?? string.Empty;
            this.priority = priority;
            this.hitRange = Mathf.Max(0f, hitRange);
            this.damagePerHit = Mathf.Max(0f, damagePerHit);
            this.knockbackPerHit = Mathf.Max(0f, knockbackPerHit);
            this.cooldownSeconds = Mathf.Max(0f, cooldownSeconds);
            this.isProjectile = isProjectile;
            this.projectileSpeed = Mathf.Max(0f, projectileSpeed);
            this.projectileMaxTravelTime = Mathf.Max(0f, projectileMaxTravelTime);
            this.projectileSpeedCurve = projectileSpeedCurve;
        }
    }

    public struct CombatProfile
    {
        public float dps;
        public float hp;
        public float range;
        public float moveSpeed;
        public int maxTargets;
        public float utilityDps;
        public float threatWeight;
        public float cycleSeconds;
        public float attackStartupSeconds;
        public float startingX;
        public bool hasStartingPosition;
        public float engagementRange;
        public float initialKnockbackMeter;
        public float knockbackThreshold;
        public float knockbackDuration;
        public float knockbackDefaultSpeed;
        public AnimationCurve knockbackSpeedCurve;
        public float attackRecoverySeconds;
        public List<OffensiveActionProfile> offensiveActions;

        public bool IsAOE => maxTargets > 1;

        public CombatProfile(
            float dps,
            float hp,
            float range,
            float moveSpeed,
            int maxTargets,
            float utilityDps = 0f,
            float threatWeight = 1f,
            float cycleSeconds = 0f,
            float attackStartupSeconds = 0f)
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
            this.cycleSeconds = Mathf.Max(0f, cycleSeconds);
            this.attackStartupSeconds = Mathf.Max(0f, attackStartupSeconds);
            startingX = 0f;
            hasStartingPosition = false;
            engagementRange = 0f;
            initialKnockbackMeter = 0f;
            knockbackThreshold = 0f;
            knockbackDuration = 0f;
            knockbackDefaultSpeed = 0f;
            knockbackSpeedCurve = null;
            attackRecoverySeconds = 0f;
            offensiveActions = null;
        }
    }

    public static float CalculateExpectedOutcome(
        List<Stats> aiTeam,
        List<Stats> playerTeam,
        ScriptableStats extraCharacter = null,
        int extraCharacterCopies = 1)
    {
        return CalculateExpectedOutcomeDetailed(aiTeam, playerTeam, extraCharacter, extraCharacterCopies).signedHealthMargin;
    }

    public static DetailedForecast CalculateExpectedOutcomeDetailed(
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

        return EvaluateProfilesDetailed(aiProfiles, playerProfiles);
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
        return EvaluateProfilesDetailed(aiTeam, playerTeam).signedHealthMargin;
    }

    /// <summary>
    /// Returns the signed remaining-health forecast and its main assumptions.
    /// Battle duration is measured from attack-sequence start and is an aggregate
    /// constant-DPS estimate; it is not a movement-to-contact simulation.
    /// </summary>
    public static DetailedForecast EvaluateProfilesDetailed(
        List<CombatProfile> aiTeam,
        List<CombatProfile> playerTeam)
    {
        if (aiTeam == null) aiTeam = new List<CombatProfile>();
        if (playerTeam == null) playerTeam = new List<CombatProfile>();

        float aiHp = TotalHp(aiTeam);
        float playerHp = TotalHp(playerTeam);

        float initialAiHp = aiHp;
        float initialPlayerHp = playerHp;
        float aiDps = CalculateEffectiveDps(aiTeam, playerTeam.Count);
        float playerDps = CalculateEffectiveDps(playerTeam, aiTeam.Count);

        // Model a range advantage as damage dealt before both sides can attack.
        float aiOpeningLead = CalculateTeamOpeningLead(aiTeam, playerTeam);
        float playerOpeningLead = CalculateTeamOpeningLead(playerTeam, aiTeam);
        float openingLeadDuration = Mathf.Abs(aiOpeningLead - playerOpeningLead);
        float aiOpeningDamage = aiDps * Mathf.Max(0f, aiOpeningLead - playerOpeningLead);
        float playerOpeningDamage = playerDps * Mathf.Max(0f, playerOpeningLead - aiOpeningLead);
        aiHp = Mathf.Max(0f, aiHp - playerOpeningDamage);
        playerHp = Mathf.Max(0f, playerHp - aiOpeningDamage);

        float remainingAiFraction;
        float remainingPlayerFraction;
        float predictedDuration;
        if (aiHp <= 0f)
        {
            remainingAiFraction = 0f;
            remainingPlayerFraction = initialPlayerHp > 0f ? playerHp / initialPlayerHp : 0f;
            predictedDuration = playerDps > MinimumDps
                ? Mathf.Min(openingLeadDuration, (initialAiHp / playerDps))
                : openingLeadDuration;
        }
        else if (playerHp <= 0f)
        {
            remainingAiFraction = initialAiHp > 0f ? aiHp / initialAiHp : 0f;
            remainingPlayerFraction = 0f;
            predictedDuration = aiDps > MinimumDps
                ? Mathf.Min(openingLeadDuration, (initialPlayerHp / aiDps))
                : openingLeadDuration;
        }
        else if (initialAiHp <= 0f || initialPlayerHp <= 0f)
        {
            remainingAiFraction = initialAiHp > 0f ? aiHp / initialAiHp : 0f;
            remainingPlayerFraction = initialPlayerHp > 0f ? playerHp / initialPlayerHp : 0f;
            predictedDuration = 0f;
        }
        else
        {
            // Constant DPS is exact for one attacker against one target. For larger groups,
            // team DPS and health pools provide a simple, bounded first-order estimate.
            float aiKillTime = playerDps > MinimumDps ? aiHp / playerDps : float.PositiveInfinity;
            float playerKillTime = aiDps > MinimumDps ? playerHp / aiDps : float.PositiveInfinity;
            float fightEndTime = Mathf.Min(aiKillTime, playerKillTime);
            if (float.IsInfinity(fightEndTime))
            {
                remainingAiFraction = Mathf.Clamp01(aiHp / initialAiHp);
                remainingPlayerFraction = Mathf.Clamp01(playerHp / initialPlayerHp);
                predictedDuration = float.PositiveInfinity;
            }
            else
            {
                remainingAiFraction = Mathf.Clamp01((aiHp - playerDps * fightEndTime) / initialAiHp);
                remainingPlayerFraction = Mathf.Clamp01((playerHp - aiDps * fightEndTime) / initialPlayerHp);
                predictedDuration = openingLeadDuration + fightEndTime;
            }
        }

        float margin = Mathf.Clamp(remainingPlayerFraction - remainingAiFraction, -1f, 1f);
        return new DetailedForecast
        {
            signedHealthMargin = margin,
            winner = margin > OutcomeEpsilon ? ForecastWinner.Player :
                margin < -OutcomeEpsilon ? ForecastWinner.AI : ForecastWinner.DrawOrUndetermined,
            aiInitialHp = initialAiHp,
            playerInitialHp = initialPlayerHp,
            aiPredictedRemainingHp = remainingAiFraction * initialAiHp,
            playerPredictedRemainingHp = remainingPlayerFraction * initialPlayerHp,
            aiPredictedRemainingFraction = remainingAiFraction,
            playerPredictedRemainingFraction = remainingPlayerFraction,
            aiEffectiveDps = aiDps,
            playerEffectiveDps = playerDps,
            aiAverageCycleSeconds = AverageProfileValue(aiTeam, profile => profile.cycleSeconds),
            playerAverageCycleSeconds = AverageProfileValue(playerTeam, profile => profile.cycleSeconds),
            aiFirstHitStartupSeconds = AverageProfileValue(aiTeam, profile => profile.attackStartupSeconds),
            playerFirstHitStartupSeconds = AverageProfileValue(playerTeam, profile => profile.attackStartupSeconds),
            aiOpeningLeadSeconds = aiOpeningLead,
            playerOpeningLeadSeconds = playerOpeningLead,
            openingLeadDurationSeconds = openingLeadDuration,
            aiOpeningDamage = aiOpeningDamage,
            playerOpeningDamage = playerOpeningDamage,
            predictedBattleDurationSeconds = predictedDuration,
            usesAggregateTeamApproximation = aiTeam.Count > 1 || playerTeam.Count > 1,
            durationIsFinite = !float.IsNaN(predictedDuration) && !float.IsInfinity(predictedDuration)
        };
    }

    /// <summary>
    /// Position-aware 1v1 simulation used by validation. Existing aggregate profile callers
    /// keep their current behavior until the event forecast has passed held-out validation.
    /// </summary>
    public static DetailedForecast EvaluatePositionedDuelDetailed(
        CombatProfile ai,
        CombatProfile player,
        float simulationStepSeconds = 0.02f,
        float timeLimitSeconds = 180f)
    {
        if (!ai.hasStartingPosition || !player.hasStartingPosition)
            return EvaluateProfilesDetailed(new List<CombatProfile> { ai }, new List<CombatProfile> { player });

        return ExpectedOutcomeDuelSimulator.Evaluate(ai, player, simulationStepSeconds, timeLimitSeconds);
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
        float teamAFraction = teamAInitialHp > 0f
            ? Mathf.Clamp01(Mathf.Max(0f, teamARemainingHp) / teamAInitialHp)
            : 0f;
        float teamBFraction = teamBInitialHp > 0f
            ? Mathf.Clamp01(Mathf.Max(0f, teamBRemainingHp) / teamBInitialHp)
            : 0f;
        return teamBFraction - teamAFraction;
    }

    public static CombatProfile BuildCandidateProfile(
        ScriptableStats candidate,
        float threatWeight = 1f,
        float? startingX = null)
    {
        if (candidate == null)
            return new CombatProfile();

        PowerMath.UnitProfile profile = PowerMath.GetProfile(candidate);
        float utility = PowerMath.GetUtilityPower(candidate);

        var result = new CombatProfile(
            PowerMath.GetDPS(profile),
            profile.HP,
            profile.Range,
            profile.Move,
            profile.MaxTargets,
            utility,
            threatWeight,
            profile.Cooldown,
            candidate._AnimationStartupTime / 1000f);
        PopulatePositionedProfile(ref result, candidate, startingX);
        return result;
    }

    static CombatProfile BuildLiveProfile(Stats unit, float threatWeight = 1f)
    {
        PowerMath.UnitProfile profile = PowerMath.GetProfile(unit);
        float currentHp = Mathf.Max(0f, unit._CurrentHealth);
        float utility = PowerMath.GetUtilityPower(unit);

        var result = new CombatProfile(
            PowerMath.GetDPS(profile),
            currentHp,
            profile.Range,
            profile.Move,
            profile.MaxTargets,
            utility,
            threatWeight,
            profile.Cooldown,
            unit._AnimationStartupTime / 1000f);
        if (unit != null && unit.scriptableStats != null)
            PopulatePositionedProfile(ref result, unit.scriptableStats, unit.transform.position.x, unit._KnockBackHealth);
        return result;
    }

    static void PopulatePositionedProfile(
        ref CombatProfile profile,
        ScriptableStats stats,
        float? startingX,
        float? initialKnockbackMeter = null)
    {
        profile.startingX = startingX.GetValueOrDefault();
        profile.hasStartingPosition = startingX.HasValue;
        if (stats == null) return;

        profile.engagementRange = stats.GetEngagementDetectionRange();
        profile.initialKnockbackMeter = initialKnockbackMeter ?? stats._KnockBackMaxHealth;
        profile.knockbackThreshold = Mathf.Max(0f, stats._KnockBackMaxHealth);
        profile.knockbackDuration = Mathf.Max(0.01f, stats._CpuKnockBackDuration);
        profile.knockbackDefaultSpeed = Mathf.Max(0f, stats._KnockBackVelocity);
        profile.knockbackSpeedCurve = stats._CpuKnockBackSpeedCurve;
        profile.attackRecoverySeconds = Mathf.Max(0f, stats._AnimationRecoveryTime / 1000f + stats._ExtraEndlag);
        profile.offensiveActions = BuildOffensiveActionProfiles(stats);
    }

    static List<OffensiveActionProfile> BuildOffensiveActionProfiles(ScriptableStats stats)
    {
        var result = new List<OffensiveActionProfile>();
        if (stats == null || stats.CombatActions == null) return result;

        foreach (CombatAction action in stats.CombatActions)
        {
            if (action == null || action.targetFriendly ||
                (action.healthChangePercent >= 0f && action.knockbackPercent <= 0f))
                continue;

            float damage = action.healthChangePercent < 0f
                ? (action.ScaleEffectsWithUsersStats
                    ? stats._AttackDamage * Mathf.Abs(action.healthChangePercent)
                    : Mathf.Abs(action.healthChangePercent))
                : 0f;
            float knockback = action.knockbackPercent > 0f
                ? (action.ScaleEffectsWithUsersStats
                    ? stats._KnockBackDamage * action.knockbackPercent
                    : action.knockbackPercent)
                : 0f;

            float radius = Mathf.Max(0f, stats._HorizontalRange * action.rangePercent);
            float hitRange = action.extendsForward ? radius * 1.5f : radius;
            ProjectileSettings projectile = action.IsProjectileDelivery ? action.GetProjectileSettings() : null;
            result.Add(new OffensiveActionProfile(
                action.actionName,
                action.priority,
                hitRange,
                damage,
                knockback,
                Mathf.Max(0f, stats._ActionCooldown * action.castCooldown),
                action.IsProjectileDelivery,
                projectile != null ? projectile.speed : 0f,
                projectile != null ? projectile.maxTravelTime : 0f,
                projectile != null ? projectile.speedCurve : null));
        }

        result.Sort((a, b) => b.priority.CompareTo(a.priority));
        return result;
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

    static float AverageProfileValue(List<CombatProfile> team, System.Func<CombatProfile, float> selector)
    {
        if (team == null || team.Count == 0) return 0f;
        float total = 0f;
        foreach (CombatProfile profile in team) total += selector(profile);
        return total / team.Count;
    }
}
