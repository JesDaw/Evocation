#if UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using NUnit.Framework;

public class ExpectedOutcomeCalculatorTests
{
    [Test]
    public void IdenticalArmies_ReturnTie()
    {
        var unit = new ExpectedOutcomeCalculator.CombatProfile(10f, 100f, 3f, 2f, 1);
        float outcome = ExpectedOutcomeCalculator.EvaluateProfiles(
            new List<ExpectedOutcomeCalculator.CombatProfile> { unit },
            new List<ExpectedOutcomeCalculator.CombatProfile> { unit });

        Assert.That(outcome, Is.EqualTo(0f).Within(0.0001f));
    }

    [Test]
    public void PositionedDuel_ResolvesSimultaneousLethalHitsTogether()
    {
        var ai = CreatePositionedDuelProfile(0f, 100f, 1f, 100f, 0f, 0.5f);
        var player = CreatePositionedDuelProfile(0f, 100f, 1f, 100f, 0f, 0.5f);

        ExpectedOutcomeCalculator.DetailedForecast forecast =
            ExpectedOutcomeCalculator.EvaluatePositionedDuelDetailed(ai, player, 0.02f, 5f);

        Assert.That(forecast.usesPositionedDuelSimulation, Is.True);
        Assert.That(forecast.aiPredictedRemainingHp, Is.Zero);
        Assert.That(forecast.playerPredictedRemainingHp, Is.Zero);
        Assert.That(forecast.signedHealthMargin, Is.Zero.Within(0.0001f));
        Assert.That(forecast.predictedHitCount, Is.EqualTo(2));
    }

    [Test]
    public void PositionedDuel_ResolvesSimultaneousLethalProjectileImpactsTogether()
    {
        var ai = CreatePositionedDuelProfile(0f, 100f, 2f, 100f, 2f, 0.5f, true);
        var player = CreatePositionedDuelProfile(1f, 100f, 2f, 100f, 2f, 0.5f, true);

        ExpectedOutcomeCalculator.DetailedForecast forecast =
            ExpectedOutcomeCalculator.EvaluatePositionedDuelDetailed(ai, player, 0.02f, 5f);

        Assert.That(forecast.aiPredictedRemainingHp, Is.Zero);
        Assert.That(forecast.playerPredictedRemainingHp, Is.Zero);
        Assert.That(forecast.signedHealthMargin, Is.Zero.Within(0.0001f));
        Assert.That(forecast.predictedHitCount, Is.EqualTo(2));
    }

    [Test]
    public void PositionedDuel_EngagementRangeCanExceedAttackRangeAndKeepSwingingAtEmptySpace()
    {
        var ai = CreatePositionedDuelProfile(0f, 100f, 2f, 10f, 0.1f, 0.5f);
        var player = CreatePositionedDuelProfile(1f, 100f, 2f, 10f, 0.1f, 0.5f);

        ExpectedOutcomeCalculator.DetailedForecast forecast =
            ExpectedOutcomeCalculator.EvaluatePositionedDuelDetailed(ai, player, 0.02f, 2f);

        Assert.That(forecast.predictedHitCount, Is.Zero);
        Assert.That(forecast.durationIsFinite, Is.False);
        Assert.That(forecast.aiPredictedRemainingHp, Is.EqualTo(100f));
        Assert.That(forecast.playerPredictedRemainingHp, Is.EqualTo(100f));
    }

    static ExpectedOutcomeCalculator.CombatProfile CreatePositionedDuelProfile(
        float x,
        float hp,
        float engagementRange,
        float damage,
        float hitRange,
        float cooldown,
        bool projectile = false)
    {
        var profile = new ExpectedOutcomeCalculator.CombatProfile(0f, hp, hitRange, 2f, 1, 0f, 1f, cooldown, 0f)
        {
            startingX = x,
            hasStartingPosition = true,
            engagementRange = engagementRange,
            initialKnockbackMeter = 10f,
            knockbackThreshold = 10f,
            knockbackDuration = 0.4f,
            knockbackDefaultSpeed = 1f,
            attackRecoverySeconds = 0.1f,
            offensiveActions = new List<ExpectedOutcomeCalculator.OffensiveActionProfile>
            {
                new ExpectedOutcomeCalculator.OffensiveActionProfile(
                    "test", 1, hitRange, damage, 0f, cooldown, projectile, projectile ? 20f : 0f,
                    projectile ? 5f : 0f)
            }
        };
        return profile;
    }

