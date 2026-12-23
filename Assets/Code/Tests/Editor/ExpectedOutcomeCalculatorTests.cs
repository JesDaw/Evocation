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