    [Test]
    public void OneVsOne_PredictsSignedRemainingHealthDifference()
    {
        var strongerAi = new ExpectedOutcomeCalculator.CombatProfile(10f, 100f, 3f, 2f, 1);
        var weakerPlayer = new ExpectedOutcomeCalculator.CombatProfile(5f, 100f, 3f, 2f, 1);

        float outcome = ExpectedOutcomeCalculator.EvaluateProfiles(
            new List<ExpectedOutcomeCalculator.CombatProfile> { strongerAi },
            new List<ExpectedOutcomeCalculator.CombatProfile> { weakerPlayer });

        // Team one (AI/negative) survives at half health; team two (Player/positive) dies.
        Assert.That(outcome, Is.EqualTo(-0.5f).Within(0.0001f));
        Assert.That(outcome, Is.EqualTo(ExpectedOutcomeCalculator.CalculateSignedRemainingHealthMargin(
            100f, 100f, 50f, 0f)).Within(0.0001f));
    }

    [Test]
    public void DetailedForecast_ReportsWinnerHealthDpsAndDuration()
    {
        var ai = new ExpectedOutcomeCalculator.CombatProfile(10f, 100f, 3f, 2f, 1, 0f, 1f, 1f, 0.2f);
        var player = new ExpectedOutcomeCalculator.CombatProfile(5f, 100f, 3f, 2f, 1, 0f, 1f, 2f, 0.3f);

        ExpectedOutcomeCalculator.DetailedForecast forecast = ExpectedOutcomeCalculator.EvaluateProfilesDetailed(
            new List<ExpectedOutcomeCalculator.CombatProfile> { ai },
            new List<ExpectedOutcomeCalculator.CombatProfile> { player });

        Assert.That(forecast.signedHealthMargin, Is.EqualTo(-0.5f).Within(0.0001f));
        Assert.That(forecast.winner, Is.EqualTo(ExpectedOutcomeCalculator.ForecastWinner.AI));
        Assert.That(forecast.aiInitialHp, Is.EqualTo(100f).Within(0.0001f));
        Assert.That(forecast.aiPredictedRemainingHp, Is.EqualTo(50f).Within(0.0001f));
        Assert.That(forecast.playerPredictedRemainingHp, Is.EqualTo(0f).Within(0.0001f));
        Assert.That(forecast.aiEffectiveDps, Is.EqualTo(10f).Within(0.0001f));
        Assert.That(forecast.aiAverageCycleSeconds, Is.EqualTo(1f).Within(0.0001f));
        Assert.That(forecast.aiFirstHitStartupSeconds, Is.EqualTo(0.2f).Within(0.0001f));
        Assert.That(forecast.predictedBattleDurationSeconds, Is.EqualTo(10f).Within(0.0001f));
        Assert.That(forecast.durationIsFinite, Is.True);
    }

    [Test]
    public void DetailedForecast_IncludesRangeOpeningDamageAndTime()
    {
        var longRange = new ExpectedOutcomeCalculator.CombatProfile(10f, 50f, 10f, 2f, 1);
        var shortRange = new ExpectedOutcomeCalculator.CombatProfile(10f, 100f, 2f, 2f, 1);

        ExpectedOutcomeCalculator.DetailedForecast forecast = ExpectedOutcomeCalculator.EvaluateProfilesDetailed(
            new List<ExpectedOutcomeCalculator.CombatProfile> { longRange },
            new List<ExpectedOutcomeCalculator.CombatProfile> { shortRange });

        Assert.That(forecast.aiOpeningLeadSeconds, Is.EqualTo(2f).Within(0.0001f));
        Assert.That(forecast.openingLeadDurationSeconds, Is.EqualTo(2f).Within(0.0001f));
        Assert.That(forecast.aiOpeningDamage, Is.EqualTo(20f).Within(0.0001f));
        Assert.That(forecast.signedHealthMargin, Is.EqualTo(0.3f).Within(0.0001f));
        Assert.That(forecast.predictedBattleDurationSeconds, Is.EqualTo(7f).Within(0.0001f));
    }

    [Test]
    public void DetailedForecast_NonDamagingTeamsAreUndeterminedWithInfiniteDuration()
    {
        var ai = new ExpectedOutcomeCalculator.CombatProfile(0f, 100f, 3f, 2f, 1);
        var player = new ExpectedOutcomeCalculator.CombatProfile(0f, 100f, 3f, 2f, 1);

        ExpectedOutcomeCalculator.DetailedForecast forecast = ExpectedOutcomeCalculator.EvaluateProfilesDetailed(
            new List<ExpectedOutcomeCalculator.CombatProfile> { ai },
            new List<ExpectedOutcomeCalculator.CombatProfile> { player });

        Assert.That(forecast.winner, Is.EqualTo(ExpectedOutcomeCalculator.ForecastWinner.DrawOrUndetermined));
        Assert.That(forecast.signedHealthMargin, Is.EqualTo(0f).Within(0.0001f));
        Assert.That(forecast.durationIsFinite, Is.False);
        Assert.That(float.IsPositiveInfinity(forecast.predictedBattleDurationSeconds), Is.True);
    }

    [Test]
    public void DetailedForecast_IdenticalTeamsAreDrawAndKeepFloatAdapterInSync()
    {
        var profile = new ExpectedOutcomeCalculator.CombatProfile(8f, 75f, 3f, 2f, 1, 0f, 1f, 1.2f, 0.25f);
        var teamA = new List<ExpectedOutcomeCalculator.CombatProfile> { profile };
        var teamB = new List<ExpectedOutcomeCalculator.CombatProfile> { profile };

        ExpectedOutcomeCalculator.DetailedForecast forecast = ExpectedOutcomeCalculator.EvaluateProfilesDetailed(teamA, teamB);

        Assert.That(forecast.winner, Is.EqualTo(ExpectedOutcomeCalculator.ForecastWinner.DrawOrUndetermined));
        Assert.That(forecast.signedHealthMargin, Is.EqualTo(0f).Within(0.0001f));
        Assert.That(ExpectedOutcomeCalculator.EvaluateProfiles(teamA, teamB), Is.EqualTo(forecast.signedHealthMargin).Within(0.0001f));
        Assert.That(forecast.aiPredictedRemainingFraction, Is.EqualTo(forecast.playerPredictedRemainingFraction).Within(0.0001f));
    }

    [Test]
    public void DetailedForecast_EmptyTeamReportsCertainWinForPresentSide()
    {
        var player = new ExpectedOutcomeCalculator.CombatProfile(5f, 80f, 2f, 2f, 1);

        ExpectedOutcomeCalculator.DetailedForecast forecast = ExpectedOutcomeCalculator.EvaluateProfilesDetailed(
            new List<ExpectedOutcomeCalculator.CombatProfile>(),
            new List<ExpectedOutcomeCalculator.CombatProfile> { player });

        Assert.That(forecast.signedHealthMargin, Is.EqualTo(1f).Within(0.0001f));
        Assert.That(forecast.winner, Is.EqualTo(ExpectedOutcomeCalculator.ForecastWinner.Player));
        Assert.That(forecast.aiPredictedRemainingHp, Is.EqualTo(0f).Within(0.0001f));
        Assert.That(forecast.playerPredictedRemainingHp, Is.EqualTo(80f).Within(0.0001f));
    }

    [Test]
    public void SignedRemainingHealthMargin_UsesHealthFractionsBelowOneHp()
    {
        float margin = ExpectedOutcomeCalculator.CalculateSignedRemainingHealthMargin(0.5f, 0.5f, 0.25f, 0.5f);

        Assert.That(margin, Is.EqualTo(0.5f).Within(0.0001f));
    }

    [Test]
    public void Domination_PoolsDistinctUnitHealthOnceAcrossEngagements()
    {
        var snapshots = new List<CombatDominationCalculator.UnitHealthSnapshot>
        {
            new CombatDominationCalculator.UnitHealthSnapshot("ai-1", CombatDominationCalculator.TeamSide.AI, 100f, 50f),
            new CombatDominationCalculator.UnitHealthSnapshot("ai-1", CombatDominationCalculator.TeamSide.AI, 100f, 0f),
            new CombatDominationCalculator.UnitHealthSnapshot("ai-2", CombatDominationCalculator.TeamSide.AI, 100f, 100f),
            new CombatDominationCalculator.UnitHealthSnapshot("player-1", CombatDominationCalculator.TeamSide.Player, 100f, 100f)
        };

        float margin = CombatDominationCalculator.CalculatePooledHealthMargin(snapshots, out int aiCount, out int playerCount);

        Assert.That(aiCount, Is.EqualTo(2));
        Assert.That(playerCount, Is.EqualTo(1));
        Assert.That(margin, Is.EqualTo(0.25f).Within(0.0001f));
    }

    [Test]
    public void Domination_SeparatesBattleTravelAndBaseDamageTerms()
    {
        var forecast = new ExpectedOutcomeCalculator.DetailedForecast
        {
            signedHealthMargin = -0.4f,
            aiPredictedRemainingFraction = 0.4f,
            playerPredictedRemainingFraction = 0f,
            aiEffectiveDps = 20f,
            playerEffectiveDps = 10f,
            predictedBattleDurationSeconds = 3f
        };
        var input = new CombatDominationCalculator.EngagementInput
        {
            engagementId = "lane-a",
            forecast = forecast,
            aiMoveSpeed = 5f,
            playerMoveSpeed = 5f,
            aiDistanceToPlayerBase = 10f,
            playerDistanceToAiBase = 10f,
            virtualBaseHp = 100f
        };

        CombatDominationCalculator.GlobalForecast result = CombatDominationCalculator.Calculate(new[] { input });

        Assert.That(result.engagements.Count, Is.EqualTo(1));
        Assert.That(result.engagements[0].battleSeconds, Is.EqualTo(3f).Within(0.0001f));
        Assert.That(result.engagements[0].aiTravelSeconds, Is.EqualTo(2f).Within(0.0001f));
        Assert.That(result.engagements[0].aiBaseDamageSeconds, Is.EqualTo(5f).Within(0.0001f));
        Assert.That(result.engagements[0].aiLossSeconds, Is.EqualTo(10f).Within(0.0001f));
        Assert.That(result.aiDomination, Is.EqualTo(0.04f).Within(0.0001f));
        Assert.That(result.playerDomination, Is.EqualTo(0f).Within(0.0001f));
        Assert.That(result.netDominance, Is.EqualTo(0.04f).Within(0.0001f));
    }

    [Test]
    public void Domination_TieAndNonviableSurvivorProduceNoPressure()
    {
        var forecast = new ExpectedOutcomeCalculator.DetailedForecast
        {
            signedHealthMargin = 0f,
            aiPredictedRemainingFraction = 0f,
            playerPredictedRemainingFraction = 0f,
            predictedBattleDurationSeconds = 4f
        };
        CombatDominationCalculator.GlobalForecast result = CombatDominationCalculator.Calculate(new[]
        {
            new CombatDominationCalculator.EngagementInput { forecast = forecast, aiMoveSpeed = 0f, playerMoveSpeed = 0f }
        });

        Assert.That(result.aiDomination, Is.EqualTo(0f));
        Assert.That(result.playerDomination, Is.EqualTo(0f));
        Assert.That(float.IsPositiveInfinity(result.engagements[0].aiTravelSeconds), Is.True);
        Assert.That(float.IsPositiveInfinity(result.engagements[0].aiBaseDamageSeconds), Is.True);
    }

    [Test]
    public void ProactiveUtility_IsIncreaseInAiDomination()
    {
        Assert.That(CombatDominationCalculator.CalculateProactiveUtility(0.1f, 0.35f), Is.EqualTo(0.25f).Within(0.0001f));
    }

    [Test]
    public void PassiveUtility_IsPlayerDominationPrevented()
    {
        Assert.That(CombatDominationCalculator.CalculatePassiveUtility(0.4f, 0.15f), Is.EqualTo(0.25f).Within(0.0001f));
        Assert.That(CombatDominationCalculator.CalculatePassiveUtility(0.1f, 0.2f), Is.EqualTo(-0.1f).Within(0.0001f));
    }

    [Test]
    public void SwappingSides_NegatesTheSameHealthMargin()
    {
        var stronger = new ExpectedOutcomeCalculator.CombatProfile(10f, 100f, 3f, 2f, 1);
        var weaker = new ExpectedOutcomeCalculator.CombatProfile(5f, 100f, 3f, 2f, 1);

        float first = ExpectedOutcomeCalculator.EvaluateProfiles(
            new List<ExpectedOutcomeCalculator.CombatProfile> { stronger },
            new List<ExpectedOutcomeCalculator.CombatProfile> { weaker });
        float swapped = ExpectedOutcomeCalculator.EvaluateProfiles(
            new List<ExpectedOutcomeCalculator.CombatProfile> { weaker },
            new List<ExpectedOutcomeCalculator.CombatProfile> { stronger });

        Assert.That(swapped, Is.EqualTo(-first).Within(0.0001f));
    }

    [Test]
    public void ObservedHealthMargin_UsesTeamBPositiveAndTieZero()
    {
        float teamAWins = ExpectedOutcomeCalculator.CalculateSignedRemainingHealthMargin(100f, 100f, 50f, 0f);
        float teamBWins = ExpectedOutcomeCalculator.CalculateSignedRemainingHealthMargin(100f, 100f, 0f, 25f);
        float tie = ExpectedOutcomeCalculator.CalculateSignedRemainingHealthMargin(100f, 100f, 0f, 0f);

        Assert.That(teamAWins, Is.EqualTo(-0.5f).Within(0.0001f));
        Assert.That(teamBWins, Is.EqualTo(0.25f).Within(0.0001f));
        Assert.That(tie, Is.EqualTo(0f).Within(0.0001f));
    }

    [Test]
    public void MoreUnits_GainNonlinearCombinedStrength()
    {
        var unit = new ExpectedOutcomeCalculator.CombatProfile(10f, 100f, 3f, 2f, 1);
        var aiSwarm = new List<ExpectedOutcomeCalculator.CombatProfile> { unit, unit, unit };
        var playerArmy = new List<ExpectedOutcomeCalculator.CombatProfile> { unit };

        Assert.That(ExpectedOutcomeCalculator.EvaluateProfiles(aiSwarm, playerArmy), Is.LessThan(0f));
    }

    [Test]
    public void Aoe_GainsEffectivenessAgainstMultipleTargets()
    {
        var singleTarget = new ExpectedOutcomeCalculator.CombatProfile(10f, 100f, 3f, 2f, 1);
        var aoe = new ExpectedOutcomeCalculator.CombatProfile(10f, 100f, 3f, 2f, 5);
        var aiSingle = new List<ExpectedOutcomeCalculator.CombatProfile> { singleTarget };
        var aiAoe = new List<ExpectedOutcomeCalculator.CombatProfile> { aoe };
        var playerSwarm = new List<ExpectedOutcomeCalculator.CombatProfile>
        {
            new ExpectedOutcomeCalculator.CombatProfile(2f, 20f, 1f, 2f, 1),
            new ExpectedOutcomeCalculator.CombatProfile(2f, 20f, 1f, 2f, 1),
            new ExpectedOutcomeCalculator.CombatProfile(2f, 20f, 1f, 2f, 1),
            new ExpectedOutcomeCalculator.CombatProfile(2f, 20f, 1f, 2f, 1)
        };

        float singleOutcome = ExpectedOutcomeCalculator.EvaluateProfiles(aiSingle, playerSwarm);
        float aoeOutcome = ExpectedOutcomeCalculator.EvaluateProfiles(aiAoe, playerSwarm);
        Assert.That(aoeOutcome, Is.LessThan(singleOutcome));
    }

    [Test]
    public void RangeAdvantage_ImprovesEstimatedOutcome()
    {
        var longRange = new ExpectedOutcomeCalculator.CombatProfile(10f, 100f, 10f, 2f, 1);
        var shortRange = new ExpectedOutcomeCalculator.CombatProfile(10f, 100f, 2f, 2f, 1);
        var opponent = new ExpectedOutcomeCalculator.CombatProfile(10f, 100f, 2f, 2f, 1);

        float longRangeOutcome = ExpectedOutcomeCalculator.EvaluateProfiles(
            new List<ExpectedOutcomeCalculator.CombatProfile> { longRange },
            new List<ExpectedOutcomeCalculator.CombatProfile> { opponent });
        float shortRangeOutcome = ExpectedOutcomeCalculator.EvaluateProfiles(
            new List<ExpectedOutcomeCalculator.CombatProfile> { shortRange },
            new List<ExpectedOutcomeCalculator.CombatProfile> { opponent });

        Assert.That(longRangeOutcome, Is.LessThan(shortRangeOutcome));
    }

    [Test]
    public void AoeTargetLimit_CapsTargetMultiplier()
    {
        var limitedAoe = new ExpectedOutcomeCalculator.CombatProfile(10f, 100f, 3f, 2f, 2);
        var unlimitedAoe = new ExpectedOutcomeCalculator.CombatProfile(10f, 100f, 3f, 2f, int.MaxValue);
        var twoTargets = new List<ExpectedOutcomeCalculator.CombatProfile>
        {
            new ExpectedOutcomeCalculator.CombatProfile(2f, 20f, 1f, 2f, 1),
            new ExpectedOutcomeCalculator.CombatProfile(2f, 20f, 1f, 2f, 1)
        };

        float limitedOutcome = ExpectedOutcomeCalculator.EvaluateProfiles(
            new List<ExpectedOutcomeCalculator.CombatProfile> { limitedAoe }, twoTargets);
        float unlimitedOutcome = ExpectedOutcomeCalculator.EvaluateProfiles(
            new List<ExpectedOutcomeCalculator.CombatProfile> { unlimitedAoe }, twoTargets);

        Assert.That(unlimitedOutcome, Is.EqualTo(limitedOutcome).Within(0.0001f));
    }
}
#endif
