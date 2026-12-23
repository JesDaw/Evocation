using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

public class BalanceSimulationRunner : MonoBehaviour
{
    [Header("1. Spawner References")]
    [Tooltip("The Allied SpawnObjects component (spawns test characters on player side).")]
    public SpawnObjects alliedSpawner;

    [Tooltip("The Enemy SpawnObjects component (spawns Anchor units on enemy side).")]
    public SpawnObjects enemySpawner;

    [Header("2. Game Roster")]
    [Tooltip("The fixed baseline unit every character is compared against (100% baseline).")]
    public ScriptableStats anchorUnit;

    [Tooltip("All ClanStats assets in the game.")]
    public ClanStats[] all_clan_stats;

    [Tooltip("Optional individual characters to test in addition to the clans above.")]
    public List<ScriptableStats> extraUnitsToTest = new List<ScriptableStats>();

    [Header("3. Cost & Power Scaling")]
    [Tooltip("Scales simulated Anchor-Equivalents into Spawn Cost units. If 0, uses AnchorUnit._spawnCost.")]
    public float costPerAnchorEquivalent = 0f;

    [Tooltip("Automatically writes formula-predicted power and value discrepancies into each ScriptableStats asset when finished.")]
    public bool autoUpdateScriptableStats = false;
    [Tooltip("When true, persist fitted objective models to the BalanceConfig asset. Leave OFF during experiments until the fits have been validated.")]
    public bool saveFittedModelsToBalanceConfig = false;

    [Header("4. Synthetic Model Training")]
    [Tooltip("Generate randomized multi-stat synthetic units to train the formula.")]
    public bool includeSyntheticTrials = true;
    [Min(12)] public int syntheticTrainingUnitCount = 60;
    [Tooltip("Seed used to generate reproducible synthetic stat combinations.")]
    public int syntheticRandomSeed = 1729;
    [Tooltip("Seed used for trial conditions. Every tested unit receives the same jitter schedule for fair comparison.")]
    public int trialJitterSeed = 271828;

    [Header("4A. Independent Validation")]
    [Tooltip("Approximately one in five synthetic profiles is reserved for testing and never used for fitting the objective models. Real units are also excluded from objective training.")]
    public bool useSyntheticHoldout = true;
    [Tooltip("Synthetic profile indices divisible by this stride are withheld. 5 means approximately 20 percent withheld.")]
    [Min(3)] public int syntheticHoldoutStride = 5;

    [Header("4B. Controlled Movement-Speed Sweep (separate run)")]
    [Tooltip("Number of fixed non-speed stat profiles; speed is varied alone within each profile. 1 = Anchor only, higher includes seeded synthetic baselines.")]
    [Range(1, 5)] public int speedSweepProfileCount = 3;
    [Min(2)] public int speedSweepSteps = 5;
    [Min(0.1f)] public float speedSweepMinimum = 1.5f;
    [Min(0.2f)] public float speedSweepMaximum = 5.5f;
    [Min(2f)] public float speedSweepGoalDistance = 16f;
    [Min(5f)] public float speedSweepTrialSeconds = 20f;
    [Tooltip("Also run the original progressive Anchor gauntlet for each speed variant; slower, but directly measures combat-constrained ground progress.")]
    public bool speedSweepIncludeContested = true;
    [Tooltip("Export speed-sweep results to Application.dataPath. No ScriptableStats or BalanceConfig modifications.")]
    public string speedSweepCsvFileName = "BalanceSpeedIsolation.csv";

    [Tooltip("How many times to test each character across jittered waves.")]

    [Range(1, 12)] public int repeatsPerUnit = 2;

    [Header("5. Progressive Wave Gauntlet & Inter-Wave Push")]
    [Tooltip("Seconds of uncontested marching after killing an Anchor before the next wave spawns.")]
    [Range(0.5f, 5.0f)] public float interWaveMarchSeconds = 2.5f;
    [Tooltip("Base distance (meters) ahead of the candidate where each new Anchor wave spawns.")]
    [Min(6f)] public float waveReinforcementDistanceMeters = 16f;
    [Tooltip("How much tougher each subsequent Anchor wave gets (e.g. 0.18 = +18% HP, Atk, and KBH per wave).")]
    [Range(0.05f, 0.40f)] public float waveEscalationPerWave = 0.18f;
    [Tooltip("Maximum random variation added to the distance of each Anchor wave.")]
    [Min(0f)] public float anchorSpawnDistanceJitterMeters = 4.0f;
    [Tooltip("Jitters the Anchor's HP, KBH, and KBD by +/- this fraction on each wave.")]
    [Range(0.05f, 0.45f)] public float anchorStatJitterFraction = 0.20f;
    [Tooltip("Maximum randomized delay before the initial Anchor appears.")]
    [Min(0f)] public float anchorSpawnDelayJitterSeconds = 0.30f;
    [Tooltip("Chance that a wave uses a longer approach distance.")]
    [Range(0f, 1f)] public float farSpawnTrialChance = 0.25f;
    [Tooltip("Additional separation used for far-approach waves, in world units.")]
    [Min(0f)] public float farSpawnExtraMeters = 20f;

    [Header("6. Battle Rules & Speed Optimization")]
    [Range(1f, 15f)] public float simulationTimeScale = 10f;
    [Tooltip("Maximum simulation seconds per trial.")]
    [Min(10f)] public float maxTrialDuration = 60f;
    [Tooltip("Maximum Anchor waves per trial.")]
    [Min(3)] public int maxAnchorsPerTrial = 20;
    [Tooltip("Extra space beyond the longest hostile action's actual forward detection reach when placing a wave.")]
    [Min(0f)] public float spawnDistanceMargin = 2.0f;
    [Tooltip("How much 10 meters of net forward ground claimed adds to the unit's effective power score (relative to 1 Anchor kill).")]
    [Range(0.05f, 1.0f)] public float territoryGroundWeightPer10Meters = 0.35f;
    [Tooltip("Run each matchup with the test unit on both sides and average the results.")]
    public bool testBothOrientations = false;

    [Header("6A. Objective-Specific Validation")]
    [Tooltip("Run a separate individual-unit stall test against a standardized Anchor attacking force.")]
    public bool runStallTrials = true;
    [Tooltip("Synthetic income gained per simulated game second during stall trials. No Money component is used.")]
    [Min(0f)] public float stallIncomePerSecond = 5f;
    [Tooltip("Maximum simulated seconds for each stall trial. If the attacker is eliminated or does not reach the goal, stall time is capped here and marked censored/blocked.")]
    [Min(5f)] public float stallTrialDurationSeconds = 60f;
    [Tooltip("Total Anchor attackers sent in the fixed stall stream, including the first. Old scene values are preserved; set 8 for a useful first test.")]
    [Min(1)] public int stallIncomingAnchorCount = 8;
    [Tooltip("Seconds of simulated game time between Anchor spawns. 0 sends all at once; positive values make a repeated stream.")]
    [Min(0f)] public float stallWaveIntervalSeconds = 5f;
    [Tooltip("Y offset between successive attackers, if desired. 0 keeps all waves on the same path.")]
    [Min(0f)] public float stallIncomingSpacing = 0f;
    [Tooltip("Tolerance in world units for considering the attacker to have reached the defender spawn X goal.")]
    [Min(0f)] public float stallGoalTolerance = 0.15f;

    [Header("6B. Reactive 1v1 Validation")]
    [Tooltip("Run real one-on-one battles and compare ExpectedOutcomeCalculator's predicted health margin with the signed remaining-health margin.")]
    public bool runReactiveOutcomeTrials = true;
    [Tooltip("Generate every unique pairing from the tested roster. Self-mirror matchups are excluded.")]
    public bool reactiveUseAllPairs = true;
    [Tooltip("Reactive combat validation uses authored roster assets so flagged cases can be replayed exactly. Retained for old scene serialization; synthetic profiles are not included.")]
    [HideInInspector] public bool reactiveIncludeSyntheticProfiles = false;
    [Tooltip("Adds same-unit mirror battles, which check simultaneous identical-CPU outcomes and combat side symmetry.")]
    public bool reactiveIncludeSelfMirrors = true;
    [Tooltip("Used only when reactiveUseAllPairs is false. Team A is the negative side; Team B is the positive side.")]
    public List<ReactivePairing> reactiveSelectedPairs = new List<ReactivePairing>();
    [Min(1)] public int reactiveTrialsPerPair = 3;
    [Tooltip("When enabled, all repeats of a matchup reuse the repeat-1 random seed so timing spread measures simulation repeatability under identical inputs.")]
    public bool reactiveRepeatSameSeedForDeterminism = false;
    [Min(1f)] public float reactiveTrialDurationSeconds = 60f;
    [Min(0.1f)] public float reactiveStartingSeparation = 16f;
    [Tooltip("Fraction of distinct pairings reserved for a locked reactive validation holdout. All repeats and orientations of a pairing stay in the same split.")]
    [Min(3)] public int reactiveHoldoutStride = 5;
    [Tooltip("Maximum absolute error in signed remaining-health margin, where each side's remaining HP is normalized by its initial HP.")]
    [Range(0f, 1f)] public float reactiveMarginTolerance = 0.05f;
    [Tooltip("Required fraction of valid held-out margin and duration trials within their respective tolerances.")]
    [Range(0f, 1f)] public float reactiveRequiredWithinToleranceRate = 0.90f;
    [Tooltip("Maximum relative error in predicted battle duration. The absolute tolerance applies near zero.")]
    [Range(0f, 1f)] public float reactiveDurationRelativeTolerance = 0.05f;
    [Min(0f)] public float reactiveDurationAbsoluteToleranceSeconds = 0.25f;
    [Tooltip("Time scale used for flagged-case replays so their timing and animation can be inspected more easily.")]
    [Range(1f, 2f)] public float reactiveReplayTimeScale = 1.5f;
    public string reactiveReplayManifestFileName = "ReactiveValidationReplayCases.json";

    [System.Serializable]
    public class ReactiveReplayCaseData
    {
        public string caseId;
        public string teamAAssetPath;
        public string teamBAssetPath;
        public int repeat;
        public int orientation;
        public bool isHeldOut;
        public bool holdoutUsedForDebugging;
        public float startingSeparation;
        public float trialTimeLimitSeconds;
        public float simulationTimeScale;
        public float fixedDeltaTime;
        public Vector3 teamAStartPosition;
        public Vector3 teamBStartPosition;
        public int randomSeed;
        public bool hasObservedOutcome;
        public float predictedHealthMargin;
        public float actualHealthMargin;
        public float predictedDurationSeconds;
        public float predictedFirstPostKnockbackHitDelaySeconds;
        public float observedFirstPostKnockbackHitDelaySeconds;
        public float predictedEngagementReentryDelaySeconds;
        public float observedEngagementReentryDelaySeconds;
        public int predictedHitCount;
        public int predictedKnockbackCount;
        public List<ExpectedOutcomeCalculator.DuelEventTrace> predictedEventTrace = new List<ExpectedOutcomeCalculator.DuelEventTrace>();
        public List<ExpectedOutcomeCalculator.DuelEventTrace> observedEventTrace = new List<ExpectedOutcomeCalculator.DuelEventTrace>();
        public float durationSeconds;
        public float teamAInitialHp;
        public float teamBInitialHp;
        public float teamARemainingHp;
        public float teamBRemainingHp;
        public int teamAHitsLanded;
        public int teamBHitsLanded;
        public string outcome;
        public string inspectionNotes;
    }

    sealed class PendingObservedHitSnapshot
    {
        public ExpectedOutcomeCalculator.DuelEventTrace trace;
        public Stats target;
    }

    [System.Serializable]
    class ReactiveReplayCaseCollection
    {
        public List<ReactiveReplayCaseData> cases = new List<ReactiveReplayCaseData>();
    }

    [System.Serializable]
    public class ReactivePairing
    {
        public ScriptableStats teamA;
        public ScriptableStats teamB;
        [HideInInspector] public bool isHeldOut;
        [HideInInspector] public int randomSeedOverride;
        [HideInInspector] public bool hasRandomSeedOverride;
        [HideInInspector] public bool hasFixedStartPositions;
        [HideInInspector] public Vector3 teamAStartPosition;
        [HideInInspector] public Vector3 teamBStartPosition;
    }

    [System.Serializable]
    public class ReactiveTrialResult
    {
        public string teamAName;
        public string teamBName;
        public ScriptableStats teamAAsset;
        public ScriptableStats teamBAsset;
        public string caseId;
        public int repeat;
        public int orientation;
        public float startingSeparation;
        public float trialTimeLimitSeconds;
        public float simulationTimeScale;
        public float fixedDeltaTime;
        public Vector3 teamAStartPosition;
        public Vector3 teamBStartPosition;
        public int randomSeed;
        public bool isReplay;
        public float predictedHealthMargin;
        public float actualHealthMargin;
        public float absolutePredictionError;
        public float durationPredictionErrorSeconds;
        public float predictedDurationSeconds;
        public float predictedFirstPostKnockbackHitDelaySeconds;
        public float observedFirstPostKnockbackHitDelaySeconds;
        public float predictedEngagementReentryDelaySeconds;
        public float observedEngagementReentryDelaySeconds;
        public int predictedHitCount;
        public int predictedKnockbackCount;
        public List<ExpectedOutcomeCalculator.DuelEventTrace> predictedEventTrace = new List<ExpectedOutcomeCalculator.DuelEventTrace>();
        public List<ExpectedOutcomeCalculator.DuelEventTrace> observedEventTrace = new List<ExpectedOutcomeCalculator.DuelEventTrace>();
        public float durationSeconds;
        public float secondsToFirstAttackState;
        public float teamASecondsToAttackState;
        public float teamBSecondsToAttackState;
        public float secondsFromFirstAttackToDamage;
        public float secondsFromFirstAttackToResolution;
        public float teamADeathSecondsFromFirstAttack;
        public float teamBDeathSecondsFromFirstAttack;
        public float teamAInitialHp;
        public float teamBInitialHp;
        public float teamARemainingHp;
        public float teamBRemainingHp;
        public int teamAHitsLanded;
        public int teamBHitsLanded;
        public string outcome;
        public bool validForAccuracy;
        public bool validForDuration;
        public bool isHeldOut;
        public bool holdoutUsedForDebugging;
        public bool marginWithinTolerance;
        public bool durationWithinTolerance;
        public bool predictedWinnerCorrect;
        public bool signOrWinnerMismatch;
        public bool falseSafePrediction;
        public string invalidReason;
        public int accuracyRank;
        public bool flaggedForInspection;
        public string inspectionNotes;
    }

    [HideInInspector] public float frontlineVelocityWeight = 0.25f;
    [HideInInspector] public float anchorHpJitterFraction = 0.20f;
    [HideInInspector] public float combatEngagementDistance = 0f;
    [HideInInspector] public float anchorStreamInterval = 0f;
    [HideInInspector] public float territoryScoreScaleMeters = 5f;

    [Header("7. Live Progress & Real-Time Timer (Read-Only)")]
    public bool isRunning = false;
    public string currentStatus = "Idle";
    public float realTimeElapsedSeconds = 0f;
    [Tooltip("The Anchor mirror's raw push score. Used to normalize scores so the Anchor is the 1.0x reference.")]
    public float anchorMirrorBaselineScore = 1f;
    [Tooltip("Held-out R-squared for real roster units compared with formula predictions.")]
    public float validationRSquared = 0f;
    public List<TrialResult> results = new List<TrialResult>();

    [Header("8. Solved Cobb-Douglas Elasticities (Exponents)")]
    [Tooltip("Legacy combined combat + ground model. Preserved for existing calculated-power consumers.")]
    public CobbDouglasElasticities elasticities;
    [Tooltip("Objective-specific individual-unit model trained on combat damage/survival results.")]
    public CobbDouglasElasticities combatElasticities;
    [Tooltip("Objective-specific individual-unit model trained on sustained forward-progress results.")]
    public CobbDouglasElasticities groundElasticities;
    [Tooltip("Objective-specific individual-unit model trained on 1 + additional defensive delay from a fixed Anchor stream. Income and unit cost are applied afterward.")]
    public CobbDouglasElasticities stallElasticities;
    [Tooltip("Independent real-roster fit quality for separate objective models, using synthetic-only objective fitting. These are diagnostics, not balance targets.")]
    public float combatValidationRSquared;
    public float groundValidationRSquared;
    public float stallValidationRSquared;
    [Tooltip("R² on withheld randomized synthetic profiles (not used for training). Negative values mean worse than predicting the holdout mean.")]
    public float combatSyntheticHoldoutRSquared;
    public float groundSyntheticHoldoutRSquared;
    public float stallSyntheticHoldoutRSquared;
    [Tooltip("R² comparing ExpectedOutcomeCalculator's signed health-margin predictions with actual signed remaining-health margins from valid 1v1 trials. Timed-out trials are excluded.")]
    public float reactiveHealthMarginRSquared = -999f;
    [Tooltip("Held-out reactive trial fraction whose health-margin error is within the configured tolerance.")]
    public float reactiveHeldOutMarginWithinToleranceRate = -1f;
    [Tooltip("Held-out reactive trial fraction whose duration error is within the configured tolerance.")]
    public float reactiveHeldOutDurationWithinToleranceRate = -1f;
    public int reactiveHeldOutValidMarginCount;
    public int reactiveHeldOutValidDurationCount;
    public float reactiveHeldOutMarginMae;
    public float reactiveHeldOutMarginRmse;
    public float reactiveHeldOutMarginP95;
    public float reactiveHeldOutMarginWorst;
    public float reactiveHeldOutWinnerAccuracyRate;
    public int reactiveHeldOutFalseSafeCount;
    public float reactiveHeldOutDurationMaeSeconds;
    public float reactiveHeldOutDurationP95Seconds;
    public int reactiveHeldOutUniqueMarginMatchups;
    public int reactiveHeldOutUniqueDurationMatchups;
    public float reactiveHeldOutMarginMatchupPassRate = -1f;
    public float reactiveHeldOutDurationMatchupPassRate = -1f;
    [Tooltip("Raw unconstrained log-regression movement coefficients; compare these to the actual model coefficient to detect clamping.")]
    public float combatRawMovementCoefficient;
    public float groundRawMovementCoefficient;
    public float stallRawMovementCoefficient;
    [Tooltip("Actual number of synthetic profiles used to train objective regressions.")]
    public int objectiveTrainingSampleCount;
    public int objectiveSyntheticHoldoutCount;
    public List<ReactiveTrialResult> reactiveTrialResults = new List<ReactiveTrialResult>();


    [Header("9. Configuration & Export")]
    public BalanceConfig balanceConfig;
    public string diagnosticCsvFileName = "BalanceSimulationDiagnostics.csv";

    List<GameObject> _activeSpawnedObjects = new List<GameObject>();
    System.Diagnostics.Stopwatch _realTimeStopwatch = new System.Diagnostics.Stopwatch();
    System.Random _syntheticRandom;
    System.Random _trialRandom;
    float _originalTimeScale = 1f;
    bool _hasOriginalTimeScale = false;
    // The no-defender traversal is deterministic for a given orientation and stream configuration.
    // Cache it once per suite instead of simulating it for every roster and synthetic candidate.
    readonly float[] _stallBaselineTimeByOrientation = { -1f, -1f };
    readonly bool[] _stallBaselineReachedByOrientation = new bool[2];

    [System.Serializable]
    public struct TrialResult
    {
        public string unitName;
        public string clanName;
        public bool isSynthetic;
        public bool objectiveTrainingProfile;
        public bool objectiveHoldoutProfile;
        public ScriptableStats statsAsset;

        public int spawnCost;
        public float rawHP;
        public float rawAtk;
        public float rawCycleSec;
        public float rawFreq;
        public float rawDPS;
        public float rawRange;
        public float rawMove;
        public float rawKBD;
        public float rawKBDPS;
        public float rawKBH;
        public int maxTargets;
        public float utilityPower;

        public float hpRatio;
        public float dpsRatio;
        public float rangeRatio;
        public float moveRatio;
        public float kbdRatio;
        public float kbhRatio;
        public float maxTargetsRatio;

        public float combatEffectivenessScore;
        public float groundEffectivenessScore;
        public float stallTimeToGoalSeconds;
        public float stallTimeEquivalentSeconds;
        public float stallBaselineTimeEquivalentSeconds;
        public bool stallGoalReached;
        public bool stallAttackersEliminated;
        public float stallGoalReachRate;
        public float stallAttackerEliminationRate;
        public float stallIncomeGenerated;
        public float stallNetValue;
        public float stallIncrementalNetValue;
        public float stallAdditionalDelaySeconds;
        public float stallBreakEvenIncomePerSecond;
        public bool stallBreakEvenIsUpperBound;
        public bool stallResultCensored;
        public bool passiveResultValid;
        public float stallPredictedAdditionalDelaySeconds;
        public float combatPredictedEffectiveness;
        public float groundPredictedEffectiveness;
        public float stallPredictedIncome;

        public float goalDistanceMeters;
        public float goalX;
        public float timeTo25PercentGoalSeconds;
        public float timeTo50PercentGoalSeconds;
        public float timeTo75PercentGoalSeconds;
        public float timeToGoalSeconds;

        public float anchorsKilledEquivalent;
        public float timeSurvived;
        public float normalizedLanePush;
        public float compositePowerScore;
        public float scaledCalculatedPower;
        public float formulaPredictedPower;

        public float averageTerritoryShiftMeters;
        public float fixedHorizonGroundProgressMeters;
        public float finalTerritoryShiftMeters;
        public float averageCandidateAdvanceMeters;
        public float averageOpponentAdvanceMeters;
        public float averageDamageDealt;
        public float averageDamageReceived;
        public float averageOpponentSurvivalSeconds;
        public float candidateDeathRate;
        public float opponentDeathRate;
    }

    struct TrialSample
    {
        public float averageTerritoryShiftMeters;
        public float fixedHorizonGroundProgressMeters;
        public float finalTerritoryShiftMeters;
        public float candidateAdvanceMeters;
        public float opponentAdvanceMeters;
        public float candidateSurvivalSeconds;
        public float opponentSurvivalSeconds;
        public float effectiveDamageDealt;
        public float damageReceived;
        public float remainingCandidateHpRatio;
        public int anchorsDefeatedCount;
        public bool candidateDied;
        public bool opponentDied;
        public float goalDistanceMeters;
        public float goalX;
        public float timeTo25PercentGoalSeconds;
        public float timeTo50PercentGoalSeconds;
        public float timeTo75PercentGoalSeconds;
        public float timeToGoalSeconds;
        public bool goalReached;
    }

    struct StallTrialSample
    {
        public float goalDistanceMeters;
        public float goalX;
        public float timeToGoalSeconds;
        public float timeEquivalentSeconds;
        public float baselineTimeEquivalentSeconds;
        public bool goalReached;
        public bool attackersEliminated;
        public bool resultCensored;
        public bool baselineReached;
    }

    [System.Serializable]
    public struct CobbDouglasElasticities
    {
        [Tooltip("Elasticity exponent for MaxHealth. 1.0 means +10% HP = +10% Power.")]
        public float e_Health;

        [Tooltip("Elasticity exponent for Effective Combat DPS.")]
        public float e_DPS;

        [Tooltip("Elasticity exponent for Horizontal Range.")]
        public float e_Range;

        [Tooltip("Elasticity exponent for Move Speed.")]
        public float e_MoveSpeed;

        [Tooltip("Elasticity exponent for KnockBack Power.")]
        public float e_KBD;

        [Tooltip("Elasticity exponent for KnockBack Max Health (Poise).")]
        public float e_KBH;

        [Tooltip("Elasticity exponent for effective maximum targets / AOE coverage.")]
        public float e_MaxTargets;

        [Tooltip("Overall scaling multiplier (1.0 when normalized to Anchor).")]

        public float scaleConstant;

        [Tooltip("Goodness of fit (0 to 1) on the training set.")]
        public float rSquared;
    }

    [ContextMenu("Auto-Grab References from Project")]
    public void AutoWireReferences()
    {
        if (alliedSpawner == null) alliedSpawner = SpawnObjects.PlayerInstance;
        if (enemySpawner == null) enemySpawner = SpawnObjects.EnemyInstance;

        if (all_clan_stats == null || all_clan_stats.Length == 0)
        {
#if UNITY_EDITOR
            string[] guids = AssetDatabase.FindAssets("t:ClanStats");
            List<ClanStats> clans = new List<ClanStats>();
            foreach (string guid in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                ClanStats c = AssetDatabase.LoadAssetAtPath<ClanStats>(path);
                if (c != null && !clans.Contains(c)) clans.Add(c);
            }
            all_clan_stats = clans.ToArray();
#endif
        }
        if (balanceConfig == null)
        {
#if UNITY_EDITOR
            string[] guids = AssetDatabase.FindAssets("t:BalanceConfig");
            if (guids.Length > 0)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[0]);
                balanceConfig = AssetDatabase.LoadAssetAtPath<BalanceConfig>(path);
            }
#endif
        }
    }

    public void StartSimulationSuite()
    {
        if (!Application.isPlaying)
        {
            Debug.LogWarning("[BalanceSim] Enter PLAY MODE first to run the simulation!");
            return;
        }
        if (isRunning) return;
        if (autoUpdateScriptableStats)
            Debug.LogWarning("[BalanceSim] Auto Update ScriptableStats is enabled. This run will overwrite calculated power/value discrepancy fields on real ScriptableStats and ClanStats assets.", this);
        StartCoroutine(RunSuiteCoroutine());
    }

    /// <summary>Runs only the real-combat reactive validation matrix, without fitting unit models.</summary>
    public void StartReactiveValidationSuite()
    {
        if (!Application.isPlaying) { Debug.LogWarning("[BalanceSim] Enter Play Mode to run reactive validation.", this); return; }
        if (isRunning) return;
        AutoWireReferences();
        if (alliedSpawner == null || enemySpawner == null)
        {
            currentStatus = "Reactive validation stopped: one or both spawners are not assigned.";
            Debug.LogError("[BalanceSim] " + currentStatus);
            return;
        }

        _originalTimeScale = Time.timeScale;
        _hasOriginalTimeScale = true;
        Time.timeScale = simulationTimeScale;
        _realTimeStopwatch.Restart();
        realTimeElapsedSeconds = 0f;
        reactiveTrialResults.Clear();
        isRunning = true;
        currentStatus = "Starting reactive 1v1 validation...";
        StartCoroutine(RunReactiveValidationOnlyCoroutine());
    }

    IEnumerator RunReactiveValidationOnlyCoroutine()
    {
        List<ScriptableStats> roster = GatherAllRosterUnits();
        List<ReactivePairing> pairings = BuildReactivePairings(roster);
        const int orientationCount = 1;
        int total = pairings.Count * Mathf.Max(1, reactiveTrialsPerPair) * orientationCount;
        int completed = 0;
        foreach (ReactivePairing pairing in pairings)
        {
            for (int repeat = 0; repeat < Mathf.Max(1, reactiveTrialsPerPair); repeat++)
            {
                for (int orientation = 0; orientation < orientationCount; orientation++)
                {
                    realTimeElapsedSeconds = (float)_realTimeStopwatch.Elapsed.TotalSeconds;
                    currentStatus = $"[{realTimeElapsedSeconds:F1}s] Reactive 1v1 [{completed + 1}/{total}] {pairing.teamA.name} vs {pairing.teamB.name}";
                    ReactiveTrialResult result = null;
                    yield return StartCoroutine(RunReactivePairTrial(pairing, repeat + 1, orientation, trial => result = trial));
                    if (result != null) reactiveTrialResults.Add(result);
                    completed++;
                }
            }
        }

        RankReactiveTrials();
        LogReactiveDurationRepeatability();
        reactiveHealthMarginRSquared = CalculateReactiveHealthMarginRSquared();
        CalculateReactiveHeldOutAccuracy();
        Time.timeScale = _originalTimeScale;
        _hasOriginalTimeScale = false;
        _realTimeStopwatch.Stop();
        realTimeElapsedSeconds = (float)_realTimeStopwatch.Elapsed.TotalSeconds;
        CleanupTrialObjects();
        bool marginPassed = reactiveHeldOutMarginMatchupPassRate >= reactiveRequiredWithinToleranceRate;
        bool durationPassed = reactiveHeldOutDurationMatchupPassRate >= reactiveRequiredWithinToleranceRate;
        currentStatus = $"Reactive validation {(marginPassed && durationPassed ? "PASS" : "NOT MET")}: margin={reactiveHeldOutMarginMatchupPassRate:P1} across {reactiveHeldOutUniqueMarginMatchups} matchups; duration={reactiveHeldOutDurationMatchupPassRate:P1} across {reactiveHeldOutUniqueDurationMatchups} matchups; R² diagnostic={reactiveHealthMarginRSquared:F3}.";
        isRunning = false;
        Debug.Log("[BalanceSim] " + currentStatus);
    }

    [ContextMenu("Run Controlled Movement-Speed Sweep (Play Mode)")]
    public void StartMovementSpeedSweep()
    {
        if (!Application.isPlaying) { Debug.LogWarning("[BalanceSim] Enter Play Mode for movement diagnostics.", this); return; }
        if (isRunning) { Debug.LogWarning("[BalanceSim] Stop the running suite first.", this); return; }
        AutoWireReferences();
        if (anchorUnit == null || alliedSpawner == null || enemySpawner == null)
        { Debug.LogError("[BalanceSim] Speed sweep requires Anchor and both spawners.", this); return; }
        if (Mathf.Abs(enemySpawner.transform.position.x - alliedSpawner.transform.position.x) < 0.01f || speedSweepMaximum <= speedSweepMinimum)
        { Debug.LogError("[BalanceSim] Speed sweep requires separate spawner X coordinates and max speed greater than min speed.", this); return; }
        StartCoroutine(RunMovementSpeedSweep());
    }

    public void StopSimulationSuite()
    {
        if (!isRunning) return;
        StopAllCoroutines();
        _realTimeStopwatch.Stop();
        CleanupTrialObjects();
        if (_hasOriginalTimeScale) Time.timeScale = _originalTimeScale;
        _hasOriginalTimeScale = false;
        isRunning = false;
        currentStatus = $"Stopped by user at {realTimeElapsedSeconds:F1}s real time.";
    }

    List<ScriptableStats> CreateRandomizedSyntheticTrainingUnits()
    {
        List<ScriptableStats> clones = new List<ScriptableStats>();
        if (anchorUnit == null) return clones;

        _syntheticRandom = new System.Random(syntheticRandomSeed);
        int count = Mathf.Max(12, syntheticTrainingUnitCount);

        for (int i = 0; i < count; i++)
        {
            ScriptableStats clone = Instantiate(anchorUnit);
            clone.name = $"Synthetic_{i + 1:000}";
            clone.selectableCombatActions = CloneCombatActions(anchorUnit.CombatActions);
            clone.legacyCombatActions = new List<CombatAction>();
            float hpMult       = RandomLogMultiplier(_syntheticRandom, 0.45f, 2.6f);
            float attackMult   = RandomLogMultiplier(_syntheticRandom, 0.50f, 3.0f);
            float cooldownMult = RandomLogMultiplier(_syntheticRandom, 0.65f, 2.5f);
            float rangeMult    = _syntheticRandom.NextDouble() < 0.45
                ? RandomLogMultiplier(_syntheticRandom, 0.90f, 1.40f)
                : RandomLogMultiplier(_syntheticRandom, 1.40f, 4.5f);
            float moveMult     = RandomLogMultiplier(_syntheticRandom, 0.55f, 2.4f);
            float kbDamageMult = _syntheticRandom.NextDouble() < 0.15
                ? 0f
                : RandomLogMultiplier(_syntheticRandom, 0.30f, 2.8f);
            float kbHealthMult = RandomLogMultiplier(_syntheticRandom, 0.45f, 3.0f);

            clone._MaxHealth          = Mathf.Max(10, Mathf.RoundToInt(anchorUnit._MaxHealth * hpMult));
            clone._AttackDamage       = Mathf.Max(3, Mathf.RoundToInt(anchorUnit._AttackDamage * attackMult));
            clone._ActionCooldown     = Mathf.Max(0.2f, anchorUnit._ActionCooldown * cooldownMult);
            clone._HorizontalRange    = Mathf.Max(0.5f, anchorUnit._HorizontalRange * rangeMult);
            clone._EngagementDetectionRange = anchorUnit._EngagementDetectionRange > 0f
                ? Mathf.Max(0f, anchorUnit._EngagementDetectionRange * rangeMult)
                : 0f;
            clone._MoveSpeed          = Mathf.Max(0.8f, anchorUnit._MoveSpeed * moveMult);
            clone._KnockBackDamage    = Mathf.Max(0f, anchorUnit._KnockBackDamage * kbDamageMult);
            clone._KnockBackMaxHealth = Mathf.Max(5f, anchorUnit._KnockBackMaxHealth * kbHealthMult);

            clones.Add(clone);
        }

        return clones;
    }

    static List<CombatAction> CloneCombatActions(List<CombatAction> source)
    {
        var clones = new List<CombatAction>();
        if (source == null) return clones;
        foreach (CombatAction a in source)
        {
            if (a == null) { clones.Add(null); continue; }
            clones.Add(a.Clone());
        }
        return clones;
    }

    static int GetModelTargetCount(int maxTargets)
    {
        if (maxTargets == int.MaxValue) return 100;
        return Mathf.Clamp(maxTargets, 0, 100);
    }

    float RandomLogMultiplier(System.Random random, float min, float max)
    {
        if (random == null) return Mathf.Sqrt(min * max);
        float t = (float)random.NextDouble();
        return Mathf.Exp(Mathf.Lerp(Mathf.Log(min), Mathf.Log(max), t));
    }

    float RandomRange(float min, float max)
    {
        if (max <= min) return min;
        if (_trialRandom == null) return UnityEngine.Random.Range(min, max);
        return min + (float)_trialRandom.NextDouble() * (max - min);
    }

    /// <summary>
    /// Uses (2 + combinedKbdRatio) / 3 so that 0-KBD units evaluate to 0.67 instead of 0.50,
    /// eliminating the -50% under-prediction on 0-KBD units!
    /// </summary>
    public static float ComputeBufferedKbdRatio(float unitKBD, float unitKBDPS, float anchorKBD, float anchorKBDPS)
    {
        float perHitRatio = unitKBD / Mathf.Max(anchorKBD, 0.1f);
        float rateRatio   = unitKBDPS / Mathf.Max(anchorKBDPS, 0.1f);
        float combinedKbdRatio = (perHitRatio * 0.65f) + (rateRatio * 0.35f);
        return Mathf.Max((2f + combinedKbdRatio) / 3f, 0.40f);
    }

    IEnumerator RunSuiteCoroutine()
    {
        isRunning = true;
        results.Clear();
        _stallBaselineTimeByOrientation[0] = _stallBaselineTimeByOrientation[1] = -1f;
        _stallBaselineReachedByOrientation[0] = _stallBaselineReachedByOrientation[1] = false;
        AutoWireReferences();

        if (anchorUnit == null || alliedSpawner == null || enemySpawner == null)
        {
            Debug.LogError("[BalanceSim] Missing AnchorUnit, AlliedSpawner, or EnemySpawner!");
            isRunning = false;
            yield break;
        }
        if (runStallTrials && stallWaveIntervalSeconds * (Mathf.Max(1, stallIncomingAnchorCount) - 1) >= stallTrialDurationSeconds)
        {
            Debug.LogError("[BalanceSim] Stall wave schedule extends past the trial horizon. Reduce wave count/interval or increase trial duration.", this);
            isRunning = false;
            yield break;
        }
        if (runStallTrials && Mathf.Abs(alliedSpawner.transform.position.x - enemySpawner.transform.position.x) < 0.1f)
        {
            Debug.LogError("[BalanceSim] Stall trials require Allied and Enemy spawners to have different X positions so the goal distance is defined.");
            isRunning = false;
            yield break;
        }

        _realTimeStopwatch.Restart();
        realTimeElapsedSeconds = 0f;
        _originalTimeScale = Time.timeScale;
        _hasOriginalTimeScale = true;

        List<ScriptableStats> testPool = new List<ScriptableStats> { anchorUnit };
        foreach (ScriptableStats unit in GatherAllRosterUnits())
            if (unit != null && !testPool.Contains(unit)) testPool.Add(unit);

        List<ScriptableStats> tempClonesToDestroy = new List<ScriptableStats>();
        if (includeSyntheticTrials)
        {
            tempClonesToDestroy = CreateRandomizedSyntheticTrainingUnits();
            testPool.AddRange(tempClonesToDestroy);
        }

        Time.timeScale = simulationTimeScale;
        float anchorCostScale = GetEffectiveAnchorCostScale();

        PowerMath.UnitProfile anchorProfile = PowerMath.GetProfile(anchorUnit);
        float anchorCycle = GetEffectiveCombatCycleSeconds(anchorUnit);
        float anchorFreq = 1f / Mathf.Max(anchorCycle, 0.05f);
        float anchorDPS = Mathf.Max(anchorProfile.Atk * anchorFreq, 0.01f);
        float anchorRange = Mathf.Max(GetTrueStoppingRange(anchorUnit), 0.1f);
        float anchorMove = Mathf.Max(anchorProfile.Move, 0.1f);
        float anchorKBD = Mathf.Max(anchorProfile.KBD, 0.1f);
        float anchorKBDPS = Mathf.Max(anchorProfile.KBD * anchorFreq, 0.01f);
        float anchorKBH = Mathf.Max(anchorProfile.KBH, 0.1f);
        float anchorHP = Mathf.Max(anchorProfile.HP, 0.1f);
        float anchorTargets = Mathf.Max(1f, GetModelTargetCount(anchorProfile.MaxTargets));
        int holdoutStride = Mathf.Max(3, syntheticHoldoutStride);
        objectiveTrainingSampleCount = 0;
        objectiveSyntheticHoldoutCount = 0;
        foreach (ScriptableStats unit in tempClonesToDestroy)
        {
            int index = tempClonesToDestroy.IndexOf(unit);
            if (useSyntheticHoldout && index % holdoutStride == 0) objectiveSyntheticHoldoutCount++;
            else objectiveTrainingSampleCount++;
        }
        if (!includeSyntheticTrials || objectiveTrainingSampleCount < 8)
            Debug.LogWarning("[BalanceSim] Fewer than 8 objective TRAINING synthetic profiles. Increase synthetic count to 40-60+ for more stable estimates.", this);

        anchorMirrorBaselineScore = 1f;
        int orientationCount = testBothOrientations ? 2 : 1;
        int baseRepeats = Mathf.Max(1, repeatsPerUnit);

        for (int i = 0; i < testPool.Count; i++)
        {
            ScriptableStats candidate = testPool[i];
            _trialRandom = new System.Random(trialJitterSeed);
            List<TrialSample> samples = new List<TrialSample>();
            List<StallTrialSample> stallSamples = new List<StallTrialSample>();

            int repeatsForThisUnit = (i == 0 && candidate == anchorUnit) ? Mathf.Max(3, baseRepeats) : baseRepeats;

            for (int repeat = 0; repeat < repeatsForThisUnit; repeat++)
            {
                for (int orientation = 0; orientation < orientationCount; orientation++)
                {
                    realTimeElapsedSeconds = (float)_realTimeStopwatch.Elapsed.TotalSeconds;
                    currentStatus = $"[{realTimeElapsedSeconds:F1}s] Testing [{i + 1}/{testPool.Count}] {candidate.name} (Run {repeat + 1}/{repeatsForThisUnit})";

                    TrialSample sample = default;
                    yield return StartCoroutine(RunSingleTrial(candidate, orientation == 1, result => sample = result));
                    samples.Add(sample);
                    if (runStallTrials)
                    {
                        StallTrialSample stallSample = default;
                        yield return StartCoroutine(RunSingleStallTrial(candidate, orientation == 1, result => stallSample = result));
                        stallSamples.Add(stallSample);
                    }
                }
            }

            float avgTerritory = AverageSamples(samples, x => x.averageTerritoryShiftMeters);
            float avgFixedHorizonGroundProgress = AverageSamples(samples, x => x.fixedHorizonGroundProgressMeters);
            float avgFinalTerritory = AverageSamples(samples, x => x.finalTerritoryShiftMeters);
            float avgCandidateAdvance = AverageSamples(samples, x => x.candidateAdvanceMeters);
            float avgOpponentAdvance = AverageSamples(samples, x => x.opponentAdvanceMeters);
            float avgSurvival = AverageSamples(samples, x => x.candidateSurvivalSeconds);
            float avgOpponentSurvival = AverageSamples(samples, x => x.opponentSurvivalSeconds);
            float avgDamageDealt = AverageSamples(samples, x => x.effectiveDamageDealt);
            float avgDamageReceived = AverageSamples(samples, x => x.damageReceived);
            float avgRemainingHpRatio = AverageSamples(samples, x => x.remainingCandidateHpRatio);
            float candidateDeathRate = samples.Count == 0 ? 0f : CountSamples(samples, x => x.candidateDied) / (float)samples.Count;
            float opponentDeathRate = samples.Count == 0 ? 0f : CountSamples(samples, x => x.opponentDied) / (float)samples.Count;

            bool isTempClone = tempClonesToDestroy.Contains(candidate);
            if (!isTempClone && avgDamageDealt <= 0.01f)
            {
                Debug.LogWarning($"[BalanceSim] WARNING: Real unit '{candidate.name}' dealt 0.00 damage during its trial! Check its CombatActions / Projectile prefab / Range settings.");
            }

            PowerMath.UnitProfile profile = PowerMath.GetProfile(candidate);
            float effCycleSec = GetEffectiveCombatCycleSeconds(candidate);
            float freq = 1f / Mathf.Max(effCycleSec, 0.05f);
            float dps = profile.Atk * freq;
            float range = GetTrueStoppingRange(candidate);
            float kbdps = profile.KBD * freq;
            float utilityBonus = PowerMath.GetUtilityPower(candidate);
            float maxTargetsRatio = GetModelTargetCount(profile.MaxTargets) / anchorTargets;
            float enduranceBonus = 1f + (Mathf.Clamp01(avgRemainingHpRatio) * 0.50f);
            float combatAnchorEquivalents = (avgDamageDealt / anchorHP) * enduranceBonus;
            float groundClaimedBonus = Mathf.Max(0f, avgCandidateAdvance) * (territoryGroundWeightPer10Meters / 10f);

            float rawPushPowerScore = Mathf.Max(0.05f, combatAnchorEquivalents + groundClaimedBonus);
            float combatEffectivenessScore = Mathf.Max(0.05f, combatAnchorEquivalents);
            // Objective score: positive forward progress integrated over the fixed configured trial horizon.
            // Dead units contribute zero afterward. This avoids rewarding short-lived units for short trials.
            float groundEffectivenessScore = Mathf.Max(0f, avgFixedHorizonGroundProgress);
            float stallTimeEquivalent = stallSamples.Count > 0 ? AverageStallSamples(stallSamples, x => x.timeEquivalentSeconds) : 0f;
            float stallBaselineTimeEquivalent = stallSamples.Count > 0 ? AverageStallSamples(stallSamples, x => x.baselineTimeEquivalentSeconds) : 0f;
            float stallTimeToGoal = stallSamples.Count > 0 ? AverageReachedStallTime(stallSamples) : -1f;
            float stallGoalDistance = stallSamples.Count > 0 ? AverageStallSamples(stallSamples, x => x.goalDistanceMeters) : 0f;
            float stallGoalX = stallSamples.Count > 0 ? AverageStallSamples(stallSamples, x => x.goalX) : 0f;
            bool stallGoalReached = stallSamples.Count > 0 && CountStallSamples(stallSamples, x => x.goalReached) > 0;
            bool stallAttackersEliminated = stallSamples.Count > 0 && CountStallSamples(stallSamples, x => x.attackersEliminated) > 0;
            float stallGoalReachRate = stallSamples.Count > 0 ? CountStallSamples(stallSamples, x => x.goalReached) / (float)stallSamples.Count : 0f;
            float stallAttackerEliminationRate = stallSamples.Count > 0 ? CountStallSamples(stallSamples, x => x.attackersEliminated) / (float)stallSamples.Count : 0f;
            float stallIncomeGenerated = stallTimeEquivalent * stallIncomePerSecond;
            float stallNetValue = runStallTrials ? stallIncomeGenerated - candidate._spawnCost : 0f;
            float stallAdditionalDelay = runStallTrials ? stallTimeEquivalent - stallBaselineTimeEquivalent : 0f;
            float stallIncrementalNetValue = runStallTrials ? stallAdditionalDelay * stallIncomePerSecond - candidate._spawnCost : 0f;
            // Break-even G = cost/delay. -1 = no finite nonnegative income rate makes this investment worthwhile.
            // If the defended trial never breached the goal, its reported delay is only a lower bound,
            // so its calculated break-even income rate is an upper bound.
            float stallBreakEven = !runStallTrials ? -1f :
                stallAdditionalDelay > 0.0001f ? candidate._spawnCost / stallAdditionalDelay : -1f;
            bool stallCensored = stallSamples.Count > 0 && CountStallSamples(stallSamples, x => x.resultCensored) > 0;
            bool baselineCensored = stallSamples.Count > 0 && CountStallSamples(stallSamples, x => !x.baselineReached) > 0;
            bool passiveResultValid = stallSamples.Count > 0 && !stallCensored && !baselineCensored;
            bool stallBreakEvenUpperBound = stallCensored && !baselineCensored && stallAdditionalDelay > 0.0001f;

            if (i == 0 && candidate == anchorUnit)
                anchorMirrorBaselineScore = Mathf.Max(rawPushPowerScore, 0.05f);

            float normalizedPowerRatio = rawPushPowerScore / anchorMirrorBaselineScore;
            float bufferedKbdRatio = ComputeBufferedKbdRatio(profile.KBD, kbdps, anchorKBD, anchorKBDPS);

            results.Add(new TrialResult
            {
                unitName = candidate.name,
                clanName = isTempClone ? "SyntheticTraining" : FindClanNameForUnit(candidate),
                isSynthetic = isTempClone,
                objectiveTrainingProfile = isTempClone && (!useSyntheticHoldout || tempClonesToDestroy.IndexOf(candidate) % holdoutStride != 0),
                objectiveHoldoutProfile = isTempClone && useSyntheticHoldout && tempClonesToDestroy.IndexOf(candidate) % holdoutStride == 0,
                statsAsset = isTempClone ? null : candidate,
                spawnCost = candidate._spawnCost,
                rawHP = profile.HP,
                rawAtk = profile.Atk,
                rawCycleSec = effCycleSec,
                rawFreq = freq,
                rawDPS = dps,
                rawRange = range,
                rawMove = profile.Move,
                rawKBD = profile.KBD,
                rawKBDPS = kbdps,
                rawKBH = profile.KBH,
                maxTargets = profile.MaxTargets,
                utilityPower = utilityBonus,
                hpRatio = profile.HP / anchorHP,
                dpsRatio = dps / anchorDPS,
                rangeRatio = range / anchorRange,
                moveRatio = profile.Move / anchorMove,
                kbdRatio = bufferedKbdRatio,
                kbhRatio = profile.KBH / anchorKBH,
                maxTargetsRatio = maxTargetsRatio,
                combatEffectivenessScore = combatEffectivenessScore,
                groundEffectivenessScore = groundEffectivenessScore,
                stallTimeToGoalSeconds = stallTimeToGoal,
                stallTimeEquivalentSeconds = stallTimeEquivalent,
                stallBaselineTimeEquivalentSeconds = stallBaselineTimeEquivalent,
                stallGoalReached = stallGoalReached,
                stallAttackersEliminated = stallAttackersEliminated,
                stallGoalReachRate = stallGoalReachRate,
                stallAttackerEliminationRate = stallAttackerEliminationRate,
                stallIncomeGenerated = stallIncomeGenerated,
                stallNetValue = stallNetValue,
                stallIncrementalNetValue = stallIncrementalNetValue,
                stallAdditionalDelaySeconds = stallAdditionalDelay,
                stallBreakEvenIncomePerSecond = stallBreakEven,
                stallBreakEvenIsUpperBound = stallBreakEvenUpperBound,
                stallResultCensored = stallCensored,
                passiveResultValid = passiveResultValid,
                goalDistanceMeters = runStallTrials ? stallGoalDistance : AverageSamples(samples, x => x.goalDistanceMeters),
                goalX = runStallTrials ? stallGoalX : AverageSamples(samples, x => x.goalX),
                timeTo25PercentGoalSeconds = AverageReachedTime(samples, x => x.timeTo25PercentGoalSeconds),
                timeTo50PercentGoalSeconds = AverageReachedTime(samples, x => x.timeTo50PercentGoalSeconds),
                timeTo75PercentGoalSeconds = AverageReachedTime(samples, x => x.timeTo75PercentGoalSeconds),
                timeToGoalSeconds = AverageReachedTime(samples, x => x.timeToGoalSeconds),
                anchorsKilledEquivalent = combatAnchorEquivalents,
                timeSurvived = avgSurvival,
                normalizedLanePush = avgFinalTerritory,
                compositePowerScore = normalizedPowerRatio,
                scaledCalculatedPower = (normalizedPowerRatio * anchorCostScale) + utilityBonus,
                formulaPredictedPower = 0f,
                averageTerritoryShiftMeters = avgTerritory,
                fixedHorizonGroundProgressMeters = avgFixedHorizonGroundProgress,
                finalTerritoryShiftMeters = avgFinalTerritory,
                averageCandidateAdvanceMeters = avgCandidateAdvance,
                averageOpponentAdvanceMeters = avgOpponentAdvance,
                averageDamageDealt = avgDamageDealt,
                averageDamageReceived = avgDamageReceived,
                averageOpponentSurvivalSeconds = avgOpponentSurvival,
                candidateDeathRate = candidateDeathRate,
                opponentDeathRate = opponentDeathRate
            });
        }

        if (runReactiveOutcomeTrials)
        {
            List<ScriptableStats> reactiveRoster = GatherAllRosterUnits();
            List<ReactivePairing> pairings = BuildReactivePairings(reactiveRoster);
            reactiveTrialResults.Clear();
            const int reactiveOrientationCount = 1;
            int reactiveTotal = pairings.Count * Mathf.Max(1, reactiveTrialsPerPair) * reactiveOrientationCount;
            int reactiveCompleted = 0;
            foreach (ReactivePairing pairing in pairings)
            {
                for (int repeat = 0; repeat < Mathf.Max(1, reactiveTrialsPerPair); repeat++)
                {
                    for (int orientation = 0; orientation < reactiveOrientationCount; orientation++)
                    {
                        realTimeElapsedSeconds = (float)_realTimeStopwatch.Elapsed.TotalSeconds;
                        currentStatus = $"[{realTimeElapsedSeconds:F1}s] Reactive 1v1 [{reactiveCompleted + 1}/{reactiveTotal}] {pairing.teamA.name} vs {pairing.teamB.name}";
                        ReactiveTrialResult reactiveResult = null;
                        yield return StartCoroutine(RunReactivePairTrial(pairing, repeat + 1, orientation, result => reactiveResult = result));
                        if (reactiveResult != null) reactiveTrialResults.Add(reactiveResult);
                        reactiveCompleted++;
                    }
                }
            }
            RankReactiveTrials();
            LogReactiveDurationRepeatability();
            reactiveHealthMarginRSquared = CalculateReactiveHealthMarginRSquared();
            CalculateReactiveHeldOutAccuracy();
        }
        else
        {
            reactiveTrialResults.Clear();
            reactiveHealthMarginRSquared = -999f;
            reactiveHeldOutMarginWithinToleranceRate = -1f;
            reactiveHeldOutDurationWithinToleranceRate = -1f;
            reactiveHeldOutValidMarginCount = 0;
            reactiveHeldOutValidDurationCount = 0;
            reactiveHeldOutWinnerAccuracyRate = -1f;
            reactiveHeldOutUniqueMarginMatchups = 0;
            reactiveHeldOutUniqueDurationMatchups = 0;
            reactiveHeldOutMarginMatchupPassRate = -1f;
            reactiveHeldOutDurationMatchupPassRate = -1f;
        }

        Time.timeScale = _originalTimeScale;
        _hasOriginalTimeScale = false;
        _realTimeStopwatch.Stop();
        realTimeElapsedSeconds = (float)_realTimeStopwatch.Elapsed.TotalSeconds;
        CleanupTrialObjects();
        foreach (ScriptableStats clone in tempClonesToDestroy) if (clone != null) Destroy(clone);

        SolveCobbDouglasRegression();
        combatElasticities = FitObjectiveElasticities(r => r.combatEffectivenessScore, "combat", out combatRawMovementCoefficient);
        groundElasticities = FitObjectiveElasticities(r => 1f + r.groundEffectivenessScore, "ground forward progress (shifted)", out groundRawMovementCoefficient);
        // Learn extra delay independently of income rate and spawn cost. Preserve negative net values
        // in the CSV, but the positive Cobb-Douglas response models 1 + nonnegative extra seconds.
        stallElasticities = runStallTrials
            ? FitObjectiveElasticities(r => 1f + Mathf.Max(0f, r.stallAdditionalDelaySeconds), "passive extra delay (shifted)", out stallRawMovementCoefficient, r => r.passiveResultValid)
            : default;
        combatValidationRSquared = CalculateObjectiveValidationRSquared(r => r.combatEffectivenessScore, combatElasticities, false);
        groundValidationRSquared = CalculateObjectiveValidationRSquared(r => 1f + r.groundEffectivenessScore, groundElasticities, false);
        stallValidationRSquared = runStallTrials
            ? CalculateObjectiveValidationRSquared(r => 1f + Mathf.Max(0f, r.stallAdditionalDelaySeconds), stallElasticities, false, r => r.passiveResultValid)
            : 0f;
        combatSyntheticHoldoutRSquared = CalculateObjectiveValidationRSquared(r => r.combatEffectivenessScore, combatElasticities, true);
        groundSyntheticHoldoutRSquared = CalculateObjectiveValidationRSquared(r => 1f + r.groundEffectivenessScore, groundElasticities, true);
        stallSyntheticHoldoutRSquared = runStallTrials
            ? CalculateObjectiveValidationRSquared(r => 1f + Mathf.Max(0f, r.stallAdditionalDelaySeconds), stallElasticities, true, r => r.passiveResultValid)
            : 0f;
#if UNITY_EDITOR
        if (balanceConfig != null && (saveFittedModelsToBalanceConfig || autoUpdateScriptableStats))
        {
            balanceConfig.combatElasticities = combatElasticities;
            balanceConfig.groundElasticities = groundElasticities;
            balanceConfig.stallElasticities = stallElasticities;
            balanceConfig.stallIncomePerSecond = stallIncomePerSecond;
            EditorUtility.SetDirty(balanceConfig);
            AssetDatabase.SaveAssets();
        }
#endif

        for (int i = 0; i < results.Count; i++)
        {
            TrialResult r = results[i];
            float predRatio = elasticities.scaleConstant
                * Mathf.Pow(Mathf.Max(r.hpRatio, 0.05f), elasticities.e_Health)
                * Mathf.Pow(Mathf.Max(r.dpsRatio, 0.05f), elasticities.e_DPS)
                * Mathf.Pow(Mathf.Max(r.rangeRatio, 0.05f), elasticities.e_Range)
                * Mathf.Pow(Mathf.Max(r.moveRatio, 0.05f), elasticities.e_MoveSpeed)
                * Mathf.Pow(Mathf.Max(r.kbdRatio, 0.25f), elasticities.e_KBD)
                * Mathf.Pow(Mathf.Max(r.kbhRatio, 0.05f), elasticities.e_KBH); // No 1v1 AOE coefficient.
            r.formulaPredictedPower = (predRatio * anchorCostScale) + r.utilityPower;
            r.combatPredictedEffectiveness = PredictObjective(combatElasticities, r);
            r.groundPredictedEffectiveness = Mathf.Max(0f, PredictObjective(groundElasticities, r) - 1f);
            r.stallPredictedAdditionalDelaySeconds = runStallTrials ? Mathf.Max(0f, PredictObjective(stallElasticities, r) - 1f) : 0f;
            r.stallPredictedIncome = runStallTrials
                ? (r.stallBaselineTimeEquivalentSeconds + r.stallPredictedAdditionalDelaySeconds) * stallIncomePerSecond
                : 0f;
            results[i] = r;
        }

        CalculateHeldOutValidationRSquared();
        if (autoUpdateScriptableStats) UpdateAllScriptableStatsAndClans();
        bool reactiveMarginGatePassed = reactiveHeldOutMarginMatchupPassRate >= reactiveRequiredWithinToleranceRate;
        bool reactiveDurationGatePassed = reactiveHeldOutDurationMatchupPassRate >= reactiveRequiredWithinToleranceRate;
        string reactiveGateStatus = reactiveMarginGatePassed && reactiveDurationGatePassed ? "PASS" : "NOT MET";
        currentStatus = $"Done in {realTimeElapsedSeconds:F1}s. Reactive held-out matchup gate {reactiveGateStatus}: margin={reactiveHeldOutMarginMatchupPassRate:P1} ({reactiveHeldOutUniqueMarginMatchups} matchups), duration={reactiveHeldOutDurationMatchupPassRate:P1} ({reactiveHeldOutUniqueDurationMatchups} matchups); trial-level rates: margin={reactiveHeldOutMarginWithinToleranceRate:P1}, duration={reactiveHeldOutDurationWithinToleranceRate:P1}; R² diagnostic={reactiveHealthMarginRSquared:F3}. Proactive R²={groundValidationRSquared:F3}; Passive R²={stallValidationRSquared:F3}.";
        Debug.Log($"<b>[BalanceSim] {currentStatus}</b>");
        isRunning = false;
    }

    List<ReactivePairing> BuildReactivePairings(List<ScriptableStats> roster)
    {
        List<ReactivePairing> pairings = new List<ReactivePairing>();
        if (reactiveUseAllPairs)
        {
            for (int i = 0; i < roster.Count; i++)
            {
                if (roster[i] == null) continue;
                if (reactiveIncludeSelfMirrors)
                    pairings.Add(new ReactivePairing { teamA = roster[i], teamB = roster[i] });
                for (int j = i + 1; j < roster.Count; j++)
                {
                    if (roster[j] == null || roster[i] == roster[j]) continue;
                    pairings.Add(new ReactivePairing { teamA = roster[i], teamB = roster[j] });
                }
            }
        }
        else if (reactiveSelectedPairs != null)
        {
            foreach (ReactivePairing pairing in reactiveSelectedPairs)
                if (pairing != null && pairing.teamA != null && pairing.teamB != null &&
                    (pairing.teamA != pairing.teamB || reactiveIncludeSelfMirrors))
                    pairings.Add(pairing);
        }
        int holdoutStride = Mathf.Max(3, reactiveHoldoutStride);
        for (int i = 0; i < pairings.Count; i++)
            pairings[i].isHeldOut = IsReactivePairHeldOut(pairings[i], holdoutStride);
        if (pairings.Count > 0)
        {
            bool hasHoldout = false;
            bool hasDevelopment = false;
            foreach (ReactivePairing pairing in pairings)
            {
                hasHoldout |= pairing.isHeldOut;
                hasDevelopment |= !pairing.isHeldOut;
            }
            if (!hasHoldout) pairings[pairings.Count - 1].isHeldOut = true;
            else if (!hasDevelopment && pairings.Count > 1) pairings[pairings.Count - 1].isHeldOut = false;
        }
        return pairings;
    }

    static bool IsReactivePairHeldOut(ReactivePairing pairing, int stride)
    {
        string a = GetAssetPathForCsv(pairing.teamA);
        string b = GetAssetPathForCsv(pairing.teamB);
        if (string.CompareOrdinal(a, b) > 0) { string swap = a; a = b; b = swap; }
        unchecked
        {
            uint hash = 2166136261;
            string key = a + "|" + b;
            for (int i = 0; i < key.Length; i++) hash = (hash ^ key[i]) * 16777619;
            return hash % (uint)Mathf.Max(3, stride) == 0;
        }
    }

    IEnumerator RunReactivePairTrial(ReactivePairing pairing, int repeat, int orientation, System.Action<ReactiveTrialResult> onComplete)
    {
        CleanupTrialObjects();
        yield return new WaitForFixedUpdate();

        bool teamAOnLeft = orientation == 0;
        SpawnObjects teamASpawner = teamAOnLeft ? alliedSpawner : enemySpawner;
        SpawnObjects teamBSpawner = teamAOnLeft ? enemySpawner : alliedSpawner;
        float centerX = (alliedSpawner.transform.position.x + enemySpawner.transform.position.x) * 0.5f;
        float halfSeparation = Mathf.Max(0.1f, reactiveStartingSeparation) * 0.5f;
        float teamAX = centerX + (teamAOnLeft ? -halfSeparation : halfSeparation);
        float teamBX = centerX + (teamAOnLeft ? halfSeparation : -halfSeparation);

        ReactiveTrialResult result = new ReactiveTrialResult
        {
            teamAName = pairing.teamA.name,
            teamBName = pairing.teamB.name,
            teamAAsset = pairing.teamA,
            teamBAsset = pairing.teamB,
            caseId = BuildReactiveCaseId(pairing.teamA, pairing.teamB, repeat, orientation),
            repeat = repeat,
            orientation = orientation,
            startingSeparation = reactiveStartingSeparation,
            trialTimeLimitSeconds = reactiveTrialDurationSeconds,
            simulationTimeScale = Time.timeScale,
            fixedDeltaTime = Time.fixedDeltaTime,
            isHeldOut = pairing.isHeldOut,
            outcome = "Invalid"
        };
        int seedRepeat = reactiveRepeatSameSeedForDeterminism ? 1 : repeat;
        result.randomSeed = pairing.hasRandomSeedOverride
            ? pairing.randomSeedOverride : CalculateReactiveRandomSeed(pairing, seedRepeat, orientation);
        UnityEngine.Random.State previousRandomState = UnityEngine.Random.state;
        UnityEngine.Random.InitState(result.randomSeed);

        GameObject teamAGO = teamASpawner.SpawnCPU(pairing.teamA);
        GameObject teamBGO = teamBSpawner.SpawnCPU(pairing.teamB);
        if (teamAGO == null || teamBGO == null)
        {
            if (teamAGO != null) _activeSpawnedObjects.Add(teamAGO);
            if (teamBGO != null) _activeSpawnedObjects.Add(teamBGO);
            CleanupTrialObjects();
            UnityEngine.Random.state = previousRandomState;
            result.invalidReason = "Spawn failed";
            onComplete?.Invoke(result);
            yield break;
        }

        _activeSpawnedObjects.Add(teamAGO);
        _activeSpawnedObjects.Add(teamBGO);
        teamAGO.transform.position = new Vector3(teamAX, teamASpawner.transform.position.y, teamASpawner.transform.position.z);
        teamBGO.transform.position = new Vector3(teamBX, teamBSpawner.transform.position.y, teamBSpawner.transform.position.z);
        if (pairing.hasFixedStartPositions)
        {
            teamAGO.transform.position = pairing.teamAStartPosition;
            teamBGO.transform.position = pairing.teamBStartPosition;
        }
        result.teamAStartPosition = teamAGO.transform.position;
        result.teamBStartPosition = teamBGO.transform.position;
        Physics2D.SyncTransforms();
        Stats teamAStats = teamAGO.GetComponent<Stats>();
        Stats teamBStats = teamBGO.GetComponent<Stats>();
        if (teamAStats == null || teamBStats == null)
        {
            CleanupTrialObjects();
            UnityEngine.Random.state = previousRandomState;
            result.invalidReason = "Spawned character has no Stats component";
            onComplete?.Invoke(result);
            yield break;
        }

        result.teamAInitialHp = Mathf.Max(0f, teamAStats._CurrentHealth);
        result.teamBInitialHp = Mathf.Max(0f, teamBStats._CurrentHealth);
        var aiProfiles = new List<ExpectedOutcomeCalculator.CombatProfile>
        {
            ExpectedOutcomeCalculator.BuildCandidateProfile(pairing.teamA, startingX: teamAGO.transform.position.x)
        };
        var playerProfiles = new List<ExpectedOutcomeCalculator.CombatProfile>
        {
            ExpectedOutcomeCalculator.BuildCandidateProfile(pairing.teamB, startingX: teamBGO.transform.position.x)
        };
        ExpectedOutcomeCalculator.DetailedForecast forecast = ExpectedOutcomeCalculator.EvaluatePositionedDuelDetailed(
            aiProfiles[0], playerProfiles[0], timeLimitSeconds: reactiveTrialDurationSeconds);
        result.predictedHealthMargin = forecast.signedHealthMargin;
        result.predictedDurationSeconds = forecast.predictedBattleDurationSeconds;
        result.predictedFirstPostKnockbackHitDelaySeconds = forecast.predictedFirstPostKnockbackHitDelaySeconds;
        result.predictedEngagementReentryDelaySeconds = forecast.predictedEngagementReentryDelaySeconds;
        result.predictedHitCount = forecast.predictedHitCount;
        result.predictedKnockbackCount = forecast.predictedKnockbackCount;
        result.predictedEventTrace = forecast.eventTrace ?? new List<ExpectedOutcomeCalculator.DuelEventTrace>();

        CpuStateManager teamACpu = teamAGO.GetComponent<CpuStateManager>();
        CpuStateManager teamBCpu = teamBGO.GetComponent<CpuStateManager>();
        float trialStartTime = Time.time;
        float firstAttackStateTime = float.NaN;
        float teamAAttackStateTime = float.NaN;
        float teamBAttackStateTime = float.NaN;
        float firstDamageTime = float.NaN;
        float actualFirstKnockbackTime = float.NaN;
        float actualFirstPostKnockbackHitTime = float.NaN;
        float actualFirstEngagementReentryTime = float.NaN;
        float teamAKnockbackStartTime = float.NaN;
        float teamBKnockbackStartTime = float.NaN;
        float teamAKnockbackStartX = float.NaN;
        float teamBKnockbackStartX = float.NaN;
        CpuStateManager.State teamAPreviousState = teamACpu != null ? teamACpu.CurrentState : CpuStateManager.State.Move;
        CpuStateManager.State teamBPreviousState = teamBCpu != null ? teamBCpu.CurrentState : CpuStateManager.State.Move;
        var pendingObservedHitSnapshots = new List<PendingObservedHitSnapshot>();
        var projectileLaunchTimes = new Dictionary<string, Queue<float>>();
        float lastAHealth = teamAStats._CurrentHealth;
        float lastBHealth = teamBStats._CurrentHealth;
        System.Action<CpuStateManager.State> onAState = state =>
        {
            if (state == CpuStateManager.State.CombatAction)
            {
                if (float.IsNaN(teamAAttackStateTime)) teamAAttackStateTime = Time.time;
                if (float.IsNaN(firstAttackStateTime)) firstAttackStateTime = Time.time;
                Stats target = teamACpu != null ? teamACpu._ActionTarget : teamBStats;
                result.observedEventTrace.Add(CreateObservedDuelEvent(
                    teamAStats, target, teamAStats, Time.time, trialStartTime, firstAttackStateTime,
                    "ActionStart", teamACpu != null ? teamACpu._CurrentAction : null));
            }
            else if (state == CpuStateManager.State.KnockBack)
            {
                bool isDeathKnockback = teamAStats._IsDead || teamAStats._CurrentHealth <= 0f;
                if (!isDeathKnockback)
                {
                    teamAKnockbackStartTime = Time.time;
                    teamAKnockbackStartX = teamAStats.transform.position.x;
                    if (float.IsNaN(actualFirstKnockbackTime)) actualFirstKnockbackTime = Time.time;
                }
                result.observedEventTrace.Add(CreateObservedDuelEvent(
                    teamAStats, teamBStats, teamAStats, Time.time, trialStartTime, firstAttackStateTime,
                    isDeathKnockback ? "DeathKnockbackStart" : "KnockbackStart"));
            }
            else if (state == CpuStateManager.State.Move && teamAPreviousState == CpuStateManager.State.KnockBack)
            {
                var trace = CreateObservedDuelEvent(
                    teamAStats, teamBStats, teamAStats, Time.time, trialStartTime, firstAttackStateTime, "KnockbackEnd");
                trace.knockbackDurationSeconds = Time.time - teamAKnockbackStartTime;
                trace.knockbackSlideDistance = Mathf.Abs(teamAStats.transform.position.x - teamAKnockbackStartX);
                result.observedEventTrace.Add(trace);
            }
            teamAPreviousState = state;
        };
        System.Action<CpuStateManager.State> onBState = state =>
        {
            if (state == CpuStateManager.State.CombatAction)
            {
                if (float.IsNaN(teamBAttackStateTime)) teamBAttackStateTime = Time.time;
                if (float.IsNaN(firstAttackStateTime)) firstAttackStateTime = Time.time;
                Stats target = teamBCpu != null ? teamBCpu._ActionTarget : teamAStats;
                result.observedEventTrace.Add(CreateObservedDuelEvent(
                    teamBStats, target, teamAStats, Time.time, trialStartTime, firstAttackStateTime,
                    "ActionStart", teamBCpu != null ? teamBCpu._CurrentAction : null));
            }
            else if (state == CpuStateManager.State.KnockBack)
            {
                bool isDeathKnockback = teamBStats._IsDead || teamBStats._CurrentHealth <= 0f;
                if (!isDeathKnockback)
                {
                    teamBKnockbackStartTime = Time.time;
                    teamBKnockbackStartX = teamBStats.transform.position.x;
                    if (float.IsNaN(actualFirstKnockbackTime)) actualFirstKnockbackTime = Time.time;
                }
                result.observedEventTrace.Add(CreateObservedDuelEvent(
                    teamBStats, teamAStats, teamAStats, Time.time, trialStartTime, firstAttackStateTime,
                    isDeathKnockback ? "DeathKnockbackStart" : "KnockbackStart"));
            }
            else if (state == CpuStateManager.State.Move && teamBPreviousState == CpuStateManager.State.KnockBack)
            {
                var trace = CreateObservedDuelEvent(
                    teamBStats, teamAStats, teamAStats, Time.time, trialStartTime, firstAttackStateTime, "KnockbackEnd");
                trace.knockbackDurationSeconds = Time.time - teamBKnockbackStartTime;
                trace.knockbackSlideDistance = Mathf.Abs(teamBStats.transform.position.x - teamBKnockbackStartX);
                result.observedEventTrace.Add(trace);
            }
            teamBPreviousState = state;
        };
        if (teamACpu != null) teamACpu.OnCPUStateChange += onAState;
        if (teamBCpu != null) teamBCpu.OnCPUStateChange += onBState;
        System.Action<Stats, Stats> onHitApplied = (attacker, target) =>
        {
            if (attacker == teamAStats) result.teamAHitsLanded++;
            else if (attacker == teamBStats) result.teamBHitsLanded++;
            if (float.IsNaN(actualFirstKnockbackTime) == false && float.IsNaN(actualFirstPostKnockbackHitTime) &&
                target != null && target._CurrentHealth > 0f)
                actualFirstPostKnockbackHitTime = Time.time;

            CpuStateManager attackerCpu = attacker != null ? attacker.GetComponent<CpuStateManager>() : null;
            CombatAction action = attackerCpu != null ? attackerCpu._CurrentAction : null;
            var trace = CreateObservedDuelEvent(
                attacker, target, teamAStats, Time.time, trialStartTime, firstAttackStateTime, "DamageImpact", action);
            result.observedEventTrace.Add(trace);
            if (target != null) pendingObservedHitSnapshots.Add(new PendingObservedHitSnapshot { trace = trace, target = target });
        };
        System.Action<Stats, CombatAction, Stats> onProjectileLaunched = (attacker, action, target) =>
        {
            string key = BuildProjectileTraceKey(attacker, action, target);
            if (!projectileLaunchTimes.TryGetValue(key, out Queue<float> launches))
            {
                launches = new Queue<float>();
                projectileLaunchTimes.Add(key, launches);
            }
            launches.Enqueue(Time.time);
            result.observedEventTrace.Add(CreateObservedDuelEvent(
                attacker, target, teamAStats, Time.time, trialStartTime, firstAttackStateTime, "ProjectileLaunch", action));
        };
        System.Action<Stats, CombatAction, Stats> onProjectileImpacted = (attacker, action, target) =>
        {
            var trace = CreateObservedDuelEvent(
                attacker, target, teamAStats, Time.time, trialStartTime, firstAttackStateTime, "ProjectileImpact", action);
            string key = BuildProjectileTraceKey(attacker, action, target);
            if (projectileLaunchTimes.TryGetValue(key, out Queue<float> launches) && launches.Count > 0)
                trace.projectileTravelSeconds = Time.time - launches.Dequeue();
            result.observedEventTrace.Add(trace);
        };
        System.Action<Stats, string, float, float, float, bool, bool> onTimingDiagnostic =
            (actor, eventType, stateElapsedSeconds, normalizedTime, cooldownRemaining, inTransition, hitboxFoundTarget) =>
            {
                if (float.IsNaN(firstAttackStateTime)) firstAttackStateTime = Time.time;
                CpuStateManager cpu = actor != null ? actor.GetComponent<CpuStateManager>() : null;
                Stats target = cpu != null && cpu._ActionTarget != null
                    ? cpu._ActionTarget
                    : actor == teamAStats ? teamBStats : teamAStats;
                var trace = CreateObservedDuelEvent(
                    actor, target, teamAStats, Time.time, trialStartTime, firstAttackStateTime,
                    eventType, cpu != null ? cpu._CurrentAction : null);
                trace.observedActionStateElapsedSeconds = stateElapsedSeconds;
                trace.animatorNormalizedTime = normalizedTime;
                trace.cooldownRemainingSeconds = cooldownRemaining;
                trace.animatorInTransition = inTransition;
                trace.hitboxFoundTarget = hitboxFoundTarget;
                result.observedEventTrace.Add(trace);
            };
        System.Action<Stats, int> onCooldownReady = (actor, actionIndex) =>
        {
            if (actor == null || actionIndex < 0 || actionIndex >= actor._CombatActions.Count) return;
            CombatAction action = actor._CombatActions[actionIndex];
            Stats target = actor == teamAStats ? teamBStats : teamAStats;
            var trace = CreateObservedDuelEvent(
                actor, target, teamAStats, Time.time, trialStartTime, firstAttackStateTime,
                "CooldownReady", action);
            trace.cooldownRemainingSeconds = actionIndex < actor._ActionCooldownTimers.Count
                ? Mathf.Max(0f, actor._ActionCooldownTimers[actionIndex])
                : float.NaN;
            result.observedEventTrace.Add(trace);
        };
        if (teamACpu != null) teamACpu.OnCombatTimingDiagnostic += onTimingDiagnostic;
        if (teamBCpu != null) teamBCpu.OnCombatTimingDiagnostic += onTimingDiagnostic;
        teamAStats.OnActionCooldownReady += onCooldownReady;
        teamBStats.OnActionCooldownReady += onCooldownReady;
        CombatHitResolutionQueue.HitApplied += onHitApplied;
        CombatLogic.ProjectileLaunched += onProjectileLaunched;
        CombatLogic.ProjectileImpacted += onProjectileImpacted;
        bool ended = false;
        float resolutionTime = float.NaN;
        float teamADeathTime = float.NaN;
        float teamBDeathTime = float.NaN;
        while (Time.time - trialStartTime < reactiveTrialDurationSeconds)
        {
            yield return new WaitForFixedUpdate();
            foreach (PendingObservedHitSnapshot snapshot in pendingObservedHitSnapshots)
            {
                if (snapshot.trace == null || snapshot.target == null) continue;
                snapshot.trace.targetHpAfter = snapshot.target._CurrentHealth;
                snapshot.trace.targetKnockbackMeterAfter = snapshot.target._KnockBackHealth;
            }
            pendingObservedHitSnapshots.Clear();

            if (!float.IsNaN(actualFirstKnockbackTime) && float.IsNaN(actualFirstEngagementReentryTime) &&
                teamAStats != null && teamBStats != null &&
                Mathf.Abs(teamAStats.transform.position.x - teamBStats.transform.position.x) <=
                Mathf.Max(teamAStats._EngagementDetectionRange, teamBStats._EngagementDetectionRange))
            {
                actualFirstEngagementReentryTime = Time.time;
                var trace = CreateObservedDuelEvent(
                    teamAStats, teamBStats, teamAStats, Time.time, trialStartTime, firstAttackStateTime, "EngagementReentry");
                trace.actorSide = "Either";
                result.observedEventTrace.Add(trace);
            }
            if (!float.IsNaN(firstAttackStateTime) && float.IsNaN(firstDamageTime) &&
                ((teamAStats != null && teamAStats._CurrentHealth < lastAHealth) ||
                 (teamBStats != null && teamBStats._CurrentHealth < lastBHealth)))
                firstDamageTime = Time.time;
            lastAHealth = teamAStats != null ? teamAStats._CurrentHealth : 0f;
            lastBHealth = teamBStats != null ? teamBStats._CurrentHealth : 0f;
            bool aDead = teamAGO == null || teamAStats == null || teamAStats._IsDead || teamAStats._CurrentHealth <= 0f;
            bool bDead = teamBGO == null || teamBStats == null || teamBStats._IsDead || teamBStats._CurrentHealth <= 0f;
            if (aDead && float.IsNaN(teamADeathTime)) teamADeathTime = Time.time;
            if (bDead && float.IsNaN(teamBDeathTime)) teamBDeathTime = Time.time;
            if (aDead || bDead)
            {
                result.outcome = aDead && bDead ? "Draw" : aDead ? "TeamB" : "TeamA";
                ended = true;
                resolutionTime = Time.time;
                break;
            }
        }

        if (teamACpu != null) teamACpu.OnCPUStateChange -= onAState;
        if (teamBCpu != null) teamBCpu.OnCPUStateChange -= onBState;
        if (teamACpu != null) teamACpu.OnCombatTimingDiagnostic -= onTimingDiagnostic;
        if (teamBCpu != null) teamBCpu.OnCombatTimingDiagnostic -= onTimingDiagnostic;
        teamAStats.OnActionCooldownReady -= onCooldownReady;
        teamBStats.OnActionCooldownReady -= onCooldownReady;
        CombatHitResolutionQueue.HitApplied -= onHitApplied;
        CombatLogic.ProjectileLaunched -= onProjectileLaunched;
        CombatLogic.ProjectileImpacted -= onProjectileImpacted;
        foreach (PendingObservedHitSnapshot snapshot in pendingObservedHitSnapshots)
        {
            if (snapshot.trace == null || snapshot.target == null) continue;
            snapshot.trace.targetHpAfter = snapshot.target._CurrentHealth;
            snapshot.trace.targetKnockbackMeterAfter = snapshot.target._KnockBackHealth;
        }

        result.secondsToFirstAttackState = float.IsNaN(firstAttackStateTime) ? -1f : firstAttackStateTime - trialStartTime;
        result.teamASecondsToAttackState = float.IsNaN(teamAAttackStateTime) ? -1f : teamAAttackStateTime - trialStartTime;
        result.teamBSecondsToAttackState = float.IsNaN(teamBAttackStateTime) ? -1f : teamBAttackStateTime - trialStartTime;
        result.secondsFromFirstAttackToDamage = float.IsNaN(firstAttackStateTime) || float.IsNaN(firstDamageTime)
            ? -1f : firstDamageTime - firstAttackStateTime;
        result.secondsFromFirstAttackToResolution = float.IsNaN(firstAttackStateTime) || float.IsNaN(resolutionTime)
            ? -1f : resolutionTime - firstAttackStateTime;
        result.observedFirstPostKnockbackHitDelaySeconds = !float.IsNaN(actualFirstKnockbackTime) &&
            !float.IsNaN(actualFirstPostKnockbackHitTime)
            ? actualFirstPostKnockbackHitTime - actualFirstKnockbackTime
            : float.PositiveInfinity;
        result.observedEngagementReentryDelaySeconds = !float.IsNaN(actualFirstKnockbackTime) &&
            !float.IsNaN(actualFirstEngagementReentryTime)
            ? actualFirstEngagementReentryTime - actualFirstKnockbackTime
            : float.PositiveInfinity;
        result.teamADeathSecondsFromFirstAttack = float.IsNaN(firstAttackStateTime) || float.IsNaN(teamADeathTime)
            ? -1f : teamADeathTime - firstAttackStateTime;
        result.teamBDeathSecondsFromFirstAttack = float.IsNaN(firstAttackStateTime) || float.IsNaN(teamBDeathTime)
            ? -1f : teamBDeathTime - firstAttackStateTime;
        result.durationSeconds = result.secondsFromFirstAttackToResolution;
        result.teamARemainingHp = teamAGO != null && teamAStats != null ? Mathf.Max(0f, teamAStats._CurrentHealth) : 0f;
        result.teamBRemainingHp = teamBGO != null && teamBStats != null ? Mathf.Max(0f, teamBStats._CurrentHealth) : 0f;
        result.validForAccuracy = ended;
        result.validForDuration = ended && !float.IsNaN(firstAttackStateTime) && !float.IsNaN(result.predictedDurationSeconds);
        if (ended)
        {
            result.actualHealthMargin = ExpectedOutcomeCalculator.CalculateSignedRemainingHealthMargin(
                result.teamAInitialHp, result.teamBInitialHp,
                result.teamARemainingHp, result.teamBRemainingHp);
            result.absolutePredictionError = Mathf.Abs(result.predictedHealthMargin - result.actualHealthMargin);
            result.marginWithinTolerance = result.absolutePredictionError <= reactiveMarginTolerance;
            result.predictedWinnerCorrect = (result.predictedHealthMargin > 0.0001f && result.actualHealthMargin > 0.0001f) ||
                (result.predictedHealthMargin < -0.0001f && result.actualHealthMargin < -0.0001f) ||
                (Mathf.Abs(result.predictedHealthMargin) <= 0.0001f && Mathf.Abs(result.actualHealthMargin) <= 0.0001f);
            result.signOrWinnerMismatch = !result.predictedWinnerCorrect;
            result.falseSafePrediction = result.predictedHealthMargin > 0.0001f
                ? result.teamBRemainingHp <= 0f
                : result.predictedHealthMargin < -0.0001f && result.teamARemainingHp <= 0f;
            if (result.validForDuration)
            {
                float durationError = Mathf.Abs(result.predictedDurationSeconds - result.secondsFromFirstAttackToResolution);
                result.durationPredictionErrorSeconds = durationError;
                float allowedDurationError = Mathf.Max(reactiveDurationAbsoluteToleranceSeconds,
                    Mathf.Abs(result.secondsFromFirstAttackToResolution) * reactiveDurationRelativeTolerance);
                result.durationWithinTolerance = durationError <= allowedDurationError;
            }
        }
        else
        {
            result.outcome = "Timeout";
            result.invalidReason = float.IsNaN(firstAttackStateTime) ? "No attack state entered before timeout" : "Battle exceeded time limit";
        }

        CleanupTrialObjects();
        UnityEngine.Random.state = previousRandomState;
        onComplete?.Invoke(result);
    }

    static string BuildReactiveCaseId(ScriptableStats teamA, ScriptableStats teamB, int repeat, int orientation)
    {
        return $"{GetAssetPathForCsv(teamA)}|{GetAssetPathForCsv(teamB)}|r{repeat}|o{orientation}";
    }

    static int CalculateReactiveRandomSeed(ReactivePairing pairing, int repeat, int orientation)
    {
        string key = BuildReactiveCaseId(pairing.teamA, pairing.teamB, repeat, orientation);
        unchecked
        {
            uint hash = 2166136261;
            for (int i = 0; i < key.Length; i++) hash = (hash ^ key[i]) * 16777619;
            return (int)(hash & 0x7fffffff);
        }
    }

    void LogReactiveDurationRepeatability()
    {
        if (reactiveTrialResults == null || reactiveTrialResults.Count == 0) return;

        var groups = reactiveTrialResults
            .Where(r => r != null && !r.isReplay && r.validForDuration)
            .GroupBy(r => GetAssetPathForCsv(r.teamAAsset) + "|" + GetAssetPathForCsv(r.teamBAsset));
        foreach (var group in groups)
        {
            List<ReactiveTrialResult> repeats = group.ToList();
            if (repeats.Count < 2) continue;
            List<float> durations = repeats.Select(r => r.secondsFromFirstAttackToResolution).ToList();
            float mean = durations.Average();
            float variance = durations.Sum(value => (value - mean) * (value - mean)) / durations.Count;
            float standardDeviation = Mathf.Sqrt(variance);
            float min = durations.Min();
            float max = durations.Max();
            int observedKnockbacks = repeats.Sum(r => r.observedEventTrace.Count(trace => trace.eventType == "KnockbackStart"));
            bool noKnockbacks = observedKnockbacks == 0;
            Debug.Log($"[BalanceSim Repeatability] {repeats[0].teamAName} vs {repeats[0].teamBName}: n={repeats.Count}, same seed={reactiveRepeatSameSeedForDeterminism}, actual duration mean={mean:0.000}s, SD={standardDeviation:0.000}s, range={min:0.000}–{max:0.000}s, predicted duration={repeats.Average(r => r.predictedDurationSeconds):0.000}s, observed knockbacks={observedKnockbacks}{(noKnockbacks ? " (no knockback)" : string.Empty)}");
        }
    }

    static ExpectedOutcomeCalculator.DuelEventTrace CreateObservedDuelEvent(
        Stats actor,
        Stats target,
        Stats teamA,
        float eventTime,
        float trialStartTime,
        float firstAttackTime,
        string eventType,
        CombatAction action = null)
    {
        var trace = new ExpectedOutcomeCalculator.DuelEventTrace
        {
            timeFromTrialStartSeconds = eventTime - trialStartTime,
            timeFromFirstAttackSeconds = float.IsNaN(firstAttackTime) ? float.NaN : eventTime - firstAttackTime,
            eventType = eventType,
            actorSide = actor == null ? string.Empty : actor == teamA ? "TeamA" : "TeamB",
            targetSide = target == null ? string.Empty : target == teamA ? "TeamA" : "TeamB",
            actorX = actor != null ? actor.transform.position.x : float.NaN,
            targetX = target != null ? target.transform.position.x : float.NaN,
            separation = actor != null && target != null
                ? Mathf.Abs(actor.transform.position.x - target.transform.position.x)
                : float.NaN,
            engagementRange = actor != null ? actor._EngagementDetectionRange : float.NaN,
            actorMoveSpeed = actor != null ? actor._MoveSpeed : float.NaN,
            targetMoveSpeed = target != null ? target._MoveSpeed : float.NaN,
            actorHpBefore = actor != null ? actor._CurrentHealth : float.NaN,
            actorHpAfter = actor != null ? actor._CurrentHealth : float.NaN,
            targetHpBefore = target != null ? target._CurrentHealth : float.NaN,
            targetHpAfter = target != null ? target._CurrentHealth : float.NaN,
            targetKnockbackMeterBefore = target != null ? target._KnockBackHealth : float.NaN,
            targetKnockbackMeterAfter = target != null ? target._KnockBackHealth : float.NaN,
            knockbackThreshold = target != null ? target._KnockBackMaxHealth : float.NaN,
            knockbackDurationSeconds = target != null && target.scriptableStats != null
                ? target.scriptableStats._CpuKnockBackDuration
                : float.NaN,
            attackHitRange = float.NaN,
            attackStartupSeconds = actor != null ? actor._AnimationStartupTime / 1000f : float.NaN,
            attackRecoverySeconds = actor != null
                ? actor._AnimationRecoveryTime / 1000f + actor._ExtraEndlag
                : float.NaN,
            configuredCooldownSeconds = float.NaN,
            cooldownBeforeSeconds = float.NaN,
            cooldownAfterSeconds = float.NaN,
            projectileTravelSeconds = float.NaN,
            damage = float.NaN,
            knockbackAmount = float.NaN,
            knockbackSlideDistance = float.NaN
        };

        if (actor != null && action != null)
        {
            trace.actionName = action.actionName;
            trace.attackHitRange = actor._HorizontalRange * action.rangePercent * (action.extendsForward ? 1.5f : 1f);
            if (action.ScaleEffectsWithUsersStats)
            {
                trace.damage = action.healthChangePercent < 0f
                    ? actor._AttackDamage * Mathf.Abs(action.healthChangePercent)
                    : 0f;
                trace.knockbackAmount = action.knockbackPercent > 0f
                    ? actor._KnockBackDamage * action.knockbackPercent
                    : 0f;
            }
            else
            {
                trace.damage = action.healthChangePercent < 0f ? Mathf.Abs(action.healthChangePercent) : 0f;
                trace.knockbackAmount = Mathf.Max(0f, action.knockbackPercent);
            }

            CpuStateManager cpu = actor.GetComponent<CpuStateManager>();
            int actionIndex = cpu != null ? cpu._CurrentActionIndex : -1;
            trace.configuredCooldownSeconds = actor._ActionCooldown * action.castCooldown;
            if (actionIndex >= 0 && actor._ActionCooldownTimers != null && actionIndex < actor._ActionCooldownTimers.Count)
            {
                trace.cooldownBeforeSeconds = actor._ActionCooldownTimers[actionIndex];
                trace.cooldownAfterSeconds = actor._ActionCooldownTimers[actionIndex];
            }
        }
        else
        {
            trace.actionName = string.Empty;
        }

        return trace;
    }

    static string BuildProjectileTraceKey(Stats attacker, CombatAction action, Stats target)
    {
        return (attacker != null ? attacker.GetInstanceID().ToString() : "none") + "|" +
               (action != null ? action.actionName : string.Empty) + "|" +
               (target != null ? target.GetInstanceID().ToString() : "none");
    }

    public void ReplayFlaggedReactiveTrial(int resultIndex)
    {
        if (!Application.isPlaying || resultIndex < 0 || resultIndex >= reactiveTrialResults.Count) return;
        ReactiveTrialResult source = reactiveTrialResults[resultIndex];
        if (source == null || !source.flaggedForInspection || source.teamAAsset == null || source.teamBAsset == null) return;
        StartCoroutine(ReplayReactiveTrialRoutine(source));
    }

    public void LoadSavedReactiveReplayCases()
    {
#if UNITY_EDITOR
        string fileName = string.IsNullOrWhiteSpace(reactiveReplayManifestFileName)
            ? "ReactiveValidationReplayCases.json" : reactiveReplayManifestFileName;
        if (!fileName.EndsWith(".json")) fileName += ".json";
        string path = Path.Combine(Application.dataPath, fileName);
        if (!File.Exists(path))
        {
            Debug.LogWarning("[BalanceSim] No reactive replay manifest found at " + path);
            return;
        }
        ReactiveReplayCaseCollection collection = JsonUtility.FromJson<ReactiveReplayCaseCollection>(File.ReadAllText(path));
        if (collection == null || collection.cases == null) return;
        Dictionary<string, string> existingNotes = new Dictionary<string, string>();
        foreach (ReactiveTrialResult existing in reactiveTrialResults)
        {
            if (existing == null || !existing.flaggedForInspection || string.IsNullOrEmpty(existing.caseId)) continue;
            if (!existingNotes.ContainsKey(existing.caseId) && !string.IsNullOrEmpty(existing.inspectionNotes))
                existingNotes.Add(existing.caseId, existing.inspectionNotes);
        }
        reactiveTrialResults.RemoveAll(existing => existing != null && existing.flaggedForInspection);
        foreach (ReactiveReplayCaseData data in collection.cases)
        {
            ScriptableStats teamA = AssetDatabase.LoadAssetAtPath<ScriptableStats>(data.teamAAssetPath);
            ScriptableStats teamB = AssetDatabase.LoadAssetAtPath<ScriptableStats>(data.teamBAssetPath);
            if (teamA == null || teamB == null) continue;
            reactiveTrialResults.Add(new ReactiveTrialResult
            {
                caseId = data.caseId,
                teamAName = teamA.name,
                teamBName = teamB.name,
                teamAAsset = teamA,
                teamBAsset = teamB,
                repeat = data.repeat,
                orientation = data.orientation,
                isHeldOut = data.isHeldOut,
                holdoutUsedForDebugging = data.holdoutUsedForDebugging,
                startingSeparation = data.startingSeparation,
                trialTimeLimitSeconds = data.trialTimeLimitSeconds,
                simulationTimeScale = data.simulationTimeScale,
                fixedDeltaTime = data.fixedDeltaTime,
                teamAStartPosition = data.teamAStartPosition,
                teamBStartPosition = data.teamBStartPosition,
                predictedHealthMargin = data.predictedHealthMargin,
                actualHealthMargin = data.actualHealthMargin,
                predictedDurationSeconds = data.predictedDurationSeconds,
                predictedFirstPostKnockbackHitDelaySeconds = data.predictedFirstPostKnockbackHitDelaySeconds,
                observedFirstPostKnockbackHitDelaySeconds = data.observedFirstPostKnockbackHitDelaySeconds,
                predictedEngagementReentryDelaySeconds = data.predictedEngagementReentryDelaySeconds,
                observedEngagementReentryDelaySeconds = data.observedEngagementReentryDelaySeconds,
                predictedHitCount = data.predictedHitCount,
                predictedKnockbackCount = data.predictedKnockbackCount,
                durationSeconds = data.durationSeconds,
                teamAInitialHp = data.teamAInitialHp,
                teamBInitialHp = data.teamBInitialHp,
                teamARemainingHp = data.teamARemainingHp,
                teamBRemainingHp = data.teamBRemainingHp,
                teamAHitsLanded = data.teamAHitsLanded,
                teamBHitsLanded = data.teamBHitsLanded,
                outcome = data.outcome,
                validForAccuracy = data.hasObservedOutcome,
                validForDuration = data.hasObservedOutcome,
                randomSeed = data.randomSeed,
                inspectionNotes = existingNotes.TryGetValue(data.caseId, out string note) ? note : data.inspectionNotes,
                flaggedForInspection = true,
                invalidReason = data.hasObservedOutcome ? string.Empty : "Replay manifest has no saved outcome data; run and export this case first"
            });
        }
#endif
    }

    IEnumerator ReplayReactiveTrialRoutine(ReactiveTrialResult source)
    {
        ReactivePairing pairing = new ReactivePairing
        {
            teamA = source.teamAAsset,
            teamB = source.teamBAsset,
            isHeldOut = source.isHeldOut,
            hasRandomSeedOverride = true,
            randomSeedOverride = source.randomSeed,
            hasFixedStartPositions = true,
            teamAStartPosition = source.teamAStartPosition,
            teamBStartPosition = source.teamBStartPosition
        };
        float oldSeparation = reactiveStartingSeparation;
        float oldDuration = reactiveTrialDurationSeconds;
        float oldTimeScale = Time.timeScale;
        float oldFixedDeltaTime = Time.fixedDeltaTime;
        reactiveStartingSeparation = source.startingSeparation;
        reactiveTrialDurationSeconds = source.trialTimeLimitSeconds;
        Time.timeScale = reactiveReplayTimeScale;
        if (source.fixedDeltaTime > 0f) Time.fixedDeltaTime = source.fixedDeltaTime;
        ReactiveTrialResult replay = null;
        yield return StartCoroutine(RunReactivePairTrial(pairing, source.repeat, source.orientation, result => replay = result));
        reactiveStartingSeparation = oldSeparation;
        reactiveTrialDurationSeconds = oldDuration;
        Time.timeScale = oldTimeScale;
        Time.fixedDeltaTime = oldFixedDeltaTime;
        if (replay != null)
        {
            replay.isReplay = true;
            replay.caseId = source.caseId + "|replay";
            replay.holdoutUsedForDebugging = source.isHeldOut;
            replay.flaggedForInspection = false;
            reactiveTrialResults.Add(replay);
            ExportDiagnosticCSV();
        }
    }

    void RankReactiveTrials()
    {
        List<ReactiveTrialResult> valid = new List<ReactiveTrialResult>();
        foreach (ReactiveTrialResult result in reactiveTrialResults)
        {
            result.accuracyRank = 0;
            result.flaggedForInspection = false;
            if (result.validForAccuracy) valid.Add(result);
            if (!result.validForAccuracy || !result.validForDuration || result.signOrWinnerMismatch ||
                !result.marginWithinTolerance || !result.durationWithinTolerance)
                result.flaggedForInspection = true;
        }
        valid.Sort((a, b) => b.absolutePredictionError.CompareTo(a.absolutePredictionError));
        int flaggedCount = valid.Count == 0 ? 0 : Mathf.CeilToInt(valid.Count * 0.10f);
        for (int i = 0; i < valid.Count; i++)
        {
            valid[i].accuracyRank = i + 1;
            if (i < flaggedCount) valid[i].flaggedForInspection = true;
        }
    }

    void CalculateReactiveHeldOutAccuracy()
    {
        int marginWithin = 0;
        int durationWithin = 0;
        int winnerCorrect = 0;
        reactiveHeldOutValidMarginCount = 0;
        reactiveHeldOutValidDurationCount = 0;
        reactiveHeldOutFalseSafeCount = 0;
        List<float> marginErrors = new List<float>();
        List<float> durationErrors = new List<float>();
        Dictionary<string, bool> marginPassByMatchup = new Dictionary<string, bool>();
        Dictionary<string, bool> durationPassByMatchup = new Dictionary<string, bool>();
        foreach (ReactiveTrialResult result in reactiveTrialResults)
        {
            if (result.isReplay || result.holdoutUsedForDebugging || !result.isHeldOut) continue;
            string matchupKey = GetReactiveMatchupKey(result);
            if (result.validForAccuracy)
            {
                reactiveHeldOutValidMarginCount++;
                marginErrors.Add(result.absolutePredictionError);
                if (result.marginWithinTolerance) marginWithin++;
                if (result.predictedWinnerCorrect) winnerCorrect++;
                if (result.falseSafePrediction) reactiveHeldOutFalseSafeCount++;
                if (!marginPassByMatchup.ContainsKey(matchupKey)) marginPassByMatchup[matchupKey] = true;
                marginPassByMatchup[matchupKey] &= result.marginWithinTolerance;
            }
            if (result.validForDuration)
            {
                reactiveHeldOutValidDurationCount++;
                durationErrors.Add(result.durationPredictionErrorSeconds);
                if (result.durationWithinTolerance) durationWithin++;
                if (!durationPassByMatchup.ContainsKey(matchupKey)) durationPassByMatchup[matchupKey] = true;
                durationPassByMatchup[matchupKey] &= result.durationWithinTolerance;
            }
        }
        reactiveHeldOutMarginWithinToleranceRate = reactiveHeldOutValidMarginCount > 0
            ? (float)marginWithin / reactiveHeldOutValidMarginCount : -1f;
        reactiveHeldOutDurationWithinToleranceRate = reactiveHeldOutValidDurationCount > 0
            ? (float)durationWithin / reactiveHeldOutValidDurationCount : -1f;
        reactiveHeldOutWinnerAccuracyRate = reactiveHeldOutValidMarginCount > 0
            ? (float)winnerCorrect / reactiveHeldOutValidMarginCount : -1f;
        marginErrors.Sort();
        durationErrors.Sort();
        reactiveHeldOutMarginMae = Mean(marginErrors);
        reactiveHeldOutMarginRmse = RootMeanSquare(marginErrors);
        reactiveHeldOutMarginP95 = Percentile95(marginErrors);
        reactiveHeldOutMarginWorst = marginErrors.Count > 0 ? marginErrors[marginErrors.Count - 1] : 0f;
        reactiveHeldOutDurationMaeSeconds = Mean(durationErrors);
        reactiveHeldOutDurationP95Seconds = Percentile95(durationErrors);
        reactiveHeldOutUniqueMarginMatchups = marginPassByMatchup.Count;
        reactiveHeldOutUniqueDurationMatchups = durationPassByMatchup.Count;
        reactiveHeldOutMarginMatchupPassRate = CalculatePassRate(marginPassByMatchup);
        reactiveHeldOutDurationMatchupPassRate = CalculatePassRate(durationPassByMatchup);
    }

    static string GetReactiveMatchupKey(ReactiveTrialResult result)
    {
        return GetAssetPathForCsv(result.teamAAsset) + "|" + GetAssetPathForCsv(result.teamBAsset);
    }

    static float CalculatePassRate(Dictionary<string, bool> groupPasses)
    {
        if (groupPasses == null || groupPasses.Count == 0) return -1f;
        int passed = 0;
        foreach (bool pass in groupPasses.Values) if (pass) passed++;
        return (float)passed / groupPasses.Count;
    }

    static float Mean(List<float> values)
    {
        if (values == null || values.Count == 0) return 0f;
        float sum = 0f;
        foreach (float value in values) sum += value;
        return sum / values.Count;
    }

    static float RootMeanSquare(List<float> values)
    {
        if (values == null || values.Count == 0) return 0f;
        float sumSquares = 0f;
        foreach (float value in values) sumSquares += value * value;
        return Mathf.Sqrt(sumSquares / values.Count);
    }

    static float Percentile95(List<float> sortedValues)
    {
        if (sortedValues == null || sortedValues.Count == 0) return 0f;
        int index = Mathf.Clamp(Mathf.CeilToInt(sortedValues.Count * 0.95f) - 1, 0, sortedValues.Count - 1);
        return sortedValues[index];
    }

    float CalculateReactiveHealthMarginRSquared()
    {
        List<ReactiveTrialResult> valid = new List<ReactiveTrialResult>();
        foreach (ReactiveTrialResult result in reactiveTrialResults)
            if (!result.isReplay && !result.holdoutUsedForDebugging && result.isHeldOut && result.validForAccuracy) valid.Add(result);
        if (valid.Count < 2) return -999f;

        double mean = 0d;
        foreach (ReactiveTrialResult result in valid) mean += result.actualHealthMargin;
        mean /= valid.Count;
        double ssTotal = 0d;
        double ssResidual = 0d;
        foreach (ReactiveTrialResult result in valid)
        {
            double deviation = result.actualHealthMargin - mean;
            double error = result.actualHealthMargin - result.predictedHealthMargin;
            ssTotal += deviation * deviation;
            ssResidual += error * error;
        }
        if (ssTotal <= 1e-8d)
            return ssResidual <= 1e-8d ? 1f : 0f;
        return (float)(1d - ssResidual / ssTotal);
    }

    void CalculateHeldOutValidationRSquared()
    {
        List<TrialResult> validationResults = new List<TrialResult>();
        foreach (TrialResult result in results)
        {
            // Exclude any broken unit that dealt 0 damage so a broken projectile/action doesn't corrupt R²
            if (!result.isSynthetic && result.statsAsset != null && result.statsAsset != anchorUnit && result.averageDamageDealt > 0.1f)
                validationResults.Add(result);
        }

        if (validationResults.Count < 2)
        {
            validationRSquared = 0f;
            return;
        }

        double meanObserved = 0d;
        foreach (TrialResult result in validationResults)
            meanObserved += System.Math.Log(System.Math.Max(result.scaledCalculatedPower, 1f));
        meanObserved /= validationResults.Count;

        double ssResidual = 0d;
        double ssTotal = 0d;
        foreach (TrialResult result in validationResults)
        {
            double obsLog = System.Math.Log(System.Math.Max(result.scaledCalculatedPower, 1f));
            double predLog = System.Math.Log(System.Math.Max(result.formulaPredictedPower, 1f));
            double error = obsLog - predLog;
            double deviation = obsLog - meanObserved;
            ssResidual += error * error;
            ssTotal += deviation * deviation;
        }

        validationRSquared = ssTotal > 1e-6 ? (float)(1d - ssResidual / ssTotal) : 0f;
    }

    float AverageSamples(List<TrialSample> samples, System.Func<TrialSample, float> selector)
    {
        if (samples == null || samples.Count == 0) return 0f;
        List<float> values = new List<float>(samples.Count);
        foreach (TrialSample sample in samples) values.Add(selector(sample));
        return GetOutlierResistantAverage(values);
    }

    int CountSamples(List<TrialSample> samples, System.Func<TrialSample, bool> selector)
    {
        int count = 0;
        foreach (TrialSample sample in samples) if (selector(sample)) count++;
        return count;
    }

    [ContextMenu("Export Diagnostic CSV Report")]
    public void ExportDiagnosticCSV()
    {
        AutoWireReferences();
        CultureInfo inv = CultureInfo.InvariantCulture;
        StringBuilder csv = new StringBuilder();
        csv.AppendLine("=== TERRITORY-CONTROL BALANCE SIMULATION ===");
        csv.AppendLine("Parameter,Value");
        csv.AppendLine($"Export Timestamp,\"{System.DateTime.Now:yyyy-MM-dd HH:mm:ss}\"");
        csv.AppendLine($"Real-World Run Time (s),{realTimeElapsedSeconds.ToString("F2", inv)}");
        csv.AppendLine($"Anchor Unit,\"{(anchorUnit != null ? anchorUnit.name : "None")}\"");
        csv.AppendLine($"Effective Cost Per Anchor Equivalent,{GetEffectiveAnchorCostScale().ToString("F2", inv)}");
        csv.AppendLine($"Anchor Mirror Baseline Score,{anchorMirrorBaselineScore.ToString("F3", inv)}");
        csv.AppendLine($"Repeats Per Unit,{repeatsPerUnit}");
        csv.AppendLine($"Synthetic Training Enabled,{includeSyntheticTrials}");
        csv.AppendLine($"Synthetic Training Unit Count,{syntheticTrainingUnitCount}");
        csv.AppendLine($"Inter-Wave March Window (s),{interWaveMarchSeconds.ToString("F2", inv)}");
        csv.AppendLine($"Wave Reinforcement Distance (m),{waveReinforcementDistanceMeters.ToString("F2", inv)}");
        csv.AppendLine($"Wave Escalation Per Wave,{waveEscalationPerWave.ToString("F2", inv)}");
        csv.AppendLine($"Anchor Spawn Distance Jitter (m),{anchorSpawnDistanceJitterMeters.ToString("F2", inv)}");
        csv.AppendLine($"Anchor Stat Jitter Fraction,{anchorStatJitterFraction.ToString("F2", inv)}");
        csv.AppendLine($"Far Spawn Trial Chance,{farSpawnTrialChance.ToString("F2", inv)}");
        csv.AppendLine($"Far Spawn Extra Distance (m),{farSpawnExtraMeters.ToString("F2", inv)}");
        csv.AppendLine($"Maximum Trial Duration (s),{maxTrialDuration.ToString("F2", inv)}");
        csv.AppendLine($"Max Anchors Per Trial,{maxAnchorsPerTrial}");
        csv.AppendLine($"Territory Ground Weight Per 10m,{territoryGroundWeightPer10Meters.ToString("F2", inv)}");
        csv.AppendLine($"Simulation Time Scale,{simulationTimeScale.ToString("F2", inv)}");
        csv.AppendLine($"Fixed Delta Time,{Time.fixedDeltaTime.ToString("F5", inv)}");
        csv.AppendLine($"Stall Trials Enabled,{runStallTrials}");
        csv.AppendLine($"Stall Income Per Second,{stallIncomePerSecond.ToString("F3", inv)}");
        csv.AppendLine($"Stall Trial Duration,{stallTrialDurationSeconds.ToString("F2", inv)}");
        csv.AppendLine($"Stall Incoming Anchor Count,{stallIncomingAnchorCount}");
        csv.AppendLine($"Stall Wave Interval Seconds,{stallWaveIntervalSeconds.ToString("F3", inv)}");
        csv.AppendLine("Stall Primary Score,Incremental Net Value = (defended time equivalent - no-defender arrival time) * income rate - unit cost");
        csv.AppendLine("Stall Break Even Rate,unit cost / additional delay (upper bound if defender prevents breach through horizon)");
        csv.AppendLine("Ground Objective Score,clamped forward progress integrated over fixed trial horizon; no credit after death; real movement continues after last gauntlet wave");
        csv.AppendLine("Ground Regression Target,log(1 + ground objective meters) to include zero-progress trials");
        csv.AppendLine("Individual MaxTargets Regression,Disabled (AOE requires multiple enemies)");
        csv.AppendLine($"Stall Goal Tolerance,{stallGoalTolerance.ToString("F3", inv)}");
        csv.AppendLine($"Reactive 1v1 Trials Enabled,{runReactiveOutcomeTrials}");
        csv.AppendLine($"Reactive Pair Selection,{(reactiveUseAllPairs ? "AllUniqueRosterPairs" : "SelectedPairs")}");
        csv.AppendLine($"Reactive Include Synthetic Profiles,{reactiveIncludeSyntheticProfiles}");
        csv.AppendLine($"Reactive Trials Per Pair,{reactiveTrialsPerPair}");
        csv.AppendLine("Reactive Physical Orientations Per Matchup,1");
        csv.AppendLine($"Reactive Include Identical-Unit Mirrors,{reactiveIncludeSelfMirrors}");
        csv.AppendLine("Reactive Roster Scope,Authored ScriptableStats assets; synthetic profiles are excluded so flagged cases remain replayable");
        csv.AppendLine($"Reactive Replay Time Scale,{reactiveReplayTimeScale.ToString("F2", inv)}");
        csv.AppendLine($"Reactive Trial Duration Seconds,{reactiveTrialDurationSeconds.ToString("F2", inv)}");
        csv.AppendLine($"Reactive Starting Separation,{reactiveStartingSeparation.ToString("F2", inv)}");
        int reactiveValidCount = 0;
        int reactiveFlaggedCount = 0;
        foreach (ReactiveTrialResult reactiveResult in reactiveTrialResults)
        {
            if (reactiveResult.validForAccuracy) reactiveValidCount++;
            if (reactiveResult.flaggedForInspection) reactiveFlaggedCount++;
        }
        csv.AppendLine($"Reactive Valid Trial Count,{reactiveValidCount}");
        csv.AppendLine($"Reactive Flagged Outlier Count,{reactiveFlaggedCount}");
        csv.AppendLine($"Reactive Holdout Stride,{reactiveHoldoutStride}");
        csv.AppendLine($"Reactive Margin Tolerance,{reactiveMarginTolerance.ToString("F4", inv)}");
        csv.AppendLine($"Reactive Duration Relative Tolerance,{reactiveDurationRelativeTolerance.ToString("P2", inv)}");
        csv.AppendLine($"Reactive Duration Absolute Tolerance Seconds,{reactiveDurationAbsoluteToleranceSeconds.ToString("F3", inv)}");
        csv.AppendLine($"Reactive Required Within Tolerance Rate,{reactiveRequiredWithinToleranceRate.ToString("P2", inv)}");
        csv.AppendLine($"Reactive Held-Out Valid Margin Trials,{reactiveHeldOutValidMarginCount}");
        csv.AppendLine($"Reactive Held-Out Margin Within Tolerance Rate,{reactiveHeldOutMarginWithinToleranceRate.ToString("F6", inv)}");
        csv.AppendLine($"Reactive Held-Out Valid Duration Trials,{reactiveHeldOutValidDurationCount}");
        csv.AppendLine($"Reactive Held-Out Duration Within Tolerance Rate,{reactiveHeldOutDurationWithinToleranceRate.ToString("F6", inv)}");
        csv.AppendLine($"Reactive Held-Out Winner Accuracy Rate,{reactiveHeldOutWinnerAccuracyRate.ToString("F6", inv)}");
        csv.AppendLine($"Reactive Held-Out False-Safe Count,{reactiveHeldOutFalseSafeCount}");
        csv.AppendLine($"Reactive Held-Out Margin MAE,{reactiveHeldOutMarginMae.ToString("F6", inv)}");
        csv.AppendLine($"Reactive Held-Out Margin RMSE,{reactiveHeldOutMarginRmse.ToString("F6", inv)}");
        csv.AppendLine($"Reactive Held-Out Margin P95,{reactiveHeldOutMarginP95.ToString("F6", inv)}");
        csv.AppendLine($"Reactive Held-Out Margin Worst,{reactiveHeldOutMarginWorst.ToString("F6", inv)}");
        csv.AppendLine($"Reactive Held-Out Duration MAE Seconds,{reactiveHeldOutDurationMaeSeconds.ToString("F6", inv)}");
        csv.AppendLine($"Reactive Held-Out Duration P95 Seconds,{reactiveHeldOutDurationP95Seconds.ToString("F6", inv)}");
        csv.AppendLine($"Reactive Held-Out Unique Margin Matchups,{reactiveHeldOutUniqueMarginMatchups}");
        csv.AppendLine($"Reactive Held-Out Unique Duration Matchups,{reactiveHeldOutUniqueDurationMatchups}");
        csv.AppendLine($"Reactive Held-Out Margin Matchup Pass Rate,{reactiveHeldOutMarginMatchupPassRate.ToString("F6", inv)}");
        csv.AppendLine($"Reactive Held-Out Duration Matchup Pass Rate,{reactiveHeldOutDurationMatchupPassRate.ToString("F6", inv)}");
        csv.AppendLine($"Reactive Accuracy Gate,At least {reactiveRequiredWithinToleranceRate.ToString("P0", inv)} of independent held-out trials within configured tolerance; R-squared is diagnostic only");
        bool marginGatePassed = reactiveHeldOutMarginMatchupPassRate >= reactiveRequiredWithinToleranceRate;
        bool durationGatePassed = reactiveHeldOutDurationMatchupPassRate >= reactiveRequiredWithinToleranceRate;
        csv.AppendLine($"Reactive Margin Gate Result,{(marginGatePassed ? "PASS" : "NOT MET")}");
        csv.AppendLine($"Reactive Duration Gate Result,{(durationGatePassed ? "PASS" : "NOT MET")}");
        csv.AppendLine("Objective Validation Method,Fit only designated synthetic training profiles; evaluate real roster and withheld synthetic profiles separately");
        csv.AppendLine($"Objective Synthetic Train Profiles,{objectiveTrainingSampleCount}");
        csv.AppendLine($"Objective Withheld Synthetic Profiles,{objectiveSyntheticHoldoutCount}");
        csv.AppendLine($"Synthetic Holdout Stride,{syntheticHoldoutStride}");
        csv.AppendLine($"Raw Combat Move Coefficient,{combatRawMovementCoefficient.ToString("F6", inv)}");
        csv.AppendLine($"Raw Ground Move Coefficient,{groundRawMovementCoefficient.ToString("F6", inv)}");
        csv.AppendLine($"Raw Stall Move Coefficient,{stallRawMovementCoefficient.ToString("F6", inv)}");
        csv.AppendLine();
        csv.AppendLine("=== LEGACY COMPOSITE MODEL ELASTICITIES ===");
        csv.AppendLine("Parameter,Value");
        csv.AppendLine($"Scale Constant,{elasticities.scaleConstant.ToString("F6", inv)}");
        csv.AppendLine($"e_Health,{elasticities.e_Health.ToString("F6", inv)}");
        csv.AppendLine($"e_DPS,{elasticities.e_DPS.ToString("F6", inv)}");
        csv.AppendLine($"e_Range,{elasticities.e_Range.ToString("F6", inv)}");
        csv.AppendLine($"e_MoveSpeed,{elasticities.e_MoveSpeed.ToString("F6", inv)}");
        csv.AppendLine($"e_KBD,{elasticities.e_KBD.ToString("F6", inv)}");
        csv.AppendLine($"e_KBH,{elasticities.e_KBH.ToString("F6", inv)}");
        csv.AppendLine($"e_MaxTargets,{elasticities.e_MaxTargets.ToString("F6", inv)}");
        AppendElasticitiesCsv(csv, "LEGACY_COMBAT_DAMAGE", combatElasticities, inv);
        AppendElasticitiesCsv(csv, "PROACTIVE", groundElasticities, inv);
        AppendElasticitiesCsv(csv, "PASSIVE_ADDITIONAL_DELAY_SHIFTED", stallElasticities, inv);
        csv.AppendLine($"Reactive 1v1 Held-Out R-Squared,{reactiveHealthMarginRSquared.ToString("F6", inv)}");
        csv.AppendLine($"Proactive Held-Out R-Squared,{groundValidationRSquared.ToString("F6", inv)}");
        csv.AppendLine($"Passive Held-Out R-Squared,{stallValidationRSquared.ToString("F6", inv)}");
        csv.AppendLine($"Legacy Combat Damage Held-Out R-Squared,{combatValidationRSquared.ToString("F6", inv)}");
        csv.AppendLine($"Proactive Synthetic Holdout R-Squared,{groundSyntheticHoldoutRSquared.ToString("F6", inv)}");
        csv.AppendLine($"Passive Synthetic Holdout R-Squared,{stallSyntheticHoldoutRSquared.ToString("F6", inv)}");
        csv.AppendLine($"Reactive 1v1 Health-Margin R-Squared,{reactiveHealthMarginRSquared.ToString("F6", inv)}");
        csv.AppendLine("Objective R2 Scale,Log of positive regression target; -999 means undefined or insufficient independent data; other negative R2 means poor fit");
        csv.AppendLine($"Synthetic Training R-Squared,{elasticities.rSquared.ToString("F6", inv)}");
        csv.AppendLine($"Held-Out Real Roster R-Squared (Anchor Excluded),{validationRSquared.ToString("F6", inv)}");
        csv.AppendLine();
        csv.AppendLine("=== REACTIVE 1V1 TRIALS (A negative, B positive; timeouts excluded from accuracy) ===");
        csv.AppendLine("CaseId,TeamAAssetPath,TeamBAssetPath,TeamA,TeamB,Repeat,Orientation,Split,IsReplay,HoldoutUsedForDebugging,RandomSeed,StartingSeparation,TrialTimeLimitSeconds,SimulationTimeScale,FixedDeltaTime,PredictedHealthMargin,ActualHealthMargin,AbsolutePredictionError,MarginWithinTolerance,PredictedWinnerCorrect,FalseSafePrediction,AccuracyRank,FlaggedForInspection,ValidForAccuracy,InvalidReason,Outcome,PredictedDurationSeconds,DurationPredictionErrorSeconds,PredictedFirstPostKnockbackHitDelaySeconds,ObservedFirstPostKnockbackHitDelaySeconds,PredictedEngagementReentryDelaySeconds,ObservedEngagementReentryDelaySeconds,PredictedHitCount,PredictedKnockbackCount,SecondsToFirstAttackState,TeamASecondsToAttackState,TeamBSecondsToAttackState,SecondsFromFirstAttackToFirstDamage,SecondsFromFirstAttackToResolution,TeamADeathSecondsFromFirstAttack,TeamBDeathSecondsFromFirstAttack,DurationWithinTolerance,ValidForDuration,TeamAInitialHP,TeamBInitialHP,TeamARemainingHP,TeamBRemainingHP,TeamAHitsLanded,TeamBHitsLanded");
        foreach (ReactiveTrialResult r in reactiveTrialResults)
        {
            csv.AppendLine($"\"{r.caseId}\",\"{GetAssetPathForCsv(r.teamAAsset)}\",\"{GetAssetPathForCsv(r.teamBAsset)}\",\"{r.teamAName}\",\"{r.teamBName}\",{r.repeat},{r.orientation},{(r.isHeldOut ? "HeldOut" : "Development")},{r.isReplay},{r.holdoutUsedForDebugging},{r.randomSeed},{r.startingSeparation.ToString("F2", inv)},{r.trialTimeLimitSeconds.ToString("F2", inv)},{r.simulationTimeScale.ToString("F2", inv)},{r.fixedDeltaTime.ToString("F5", inv)},{r.predictedHealthMargin.ToString("F6", inv)},{r.actualHealthMargin.ToString("F6", inv)},{r.absolutePredictionError.ToString("F6", inv)},{r.marginWithinTolerance},{r.predictedWinnerCorrect},{r.falseSafePrediction},{r.accuracyRank},{r.flaggedForInspection},{r.validForAccuracy},\"{r.invalidReason}\",\"{r.outcome}\",{r.predictedDurationSeconds.ToString("F3", inv)},{r.durationPredictionErrorSeconds.ToString("F3", inv)},{r.predictedFirstPostKnockbackHitDelaySeconds.ToString("F3", inv)},{r.observedFirstPostKnockbackHitDelaySeconds.ToString("F3", inv)},{r.predictedEngagementReentryDelaySeconds.ToString("F3", inv)},{r.observedEngagementReentryDelaySeconds.ToString("F3", inv)},{r.predictedHitCount},{r.predictedKnockbackCount},{r.secondsToFirstAttackState.ToString("F3", inv)},{r.teamASecondsToAttackState.ToString("F3", inv)},{r.teamBSecondsToAttackState.ToString("F3", inv)},{r.secondsFromFirstAttackToDamage.ToString("F3", inv)},{r.secondsFromFirstAttackToResolution.ToString("F3", inv)},{r.teamADeathSecondsFromFirstAttack.ToString("F3", inv)},{r.teamBDeathSecondsFromFirstAttack.ToString("F3", inv)},{r.durationWithinTolerance},{r.validForDuration},{r.teamAInitialHp.ToString("F2", inv)},{r.teamBInitialHp.ToString("F2", inv)},{r.teamARemainingHp.ToString("F2", inv)},{r.teamBRemainingHp.ToString("F2", inv)},{r.teamAHitsLanded},{r.teamBHitsLanded}");
        }
        csv.AppendLine();
        csv.AppendLine("=== REACTIVE EVENT DIAGNOSTICS (one row per predicted or observed phase/event) ===");
        csv.AppendLine("CaseId,Source,EventIndex,TimeFromTrialStartSeconds,TimeFromFirstAttackSeconds,EventType,ActorSide,TargetSide,Action,ActorX,TargetX,Separation,EngagementRange,AttackHitRange,ActorMoveSpeed,TargetMoveSpeed,AttackStartupSeconds,AttackRecoverySeconds,ConfiguredCooldownSeconds,CooldownBeforeSeconds,CooldownAfterSeconds,ProjectileTravelSeconds,Damage,ActorHPBefore,ActorHPAfter,TargetHPBefore,TargetHPAfter,KnockbackAmount,TargetKnockbackMeterBefore,TargetKnockbackMeterAfter,KnockbackThreshold,KnockbackDurationSeconds,KnockbackSlideDistance,ObservedActionStateElapsedSeconds,AnimatorNormalizedTime,CooldownRemainingSeconds,AnimatorInTransition,HitboxFoundTarget");
        foreach (ReactiveTrialResult trial in reactiveTrialResults)
        {
            AppendDuelEventTraceRows(csv, trial.caseId, "Predicted", trial.predictedEventTrace, inv);
            AppendDuelEventTraceRows(csv, trial.caseId, "Observed", trial.observedEventTrace, inv);
        }
        csv.AppendLine();
        csv.AppendLine("=== REACTIVE INSPECTION NOTES ===");
        csv.AppendLine("CaseId,InspectionNotes");
        foreach (ReactiveTrialResult r in reactiveTrialResults)
            if (!string.IsNullOrWhiteSpace(r.inspectionNotes))
                csv.AppendLine($"\"{EscapeCsvValue(r.caseId)}\",\"{EscapeCsvValue(r.inspectionNotes)}\"");
        csv.AppendLine();
        csv.AppendLine("=== UNIT RESULTS ===");
        csv.AppendLine("Clan,Unit,IsSynthetic,SpawnCost,HP,Attack,CycleSeconds,DPS,StoppingRange,MoveSpeed,KBD,KBDPS,KBH,MaxTargets,MaxTargetsRatio,UtilityPower,AverageTerritoryShiftM,TerminalTerritoryShiftM,AverageCandidateAdvanceM,AverageOpponentAdvanceM,GoalDistanceM,GoalX,TimeTo25Pct,TimeTo50Pct,TimeTo75Pct,TimeToGoal,SurvivalSeconds,OpponentSurvivalSeconds,DamageDealt,DamageReceived,CandidateDeathRate,OpponentDeathRate,LegacyCombatDamage,LegacyCombatPredicted,Proactive,ProactivePredicted,PassiveGoalReached,PassiveGoalReachRate,PassiveAttackersEliminated,PassiveAttackerEliminationRate,PassiveTimeToGoal,PassiveTimeEquivalent,PassiveBaselineTimeEquivalent,PassiveIncomeGenerated,PassiveNetValue,PassiveIncrementalNetValue,PassivePredictedIncome,EmpiricalTerritoryPower,FormulaPredictedPower,FormulaError,ValueDiscrepancy,NormalizedTerminalTerritoryScore,ProactiveFixedHorizonProgressM,PassiveAdditionalDelaySeconds,PassiveBreakEvenIncomePerSecond,PassiveBreakEvenIsUpperBound,PassiveCensored,PassiveResultValid,PassivePredictedAdditionalDelaySeconds,ObjectiveTrainingProfile,ObjectiveHoldoutProfile");
        foreach (TrialResult r in results)
        {
            csv.AppendLine($"\"{r.clanName}\",\"{r.unitName}\",{r.isSynthetic},{r.spawnCost},{r.rawHP.ToString("F2",inv)},{r.rawAtk.ToString("F2",inv)},{r.rawCycleSec.ToString("F3",inv)},{r.rawDPS.ToString("F2",inv)},{r.rawRange.ToString("F2",inv)},{r.rawMove.ToString("F2",inv)},{r.rawKBD.ToString("F2",inv)},{r.rawKBDPS.ToString("F2",inv)},{r.rawKBH.ToString("F2",inv)},{r.maxTargets},{r.maxTargetsRatio.ToString("F3",inv)},{r.utilityPower.ToString("F2",inv)},{r.averageTerritoryShiftMeters.ToString("F3",inv)},{r.finalTerritoryShiftMeters.ToString("F3",inv)},{r.averageCandidateAdvanceMeters.ToString("F3",inv)},{r.averageOpponentAdvanceMeters.ToString("F3",inv)},{r.goalDistanceMeters.ToString("F3",inv)},{r.goalX.ToString("F3",inv)},{r.timeTo25PercentGoalSeconds.ToString("F3",inv)},{r.timeTo50PercentGoalSeconds.ToString("F3",inv)},{r.timeTo75PercentGoalSeconds.ToString("F3",inv)},{r.timeToGoalSeconds.ToString("F3",inv)},{r.timeSurvived.ToString("F2",inv)},{r.averageOpponentSurvivalSeconds.ToString("F2",inv)},{r.averageDamageDealt.ToString("F2",inv)},{r.averageDamageReceived.ToString("F2",inv)},{r.candidateDeathRate.ToString("F3",inv)},{r.opponentDeathRate.ToString("F3",inv)},{r.combatEffectivenessScore.ToString("F4",inv)},{r.combatPredictedEffectiveness.ToString("F4",inv)},{r.groundEffectivenessScore.ToString("F4",inv)},{r.groundPredictedEffectiveness.ToString("F4",inv)},{r.stallGoalReached},{r.stallGoalReachRate.ToString("F3",inv)},{r.stallAttackersEliminated},{r.stallAttackerEliminationRate.ToString("F3",inv)},{r.stallTimeToGoalSeconds.ToString("F3",inv)},{r.stallTimeEquivalentSeconds.ToString("F3",inv)},{r.stallBaselineTimeEquivalentSeconds.ToString("F3",inv)},{r.stallIncomeGenerated.ToString("F3",inv)},{r.stallNetValue.ToString("F3",inv)},{r.stallIncrementalNetValue.ToString("F3",inv)},{r.stallPredictedIncome.ToString("F3",inv)},{r.scaledCalculatedPower.ToString("F2",inv)},{r.formulaPredictedPower.ToString("F2",inv)},{(r.formulaPredictedPower-r.scaledCalculatedPower).ToString("F2",inv)},{(r.scaledCalculatedPower-r.spawnCost).ToString("F2",inv)},{r.compositePowerScore.ToString("F3",inv)},{r.fixedHorizonGroundProgressMeters.ToString("F3",inv)},{r.stallAdditionalDelaySeconds.ToString("F3",inv)},{r.stallBreakEvenIncomePerSecond.ToString("F3",inv)},{r.stallBreakEvenIsUpperBound},{r.stallResultCensored},{r.passiveResultValid},{r.stallPredictedAdditionalDelaySeconds.ToString("F3",inv)},{r.objectiveTrainingProfile},{r.objectiveHoldoutProfile}");
        }

        string safeFileName = string.IsNullOrWhiteSpace(diagnosticCsvFileName) ? "BalanceSimulationDiagnostics.csv" : diagnosticCsvFileName;
        if (!safeFileName.EndsWith(".csv")) safeFileName += ".csv";
        string fullPath = Path.Combine(Application.dataPath, safeFileName);
        File.WriteAllText(fullPath, csv.ToString(), Encoding.UTF8);
        WriteReactiveReplayManifest();
        Debug.Log($"<b>[BalanceSim] Exported territory-push diagnostic CSV to:</b>\n{fullPath}");
#if UNITY_EDITOR
        AssetDatabase.Refresh();
#endif
    }

    static string GetAssetPathForCsv(ScriptableStats asset)
    {
#if UNITY_EDITOR
        return asset != null ? AssetDatabase.GetAssetPath(asset) : string.Empty;
#else
        return asset != null ? asset.name : string.Empty;
#endif
    }

    static string EscapeCsvValue(string value)
    {
        return string.IsNullOrEmpty(value) ? string.Empty : value.Replace("\"", "\"\"").Replace("\r", " ").Replace("\n", " ");
    }

    static string FormatTraceFloat(float value, CultureInfo inv)
    {
        return float.IsNaN(value) ? string.Empty : value.ToString("F4", inv);
    }

    static void AppendDuelEventTraceRows(
        StringBuilder csv,
        string caseId,
        string source,
        List<ExpectedOutcomeCalculator.DuelEventTrace> traceRows,
        CultureInfo inv)
    {
        if (traceRows == null) return;
        for (int i = 0; i < traceRows.Count; i++)
        {
            ExpectedOutcomeCalculator.DuelEventTrace row = traceRows[i];
            if (row == null) continue;
            csv.AppendLine($"\"{EscapeCsvValue(caseId)}\",{source},{i},{FormatTraceFloat(row.timeFromTrialStartSeconds, inv)},{FormatTraceFloat(row.timeFromFirstAttackSeconds, inv)},\"{EscapeCsvValue(row.eventType)}\",\"{EscapeCsvValue(row.actorSide)}\",\"{EscapeCsvValue(row.targetSide)}\",\"{EscapeCsvValue(row.actionName)}\",{FormatTraceFloat(row.actorX, inv)},{FormatTraceFloat(row.targetX, inv)},{FormatTraceFloat(row.separation, inv)},{FormatTraceFloat(row.engagementRange, inv)},{FormatTraceFloat(row.attackHitRange, inv)},{FormatTraceFloat(row.actorMoveSpeed, inv)},{FormatTraceFloat(row.targetMoveSpeed, inv)},{FormatTraceFloat(row.attackStartupSeconds, inv)},{FormatTraceFloat(row.attackRecoverySeconds, inv)},{FormatTraceFloat(row.configuredCooldownSeconds, inv)},{FormatTraceFloat(row.cooldownBeforeSeconds, inv)},{FormatTraceFloat(row.cooldownAfterSeconds, inv)},{FormatTraceFloat(row.projectileTravelSeconds, inv)},{FormatTraceFloat(row.damage, inv)},{FormatTraceFloat(row.actorHpBefore, inv)},{FormatTraceFloat(row.actorHpAfter, inv)},{FormatTraceFloat(row.targetHpBefore, inv)},{FormatTraceFloat(row.targetHpAfter, inv)},{FormatTraceFloat(row.knockbackAmount, inv)},{FormatTraceFloat(row.targetKnockbackMeterBefore, inv)},{FormatTraceFloat(row.targetKnockbackMeterAfter, inv)},{FormatTraceFloat(row.knockbackThreshold, inv)},{FormatTraceFloat(row.knockbackDurationSeconds, inv)},{FormatTraceFloat(row.knockbackSlideDistance, inv)},{FormatTraceFloat(row.observedActionStateElapsedSeconds, inv)},{FormatTraceFloat(row.animatorNormalizedTime, inv)},{FormatTraceFloat(row.cooldownRemainingSeconds, inv)},{row.animatorInTransition},{row.hitboxFoundTarget}");
        }
    }

    void WriteReactiveReplayManifest()
    {
        ReactiveReplayCaseCollection collection = new ReactiveReplayCaseCollection();
        foreach (ReactiveTrialResult trial in reactiveTrialResults)
        {
            if (trial == null || !trial.flaggedForInspection || trial.isReplay || trial.teamAAsset == null || trial.teamBAsset == null) continue;
            collection.cases.Add(new ReactiveReplayCaseData
            {
                caseId = trial.caseId,
                teamAAssetPath = GetAssetPathForCsv(trial.teamAAsset),
                teamBAssetPath = GetAssetPathForCsv(trial.teamBAsset),
                repeat = trial.repeat,
                orientation = trial.orientation,
                isHeldOut = trial.isHeldOut,
                holdoutUsedForDebugging = trial.holdoutUsedForDebugging,
                startingSeparation = trial.startingSeparation,
                trialTimeLimitSeconds = trial.trialTimeLimitSeconds,
                simulationTimeScale = trial.simulationTimeScale,
                fixedDeltaTime = trial.fixedDeltaTime,
                teamAStartPosition = trial.teamAStartPosition,
                teamBStartPosition = trial.teamBStartPosition,
                randomSeed = trial.randomSeed,
                hasObservedOutcome = trial.validForAccuracy && trial.validForDuration,
                predictedHealthMargin = trial.predictedHealthMargin,
                actualHealthMargin = trial.actualHealthMargin,
                predictedDurationSeconds = trial.predictedDurationSeconds,
                predictedFirstPostKnockbackHitDelaySeconds = trial.predictedFirstPostKnockbackHitDelaySeconds,
                observedFirstPostKnockbackHitDelaySeconds = trial.observedFirstPostKnockbackHitDelaySeconds,
                predictedEngagementReentryDelaySeconds = trial.predictedEngagementReentryDelaySeconds,
                observedEngagementReentryDelaySeconds = trial.observedEngagementReentryDelaySeconds,
                predictedHitCount = trial.predictedHitCount,
                predictedKnockbackCount = trial.predictedKnockbackCount,
                durationSeconds = trial.durationSeconds,
                teamAInitialHp = trial.teamAInitialHp,
                teamBInitialHp = trial.teamBInitialHp,
                teamARemainingHp = trial.teamARemainingHp,
                teamBRemainingHp = trial.teamBRemainingHp,
                teamAHitsLanded = trial.teamAHitsLanded,
                teamBHitsLanded = trial.teamBHitsLanded,
                outcome = trial.outcome,
                inspectionNotes = trial.inspectionNotes
            });
        }
        string fileName = string.IsNullOrWhiteSpace(reactiveReplayManifestFileName)
            ? "ReactiveValidationReplayCases.json" : reactiveReplayManifestFileName;
        if (!fileName.EndsWith(".json")) fileName += ".json";
        string path = Path.Combine(Application.dataPath, fileName);
        File.WriteAllText(path, JsonUtility.ToJson(collection, true), Encoding.UTF8);
        Debug.Log("[BalanceSim] Saved flagged reactive replay cases: " + path);
    }

    string FindClanNameForUnit(ScriptableStats unit)
    {
        if (unit == null) return "Unassigned";
        if (unit == anchorUnit) return "AnchorBaseline";
        if (all_clan_stats != null)
        {
            foreach (var clan in all_clan_stats)
            {
                if (clan == null || clan.all_stats_scripts == null) continue;
                foreach (var cd in clan.all_stats_scripts)
                {
                    if (cd == unit)
                        return string.IsNullOrEmpty(clan.ClanTheme) ? clan.name : clan.ClanTheme;
                }
            }
        }
        return "ExtraUnits";
    }

    public static float EvaluateEstimatedPower(ScriptableStats unit, ScriptableStats anchor, CobbDouglasElasticities e, float anchorCost)
    {
        if (unit == null || anchor == null) return 0f;

        var uProf = PowerMath.GetProfile(unit);
        var aProf = PowerMath.GetProfile(anchor);

        float uFreq = 1f / Mathf.Max(GetEffectiveCombatCycleSeconds(unit), 0.05f);
        float aFreq = 1f / Mathf.Max(GetEffectiveCombatCycleSeconds(anchor), 0.05f);

        float uDPS = Mathf.Max(uProf.Atk * uFreq, 0.01f);
        float aDPS = Mathf.Max(aProf.Atk * aFreq, 0.01f);

        float hpRatio    = Mathf.Max(uProf.HP / Mathf.Max(aProf.HP, 1f), 0.05f);
        float dpsRatio   = Mathf.Max(uDPS / aDPS, 0.05f);
        float rangeRatio = Mathf.Max(GetTrueStoppingRange(unit) / Mathf.Max(GetTrueStoppingRange(anchor), 0.1f), 0.05f);
        float moveRatio  = Mathf.Max(uProf.Move / Mathf.Max(aProf.Move, 0.1f), 0.05f);
        float kbdRatio   = ComputeBufferedKbdRatio(uProf.KBD, uProf.KBD * uFreq, aProf.KBD, aProf.KBD * aFreq);
        float kbhRatio   = Mathf.Max(uProf.KBH / Mathf.Max(aProf.KBH, 1f), 0.05f);

        float scale = e.scaleConstant > 0.001f ? e.scaleConstant : 1.0f;
        float eHP   = e.e_Health > 0f ? e.e_Health : 0.8f;
        float eDPS  = e.e_DPS > 0f ? e.e_DPS : 1.0f;
        float eRng  = e.e_Range;
        float eMove = e.e_MoveSpeed;
        float eKBD  = e.e_KBD;
        float eKBH  = e.e_KBH;

        float powerRatio = scale
                         * Mathf.Pow(hpRatio, eHP)
                         * Mathf.Pow(dpsRatio, eDPS)
                         * Mathf.Pow(rangeRatio, eRng)
                         * Mathf.Pow(moveRatio, eMove)
                         * Mathf.Pow(kbdRatio, eKBD)
                         * Mathf.Pow(kbhRatio, eKBH);

        float utility = PowerMath.GetUtilityPower(unit);
        return (powerRatio * anchorCost) + utility;
    }

    [ContextMenu("Recalculate & Save All ScriptableStats Assets")]
    public void UpdateAllScriptableStatsAndClans()
    {
        AutoWireReferences();
        float anchorCostScale = GetEffectiveAnchorCostScale();

        Dictionary<ScriptableStats, TrialResult> simLookup = new Dictionary<ScriptableStats, TrialResult>();
        foreach (var r in results)
        {
            if (r.statsAsset != null && !r.isSynthetic)
                simLookup[r.statsAsset] = r;
        }

        List<ScriptableStats> allUnits = GatherAllRosterUnits();
        if (anchorUnit != null && !allUnits.Contains(anchorUnit))
            allUnits.Add(anchorUnit);

        int updatedCount = 0;

        foreach (ScriptableStats s in allUnits)
        {
            if (s == null) continue;

            if (simLookup.TryGetValue(s, out TrialResult simResult))
            {
                s._CalculatedPower = simResult.formulaPredictedPower;
            }
            else
            {
                s._CalculatedPower = EvaluateEstimatedPower(s, anchorUnit, elasticities, anchorCostScale);
            }

            s._ValueDiscrepancy = s._CalculatedPower - s._spawnCost;
            s.Level_Total = s._CalculatedPower;
            s.Level_Discrepancy = s._ValueDiscrepancy;

#if UNITY_EDITOR
            EditorUtility.SetDirty(s);
#endif
            updatedCount++;
        }

        if (all_clan_stats != null)
        {
            foreach (ClanStats clan in all_clan_stats)
            {
                if (clan == null || clan.all_stats_scripts == null) continue;

                float tLevel = 0f, tMove = 0f, tKBD = 0f, tAtk = 0f, tCooldown = 0f, tHP = 0f, tKBH = 0f, tRng = 0f;
                int validCount = 0;
                clan.UnitValueDiscrepancies = new float[clan.all_stats_scripts.Length];

                for (int i = 0; i < clan.all_stats_scripts.Length; i++)
                {
                    var cd = clan.all_stats_scripts[i];
                    if (cd == null) continue;

                    ScriptableStats s = cd;
                    validCount++;
                    clan.UnitValueDiscrepancies[i] = s._ValueDiscrepancy;
                    tLevel += s._CalculatedPower;

                    var prof = PowerMath.GetProfile(s);
                    tMove     += prof.Move;
                    tKBD      += prof.KBD;
                    tAtk      += prof.Atk;
                    tCooldown += GetEffectiveCombatCycleSeconds(s);
                    tHP       += prof.HP;
                    tKBH      += prof.KBH;
                    tRng      += GetTrueStoppingRange(s);
                }

                int div = Mathf.Max(1, validCount);
                clan.TotalLevel  = tLevel;
                clan.AvgMove     = tMove / div;
                clan.AvgKB_Dmg   = tKBD / div;
                clan.AvgAtk_Dmg  = tAtk / div;
                clan.AvgCooldown = tCooldown / div;
                clan.AvgHP       = tHP / div;
                clan.AvgKB_HP    = tKBH / div;
                clan.AvgRange    = tRng / div;

#if UNITY_EDITOR
                EditorUtility.SetDirty(clan);
#endif
            }
        }

#if UNITY_EDITOR
        AssetDatabase.SaveAssets();
#endif
        Debug.Log($"<b>[BalanceSim] Updated & Saved {updatedCount} ScriptableStats using Cobb-Douglas Elasticities!</b>");
    }


    IEnumerator RunSingleStallTrial(ScriptableStats defender, bool reverseSides, System.Action<StallTrialSample> onComplete)
    {
        StallTrialSample result = new StallTrialSample
        {
            goalDistanceMeters = Mathf.Abs(alliedSpawner.transform.position.x - enemySpawner.transform.position.x),
            goalX = (reverseSides ? alliedSpawner : enemySpawner).transform.position.x
        };
        int orientationIndex = reverseSides ? 1 : 0;
        float baselineTime = _stallBaselineTimeByOrientation[orientationIndex];
        bool baselineReached = _stallBaselineReachedByOrientation[orientationIndex];
        if (baselineTime < 0f)
        {
            yield return StartCoroutine(RunStallSegment(null, reverseSides, (t, reached, eliminated) =>
            {
                baselineTime = reached ? t : stallTrialDurationSeconds;
                baselineReached = reached;
            }));
            _stallBaselineTimeByOrientation[orientationIndex] = baselineTime;
            _stallBaselineReachedByOrientation[orientationIndex] = baselineReached;
        }
        if (!baselineReached)
        {
            Debug.LogWarning("[BalanceSim] Stall baseline did not reach the goal. Increase duration or adjust attacker path; break-even results cannot be considered valid.", this);
        }
        bool goalReached = false;
        bool attackersEliminated = false;
        float defendedTime = 0f;
        yield return StartCoroutine(RunStallSegment(defender, reverseSides, (t, reached, eliminated) =>
        {
            defendedTime = t;
            goalReached = reached;
            attackersEliminated = eliminated;
        }));
        result.timeToGoalSeconds = goalReached ? defendedTime : -1f;
        result.timeEquivalentSeconds = goalReached ? defendedTime : stallTrialDurationSeconds;
        result.baselineTimeEquivalentSeconds = baselineTime;
        result.goalReached = goalReached;
        result.attackersEliminated = attackersEliminated;
        result.resultCensored = !goalReached;
        result.baselineReached = baselineReached;
        onComplete?.Invoke(result);
    }

    IEnumerator RunStallSegment(ScriptableStats defender, bool reverseSides, System.Action<float, bool, bool> completed)
    {
        bool reached = false;
        bool eliminated = false;
        float elapsed = 0f;
        CleanupTrialObjects();
        yield return new WaitForFixedUpdate();
        SpawnObjects defenderSpawner = reverseSides ? alliedSpawner : enemySpawner;
        SpawnObjects attackerSpawner = reverseSides ? enemySpawner : alliedSpawner;
        float forward = Mathf.Sign(defenderSpawner.transform.position.x - attackerSpawner.transform.position.x);
        if (forward == 0f) forward = reverseSides ? -1f : 1f;
        float goalDistance = Mathf.Abs(defenderSpawner.transform.position.x - attackerSpawner.transform.position.x);

        if (defender != null)
        {
            GameObject defenderGo = defenderSpawner.SpawnCPU(defender);
            if (defenderGo == null)
            {
                Debug.LogError("[BalanceSim] Stall defender spawn failed.", this);
                CleanupTrialObjects(); completed?.Invoke(0f, false, false); yield break;
            }
            _activeSpawnedObjects.Add(defenderGo);
            defenderGo.transform.position = defenderSpawner.transform.position;
            // The defender starts at the goal and must face/move toward the incoming stream.
            // CPU movement travels opposite transform.right, so this is the forward sign.
            FaceToward(defenderGo, forward);
        }

        int count = Mathf.Max(1, stallIncomingAnchorCount);
        float interval = Mathf.Max(0f, stallWaveIntervalSeconds);
        List<GameObject> attackers = new List<GameObject>(count);
        List<Stats> attackerStats = new List<Stats>(count);
        int spawned = 0;

        // Same deterministic schedule in the baseline and defended trials. Keep the scene alive
        // between waves, even when the defender has eliminated all currently active attackers.
        while (elapsed < stallTrialDurationSeconds)
        {
            while (spawned < count && elapsed + 0.0001f >= spawned * interval)
            {
                GameObject attacker = attackerSpawner.SpawnCPU(anchorUnit);
                if (attacker == null)
                {
                    Debug.LogError("[BalanceSim] Stall attacker spawn failed.", this);
                    CleanupTrialObjects(); completed?.Invoke(0f, false, false); yield break;
                }
                _activeSpawnedObjects.Add(attacker);
                Vector3 pos = attackerSpawner.transform.position;
                pos.y += (spawned % 2 == 0 ? 1f : -1f) * ((spawned + 1) / 2) * stallIncomingSpacing;
                attacker.transform.position = pos;
                // CPU movement travels opposite transform.right, so orient the spawned
                // attackers opposite their desired travel direction.
                FaceToward(attacker, -forward);
                attackers.Add(attacker);
                Stats stats = attacker.GetComponent<Stats>();
                if (stats == null)
                {
                    Debug.LogError("[BalanceSim] Stall attacker lacks Stats.", this);
                    CleanupTrialObjects(); completed?.Invoke(0f, false, false); yield break;
                }
                attackerStats.Add(stats);
                spawned++;
                Physics2D.SyncTransforms();
            }
            yield return new WaitForFixedUpdate();
            elapsed += Time.fixedDeltaTime;
            bool anyAlive = false;
            for (int i = 0; i < attackers.Count; i++)
            {
                GameObject go = attackers[i]; Stats stats = attackerStats[i];
                if (go == null || stats == null || stats._IsDead || stats._CurrentHealth <= 0f) continue;
                anyAlive = true;
                float progress = (go.transform.position.x - attackerSpawner.transform.position.x) * forward;
                if (progress >= goalDistance - stallGoalTolerance)
                {
                    reached = true;
                    break;
                }
            }
            if (reached) break;
            if (spawned >= count && !anyAlive)
            {
                eliminated = true;
                break;
            }
        }
        CleanupTrialObjects();
        completed?.Invoke(elapsed, reached, eliminated);
    }

    static void FaceToward(GameObject go, float directionSign)
    {
        if (go == null) return;
        if (go.transform.right.x * directionSign < 0f)
            go.transform.rotation = Quaternion.Euler(0f, 180f, 0f) * go.transform.rotation;
    }

    float AverageStallSamples(List<StallTrialSample> samples, System.Func<StallTrialSample, float> selector)
    {
        if (samples == null || samples.Count == 0) return 0f;
        float sum = 0f;
        foreach (StallTrialSample sample in samples) sum += selector(sample);
        return sum / samples.Count;
    }

    int CountStallSamples(List<StallTrialSample> samples, System.Func<StallTrialSample, bool> selector)
    {
        int count = 0;
        if (samples != null) foreach (StallTrialSample sample in samples) if (selector(sample)) count++;
        return count;
    }

    float AverageReachedStallTime(List<StallTrialSample> samples)
    {
        float sum = 0f; int count = 0;
        if (samples != null) foreach (StallTrialSample sample in samples) if (sample.goalReached) { sum += sample.timeToGoalSeconds; count++; }
        return count > 0 ? sum / count : -1f;
    }

    float AverageReachedTime(List<TrialSample> samples, System.Func<TrialSample, float> selector)
    {
        float sum = 0f; int count = 0;
        if (samples != null) foreach (TrialSample sample in samples) { float t = selector(sample); if (t >= 0f) { sum += t; count++; } }
        return count > 0 ? sum / count : -1f;
    }

    CobbDouglasElasticities FitObjectiveElasticities(System.Func<TrialResult, float> scoreSelector, string label, out float rawMovementCoefficient, System.Func<TrialResult, bool> validitySelector = null)
    {
        rawMovementCoefficient = 0f;
        var training = new List<TrialResult>();
        foreach (TrialResult r in results)
            if (r.objectiveTrainingProfile && (validitySelector == null || validitySelector(r)) && scoreSelector(r) > 0.05f) training.Add(r);
        const int p = 7;
        if (training.Count < p)
        {
            Debug.LogWarning("[BalanceSim] Not enough positive samples to fit " + label + " model (" + training.Count + "/" + p + ").");
            return default;
        }
        double[,] x = new double[training.Count, p];
        double[] y = new double[training.Count];
        for (int i = 0; i < training.Count; i++)
        {
            TrialResult r = training[i];
            x[i, 0] = 1.0;
            x[i, 1] = System.Math.Log(System.Math.Max(r.hpRatio, 0.05f));
            x[i, 2] = System.Math.Log(System.Math.Max(r.dpsRatio, 0.05f));
            x[i, 3] = System.Math.Log(System.Math.Max(r.rangeRatio, 0.05f));
            x[i, 4] = System.Math.Log(System.Math.Max(r.moveRatio, 0.05f));
            x[i, 5] = System.Math.Log(System.Math.Max(r.kbdRatio, 0.05f));
            x[i, 6] = System.Math.Log(System.Math.Max(r.kbhRatio, 0.05f));
            y[i] = System.Math.Log(System.Math.Max(scoreSelector(r), 0.05f));
        }
        double[,] xtx = new double[p, p]; double[] xty = new double[p];
        for (int j = 0; j < p; j++)
        {
            for (int k = 0; k < p; k++)
            {
                double sum = 0d;
                for (int i = 0; i < training.Count; i++) sum += x[i, j] * x[i, k];
                if (j == k && j > 0) sum += 0.15d;
                xtx[j, k] = sum;
            }
            for (int i = 0; i < training.Count; i++) xty[j] += x[i, j] * y[i];
        }
        double[] beta = GaussianElimination(xtx, xty, p);
        rawMovementCoefficient = (float)beta[4];
        float[] exponents = new float[p - 1];
        // Permit negative observed contributions instead of forcing every stat to look beneficial.
        // The raw coefficient is also exported so boundary effects remain visible.
        for (int j = 1; j < p; j++) exponents[j - 1] = Mathf.Clamp((float)beta[j], -2.5f, 2.5f);
        CobbDouglasElasticities model = new CobbDouglasElasticities
        {
            scaleConstant = Mathf.Clamp(Mathf.Exp((float)beta[0]), 0.01f, 1000f),
            e_Health = exponents[0], e_DPS = exponents[1], e_Range = exponents[2],
            e_MoveSpeed = exponents[3], e_KBD = exponents[4], e_KBH = exponents[5],
            e_MaxTargets = 0f
        };
        double mean = 0d; foreach (double value in y) mean += value; mean /= y.Length;
        double ssTot = 0d, ssRes = 0d;
        for (int i = 0; i < y.Length; i++)
        {
            double prediction = System.Math.Log(System.Math.Max(PredictObjective(model, training[i]), 0.05f));
            ssRes += (y[i] - prediction) * (y[i] - prediction);
            ssTot += (y[i] - mean) * (y[i] - mean);
        }
        model.rSquared = ssTot > 1e-8 ? (float)(1d - ssRes / ssTot) : 0f;
        return model;
    }

    float CalculateObjectiveValidationRSquared(System.Func<TrialResult, float> selector, CobbDouglasElasticities model, bool syntheticHoldout, System.Func<TrialResult, bool> validitySelector = null)
    {
        var validation = new List<TrialResult>();
        foreach (TrialResult r in results)
            if ((validitySelector == null || validitySelector(r))
                && (syntheticHoldout ? r.objectiveHoldoutProfile : (!r.isSynthetic && r.statsAsset != null && r.statsAsset != anchorUnit))
                && selector(r) > 0.05f) validation.Add(r);
        if (validation.Count < 3) return -999f; // Insufficient independent data.
        double mean = 0d;
        foreach (TrialResult r in validation) mean += System.Math.Log(System.Math.Max(selector(r), 0.05f));
        mean /= validation.Count;
        double ssTot = 0d, ssRes = 0d;
        foreach (TrialResult r in validation)
        {
            double observed = System.Math.Log(System.Math.Max(selector(r), 0.05f));
            double predicted = System.Math.Log(System.Math.Max(PredictObjective(model, r), 0.05f));
            ssTot += (observed - mean) * (observed - mean);
            ssRes += (observed - predicted) * (observed - predicted);
        }
        return ssTot > 1e-8 ? (float)(1d - ssRes / ssTot) : -999f; // Undefined: no observed variance.
    }

    static float PredictObjective(CobbDouglasElasticities e, TrialResult r)
    {
        if (e.scaleConstant <= 0f) return 0f;
        return e.scaleConstant
            * Mathf.Pow(Mathf.Max(r.hpRatio, 0.05f), e.e_Health)
            * Mathf.Pow(Mathf.Max(r.dpsRatio, 0.05f), e.e_DPS)
            * Mathf.Pow(Mathf.Max(r.rangeRatio, 0.05f), e.e_Range)
            * Mathf.Pow(Mathf.Max(r.moveRatio, 0.05f), e.e_MoveSpeed)
            * Mathf.Pow(Mathf.Max(r.kbdRatio, 0.05f), e.e_KBD)
            * Mathf.Pow(Mathf.Max(r.kbhRatio, 0.05f), e.e_KBH);
    }

    static void AppendElasticitiesCsv(StringBuilder csv, string label, CobbDouglasElasticities e, CultureInfo culture)
    {
        csv.AppendLine();
        csv.AppendLine("=== " + label + " OBJECTIVE MODEL ELASTICITIES ===");
        csv.AppendLine("Parameter,Value");
        csv.AppendLine("ScaleConstant," + e.scaleConstant.ToString("F6", culture));
        csv.AppendLine("e_Health," + e.e_Health.ToString("F6", culture));
        csv.AppendLine("e_DPS," + e.e_DPS.ToString("F6", culture));
        csv.AppendLine("e_Range," + e.e_Range.ToString("F6", culture));
        csv.AppendLine("e_MoveSpeed," + e.e_MoveSpeed.ToString("F6", culture));
        csv.AppendLine("e_KBD," + e.e_KBD.ToString("F6", culture));
        csv.AppendLine("e_KBH," + e.e_KBH.ToString("F6", culture));
        csv.AppendLine("e_MaxTargets," + e.e_MaxTargets.ToString("F6", culture));
        csv.AppendLine("R_Squared," + e.rSquared.ToString("F6", culture));
    }

    void SolveCobbDouglasRegression()
    {
        List<TrialResult> trainingResults = new List<TrialResult>();
        foreach (TrialResult result in results)
        {
            if (result.statsAsset != anchorUnit && result.averageDamageDealt > 0.1f)
                trainingResults.Add(result);
        }

        int n = trainingResults.Count;
        const int p = 7;
        if (n < 7) return;

        double[,] X = new double[n, p];
        double[] Y = new double[n];

        for (int i = 0; i < n; i++)
        {
            TrialResult r = trainingResults[i];
            X[i, 0] = 1.0;
            X[i, 1] = System.Math.Log(System.Math.Max(r.hpRatio, 0.05));
            X[i, 2] = System.Math.Log(System.Math.Max(r.dpsRatio, 0.05));
            X[i, 3] = System.Math.Log(System.Math.Max(r.rangeRatio, 0.05));
            X[i, 4] = System.Math.Log(System.Math.Max(r.moveRatio, 0.05));
            X[i, 5] = System.Math.Log(System.Math.Max(r.kbdRatio, 0.25));
            X[i, 6] = System.Math.Log(System.Math.Max(r.kbhRatio, 0.05));

            Y[i] = System.Math.Log(System.Math.Max(r.compositePowerScore, 0.02));
        }

        double[,] XtX = new double[p, p];
        double[] XtY = new double[p];
        for (int j = 0; j < p; j++)
        {
            for (int k = 0; k < p; k++)
            {
                double sum = 0;
                for (int i = 0; i < n; i++) sum += X[i, j] * X[i, k];
                if (j == k && j > 0) sum += 0.15;
                XtX[j, k] = sum;
            }
            for (int i = 0; i < n; i++) XtY[j] += X[i, j] * Y[i];
        }

        double[] beta = GaussianElimination(XtX, XtY, p);
        float solvedInterceptScale = Mathf.Clamp(Mathf.Exp((float)beta[0]), 0.35f, 3.0f);
        float eHP    = Mathf.Clamp((float)beta[1], 0.10f, 2.5f);
        float eDPS   = Mathf.Clamp((float)beta[2], 0.10f, 2.5f);
        float eRange = Mathf.Clamp((float)beta[3], 0.05f, 2.5f);
        float eMove  = Mathf.Clamp((float)beta[4], 0.10f, 1.5f);
        float eKBD   = Mathf.Clamp((float)beta[5], 0.05f, 2.0f);
        float eKBH   = Mathf.Clamp((float)beta[6], 0.05f, 1.5f);

        float anchorCostScale = GetEffectiveAnchorCostScale();
        for (int i = 0; i < results.Count; i++)
        {
            TrialResult r = results[i];
            if (r.statsAsset != anchorUnit)
            {
                r.compositePowerScore /= solvedInterceptScale;
                r.scaledCalculatedPower = (r.compositePowerScore * anchorCostScale) + r.utilityPower;
                results[i] = r;
            }
        }

        double meanY = 0;
        for (int i = 0; i < n; i++) meanY += Y[i];
        meanY /= n;
        double ssTot = 0, ssRes = 0;
        for (int i = 0; i < n; i++)
        {
            double prediction = System.Math.Log(solvedInterceptScale)
                              + X[i, 1] * eHP
                              + X[i, 2] * eDPS
                              + X[i, 3] * eRange
                              + X[i, 4] * eMove
                              + X[i, 5] * eKBD
                              + X[i, 6] * eKBH;
            ssRes += (Y[i] - prediction) * (Y[i] - prediction);
            ssTot += (Y[i] - meanY) * (Y[i] - meanY);
        }
        float r2 = ssTot > 1e-6 ? (float)System.Math.Max(0.0, 1.0 - ssRes / ssTot) : 1f;

        elasticities = new CobbDouglasElasticities
        {
            scaleConstant = 1.0f,
            e_Health      = eHP,
            e_DPS         = eDPS,
            e_Range       = eRange,
            e_MoveSpeed   = eMove,
            e_KBD         = eKBD,
            e_KBH         = eKBH,
            e_MaxTargets  = 0f,
            rSquared      = r2
        };
#if UNITY_EDITOR
        if (balanceConfig != null && (saveFittedModelsToBalanceConfig || autoUpdateScriptableStats))
        {
            balanceConfig.anchorUnit = anchorUnit;
            balanceConfig.anchorCost = anchorCostScale;
            balanceConfig.elasticities = elasticities;
            EditorUtility.SetDirty(balanceConfig);
            AssetDatabase.SaveAssets();
        }
#endif
    }

    double[] GaussianElimination(double[,] A, double[] b, int n)
    {
        double[] x = new double[n];
        for (int i = 0; i < n; i++)
        {
            int maxRow = i;
            for (int k = i + 1; k < n; k++)
                if (System.Math.Abs(A[k, i]) > System.Math.Abs(A[maxRow, i])) maxRow = k;

            for (int k = i; k < n; k++) { double tmp = A[maxRow, k]; A[maxRow, k] = A[i, k]; A[i, k] = tmp; }
            double tmpB = b[maxRow]; b[maxRow] = b[i]; b[i] = tmpB;

            if (System.Math.Abs(A[i, i]) < 1e-12) continue;

            for (int k = i + 1; k < n; k++)
            {
                double factor = A[k, i] / A[i, i];
                b[k] -= factor * b[i];
                for (int j = i; j < n; j++) A[k, j] -= factor * A[i, j];
            }
        }

        for (int i = n - 1; i >= 0; i--)
        {
            if (System.Math.Abs(A[i, i]) < 1e-12) { x[i] = 0; continue; }
            double sum = b[i];
            for (int j = i + 1; j < n; j++) sum -= A[i, j] * x[j];
            x[i] = sum / A[i, i];
        }
        return x;
    }

    List<ScriptableStats> GatherAllRosterUnits()
    {
        List<ScriptableStats> list = new List<ScriptableStats>();
        if (all_clan_stats != null)
        {
            foreach (var clan in all_clan_stats)
            {
                if (clan == null || clan.all_stats_scripts == null) continue;
                foreach (var cd in clan.all_stats_scripts)
                {
                    if (cd != null && !list.Contains(cd))
                        list.Add(cd);
                }
            }
        }

        if (extraUnitsToTest != null)
        {
            foreach (var u in extraUnitsToTest)
            {
                if (u != null && !list.Contains(u)) list.Add(u);
            }
        }
        return list;
    }

    float GetEffectiveAnchorCostScale()
    {
        if (costPerAnchorEquivalent > 0f) return costPerAnchorEquivalent;
        if (anchorUnit != null && anchorUnit._spawnCost > 0) return anchorUnit._spawnCost;
        return 1f;
    }

    float GetOutlierResistantAverage(List<float> values)
    {
        if (values == null || values.Count == 0) return 0f;
        if (values.Count == 1) return values[0];

        values.Sort();

        if (values.Count == 2) return (values[0] + values[1]) * 0.5f;

        if (values.Count <= 4)
        {
            int mid = values.Count / 2;
            return (values.Count % 2 != 0) ? values[mid] : (values[mid - 1] + values[mid]) * 0.5f;
        }

        float sum = 0f;
        for (int i = 1; i < values.Count - 1; i++) sum += values[i];
        return sum / (values.Count - 2);
    }

    IEnumerator RunSingleTrial(ScriptableStats testUnit, bool reverseSides, System.Action<TrialSample> onComplete)
    {
        CleanupTrialObjects();
        yield return new WaitForFixedUpdate();

        SpawnObjects subjectSpawner = reverseSides ? enemySpawner : alliedSpawner;
        SpawnObjects opponentSpawner = reverseSides ? alliedSpawner : enemySpawner;
        float forwardSign = Mathf.Sign(opponentSpawner.transform.position.x - subjectSpawner.transform.position.x);
        if (forwardSign == 0f) forwardSign = reverseSides ? -1f : 1f;

        float maximumReach = Mathf.Max(GetMaximumHostileActionReach(testUnit), GetMaximumHostileActionReach(anchorUnit));
        float minimumSeparation = Mathf.Max(2f, maximumReach + Mathf.Max(0.5f, spawnDistanceMargin));

        float CalculateNextWaveDistance()
        {
            bool useFar = RandomRange(0f, 1f) < Mathf.Clamp01(farSpawnTrialChance);
            float jitter = RandomRange(-anchorSpawnDistanceJitterMeters, anchorSpawnDistanceJitterMeters);
            float baseDist = Mathf.Max(minimumSeparation, waveReinforcementDistanceMeters + jitter);
            if (useFar) baseDist += Mathf.Max(0f, farSpawnExtraMeters);
            return baseDist;
        }

        float initialSeparation = CalculateNextWaveDistance();
        float midpointX = (alliedSpawner.transform.position.x + enemySpawner.transform.position.x) * 0.5f;
        Vector3 subjectStart = new Vector3(
            midpointX - forwardSign * initialSeparation * 0.5f,
            subjectSpawner.transform.position.y,
            subjectSpawner.transform.position.z);

        GameObject subjectGO = subjectSpawner.SpawnCPU(testUnit);
        if (subjectGO == null)
        {
            CleanupTrialObjects();
            onComplete?.Invoke(default);
            yield break;
        }

        _activeSpawnedObjects.Add(subjectGO);
        subjectGO.transform.position = subjectStart;
        Physics2D.SyncTransforms();

        Stats subjectStats = subjectGO.GetComponent<Stats>();
        if (subjectStats == null)
        {
            CleanupTrialObjects();
            onComplete?.Invoke(default);
            yield break;
        }

        Vector3 subjectInitial = subjectStart;
        float elapsed = 0f;
        float territoryIntegral = 0f;
        float fixedHorizonProgressIntegral = 0f;
        float candidateAdvance = 0f;
        float opponentAdvance = 0f;
        float effectiveDamageDealt = 0f;
        float damageReceived = 0f;
        float subjectMaxHP = Mathf.Max(1f, subjectStats._MaxHealth);
        float previousSubjectHP = Mathf.Max(0f, subjectStats._CurrentHealth);
        float goalDistance = Mathf.Max(0f, (opponentSpawner.transform.position.x - subjectStart.x) * forwardSign);
        float timeTo25 = -1f, timeTo50 = -1f, timeTo75 = -1f, timeToGoal = -1f;

        float spawnDelay = RandomRange(0f, Mathf.Max(0f, anchorSpawnDelayJitterSeconds));
        while (elapsed < spawnDelay && elapsed < maxTrialDuration)
        {
            yield return new WaitForFixedUpdate();
            float dt = Time.fixedDeltaTime;
            elapsed += dt;
            if (subjectGO == null || subjectStats == null || subjectStats._IsDead) break;
            candidateAdvance = (subjectGO.transform.position.x - subjectInitial.x) * forwardSign;
            territoryIntegral += candidateAdvance * dt;
            fixedHorizonProgressIntegral += Mathf.Clamp(candidateAdvance, 0f, goalDistance) * dt;
        }

        int anchorsSpawned = 0;
        int anchorsDefeated = 0;
        GameObject currentOpponentGO = null;
        Stats currentOpponentStats = null;
        Vector3 currentOpponentSpawnPos = subjectStart;
        float previousOpponentHP = 0f;
        float firstOpponentSurvivalSec = 0f;
        float currentWaveSpawnTime = elapsed;
        float marchTimerUntilNextWave = -1f;
        bool gauntletCleared = false;
        // Preserve the original gauntlet's terminal snapshot for legacy scoring.
        // Continue the simulation afterward only to measure objective ground progress.
        float legacyElapsedAtClear = -1f;
        float legacyTerritoryIntegralAtClear = 0f;
        float legacyAdvanceAtClear = 0f;

        void SpawnNextAnchorWave(float distanceAhead)
        {
            if (subjectGO == null) return;
            currentOpponentSpawnPos = new Vector3(
                subjectGO.transform.position.x + forwardSign * distanceAhead,
                opponentSpawner.transform.position.y,
                opponentSpawner.transform.position.z);

            currentOpponentGO = opponentSpawner.SpawnCPU(anchorUnit);
            if (currentOpponentGO == null) return;

            _activeSpawnedObjects.Add(currentOpponentGO);
            currentOpponentGO.transform.position = currentOpponentSpawnPos;
            Physics2D.SyncTransforms();

            currentOpponentStats = currentOpponentGO.GetComponent<Stats>();
            if (currentOpponentStats != null)
            {
                float escalation = 1f + (anchorsSpawned * Mathf.Max(0f, waveEscalationPerWave));
                float hpMult  = escalation * (1f + RandomRange(-anchorStatJitterFraction, anchorStatJitterFraction));
                float kbhMult = escalation * (1f + RandomRange(-anchorStatJitterFraction, anchorStatJitterFraction));
                float kbdMult = escalation * (1f + RandomRange(-anchorStatJitterFraction, anchorStatJitterFraction));
                float atkMult = escalation;

                float jitteredHP = Mathf.Max(5f, anchorUnit._MaxHealth * hpMult);
                currentOpponentStats._MaxHealth = Mathf.RoundToInt(jitteredHP);
                currentOpponentStats._CurrentHealth = jitteredHP;
                currentOpponentStats._AttackDamage = Mathf.Max(1, Mathf.RoundToInt(anchorUnit._AttackDamage * atkMult));
                currentOpponentStats._KnockBackMaxHealth = Mathf.Max(2f, anchorUnit._KnockBackMaxHealth * kbhMult);
                currentOpponentStats._KnockBackHealth = currentOpponentStats._KnockBackMaxHealth;
                currentOpponentStats._KnockBackDamage = Mathf.Max(1f, anchorUnit._KnockBackDamage * kbdMult);
                previousOpponentHP = jitteredHP;
            }
            anchorsSpawned++;
            currentWaveSpawnTime = elapsed;
        }

        SpawnNextAnchorWave(initialSeparation);

        float candidateSingleHitDamage = Mathf.Max(0f, PowerMath.GetProfile(testUnit).Atk);

        while (elapsed < maxTrialDuration)
        {
            yield return new WaitForFixedUpdate();
            float dt = Time.fixedDeltaTime;
            elapsed += dt;

            if (subjectStats != null)
            {
                float hp = Mathf.Max(0f, subjectStats._CurrentHealth);
                if (hp < previousSubjectHP) damageReceived += previousSubjectHP - hp;
                previousSubjectHP = hp;
            }

            if (currentOpponentStats != null)
            {
                float hp = Mathf.Max(0f, currentOpponentStats._CurrentHealth);
                if (hp < previousOpponentHP)
                {
                    float actualDrop = previousOpponentHP - hp;
                    if (hp <= 0f && candidateSingleHitDamage > actualDrop)
                    {
                        float overkill = candidateSingleHitDamage - actualDrop;
                        effectiveDamageDealt += actualDrop + (overkill * 0.5f);
                    }
                    else
                    {
                        effectiveDamageDealt += actualDrop;
                    }
                    previousOpponentHP = hp;
                }
            }

            if (subjectGO != null)
            {
                candidateAdvance = (subjectGO.transform.position.x - subjectInitial.x) * forwardSign;
                if (goalDistance > 0f)
                {
                    float fraction = candidateAdvance / goalDistance;
                    if (timeTo25 < 0f && fraction >= 0.25f) timeTo25 = elapsed;
                    if (timeTo50 < 0f && fraction >= 0.50f) timeTo50 = elapsed;
                    if (timeTo75 < 0f && fraction >= 0.75f) timeTo75 = elapsed;
                    if (timeToGoal < 0f && fraction >= 1f) timeToGoal = elapsed;
                }
            }

            if (currentOpponentGO != null)
                opponentAdvance = (currentOpponentGO.transform.position.x - currentOpponentSpawnPos.x) * forwardSign;

            territoryIntegral += candidateAdvance * dt;
            if (subjectStats != null && !subjectStats._IsDead && subjectStats._CurrentHealth > 0f)
                fixedHorizonProgressIntegral += Mathf.Clamp(candidateAdvance, 0f, goalDistance) * dt;

            bool subjectDead = subjectGO == null || subjectStats == null || subjectStats._IsDead;
            if (subjectDead) break;

            if (gauntletCleared)
                continue; // Continue measuring natural forward progress until full horizon.
            if (marchTimerUntilNextWave > 0f)
            {
                marchTimerUntilNextWave -= dt;
                if (marchTimerUntilNextWave <= 0f)
                {
                    marchTimerUntilNextWave = -1f;
                    SpawnNextAnchorWave(CalculateNextWaveDistance());
                }
                continue;
            }

            bool opponentDead = currentOpponentGO == null || currentOpponentStats == null || currentOpponentStats._IsDead;
            if (opponentDead)
            {
                anchorsDefeated++;
                if (anchorsDefeated == 1)
                    firstOpponentSurvivalSec = Mathf.Max(0f, elapsed - currentWaveSpawnTime);

                if (anchorsSpawned >= maxAnchorsPerTrial)
                {
                    gauntletCleared = true;
                    legacyElapsedAtClear = elapsed;
                    legacyTerritoryIntegralAtClear = territoryIntegral;
                    legacyAdvanceAtClear = candidateAdvance;
                    continue;
                }

                marchTimerUntilNextWave = Mathf.Max(0.1f, interWaveMarchSeconds);
            }
        }

        bool candidateDiedFinal = subjectGO == null || subjectStats == null || subjectStats._IsDead;
        // The coroutine now samples actual travel after the final Anchor wave, rather than
        // extrapolating a terminal position the unit might have left behind.
        float remainingHpRatio = (!candidateDiedFinal && subjectStats != null)
            ? Mathf.Clamp01(subjectStats._CurrentHealth / subjectMaxHP)
            : 0f;

        if (firstOpponentSurvivalSec <= 0f)
            firstOpponentSurvivalSec = elapsed;

        float legacyDuration = legacyElapsedAtClear >= 0f ? legacyElapsedAtClear : elapsed;
        float legacyTerritory = legacyElapsedAtClear >= 0f ? legacyTerritoryIntegralAtClear : territoryIntegral;
        float legacyAdvance = legacyElapsedAtClear >= 0f ? legacyAdvanceAtClear : candidateAdvance;
        TrialSample sample = new TrialSample
        {
            averageTerritoryShiftMeters = legacyDuration > 0f ? legacyTerritory / legacyDuration : legacyAdvance,
            fixedHorizonGroundProgressMeters = fixedHorizonProgressIntegral / Mathf.Max(0.01f, maxTrialDuration),
            finalTerritoryShiftMeters = legacyAdvance,
            candidateAdvanceMeters = legacyAdvance,
            opponentAdvanceMeters = opponentAdvance,
            candidateSurvivalSeconds = legacyDuration,
            opponentSurvivalSeconds = firstOpponentSurvivalSec,
            effectiveDamageDealt = effectiveDamageDealt,
            damageReceived = damageReceived,
            remainingCandidateHpRatio = remainingHpRatio,
            anchorsDefeatedCount = anchorsDefeated,
            candidateDied = candidateDiedFinal,
            opponentDied = anchorsDefeated > 0,
            goalDistanceMeters = goalDistance,
            goalX = opponentSpawner.transform.position.x,
            timeTo25PercentGoalSeconds = timeTo25,
            timeTo50PercentGoalSeconds = timeTo50,
            timeTo75PercentGoalSeconds = timeTo75,
            timeToGoalSeconds = timeToGoal,
            goalReached = timeToGoal >= 0f
        };

        CleanupTrialObjects();
        onComplete?.Invoke(sample);
    }

    struct SpeedSweepSample
    {
        public float progressIntegral;
        public float goalDistance;
        public float endProgress;
        public float timeToGoal;
    }

    IEnumerator RunMovementSpeedSweep()
    {
        isRunning = true;
        _originalTimeScale = Time.timeScale;
        _hasOriginalTimeScale = true;
        Time.timeScale = simulationTimeScale;
        _realTimeStopwatch.Restart();
        var tempClones = new List<ScriptableStats>();
        var output = new StringBuilder("profile,speed,test_mode,goal_distance,elapsed_simulated_seconds,normalized_time_integral,final_progress_meters,time_to_goal_seconds,goal_reached,time_scale,fixed_delta_time\n");
        try
        {
            int profiles = Mathf.Clamp(speedSweepProfileCount, 1, 5);
            int steps = Mathf.Max(2, speedSweepSteps);
            _syntheticRandom = new System.Random(syntheticRandomSeed);
            var baseProfiles = new List<ScriptableStats> { anchorUnit };
            // Deterministic variants of the Anchor used only as fixed non-speed baselines.
            var randomized = CreateRandomizedSyntheticTrainingUnits();
            for (int i = 0; i < profiles - 1 && i < randomized.Count; i++)
            {
                baseProfiles.Add(randomized[i]);
            }
            tempClones.AddRange(randomized);
            for (int p = 0; p < baseProfiles.Count; p++)
            {
                for (int step = 0; step < steps; step++)
                {
                    float speed = Mathf.Lerp(speedSweepMinimum, speedSweepMaximum, step / (float)(steps - 1));
                    ScriptableStats variant = Instantiate(baseProfiles[p]);
                    variant.name = "SpeedIsolation_" + p + "_" + step;
                    variant.selectableCombatActions = CloneCombatActions(baseProfiles[p].CombatActions);
                    variant.legacyCombatActions = new List<CombatAction>();
                    variant._MoveSpeed = speed;
                    tempClones.Add(variant);
                    _trialRandom = new System.Random(trialJitterSeed);
                    currentStatus = "Speed sweep " + (p + 1) + "/" + baseProfiles.Count + " variant " + (step + 1) + "/" + steps;
                    SpeedSweepSample free = default;
                    yield return StartCoroutine(RunUncontestedSpeedTrial(variant, sample => free = sample));
                    AppendSpeedSweepRow(output, p, speed, "uncontested", free, speedSweepTrialSeconds);
                    if (speedSweepIncludeContested)
                    {
                        TrialSample contested = default;
                        yield return StartCoroutine(RunSingleTrial(variant, false, sample => contested = sample));
                        var measured = new SpeedSweepSample
                        {
                            progressIntegral = contested.fixedHorizonGroundProgressMeters,
                            goalDistance = contested.goalDistanceMeters,
                            endProgress = contested.candidateAdvanceMeters,
                            timeToGoal = contested.timeToGoalSeconds
                        };
                        AppendSpeedSweepRow(output, p, speed, "contested_gauntlet", measured, maxTrialDuration);
                    }
                }
            }
        }
        finally
        {
            CleanupTrialObjects();
            foreach (ScriptableStats clone in tempClones) if (clone != null) Destroy(clone);
            if (_hasOriginalTimeScale) Time.timeScale = _originalTimeScale;
            _hasOriginalTimeScale = false;
            _realTimeStopwatch.Stop();
            realTimeElapsedSeconds = (float)_realTimeStopwatch.Elapsed.TotalSeconds;
            isRunning = false;
        }
        string fileName = string.IsNullOrWhiteSpace(speedSweepCsvFileName) ? "BalanceSpeedIsolation.csv" : speedSweepCsvFileName;
        if (!fileName.EndsWith(".csv")) fileName += ".csv";
        foreach (char invalid in Path.GetInvalidFileNameChars()) fileName = fileName.Replace(invalid, '_');
        string path = Path.Combine(Application.dataPath, fileName);
        File.WriteAllText(path, output.ToString(), Encoding.UTF8);
        currentStatus = "Speed sweep complete. CSV: " + path;
        Debug.Log("[BalanceSim] " + currentStatus, this);
#if UNITY_EDITOR
        AssetDatabase.Refresh();
#endif
    }

    void AppendSpeedSweepRow(StringBuilder output, int profile, float speed, string mode, SpeedSweepSample sample, float horizon)
    {
        var inv = CultureInfo.InvariantCulture;
        output.Append(profile).Append(',').Append(speed.ToString("F4", inv)).Append(',').Append(mode).Append(',')
            .Append(sample.goalDistance.ToString("F4", inv)).Append(',').Append(horizon.ToString("F4", inv)).Append(',')
            .Append(sample.progressIntegral.ToString("F4", inv)).Append(',')
            .Append(sample.endProgress.ToString("F4", inv)).Append(',')
            .Append(sample.timeToGoal >= 0f ? sample.timeToGoal.ToString("F4", inv) : "").Append(',')
            .Append(sample.timeToGoal >= 0f).Append(',')
            .Append(simulationTimeScale.ToString("F3", inv)).Append(',')
            .Append(Time.fixedDeltaTime.ToString("F5", inv)).AppendLine();
    }

    IEnumerator RunUncontestedSpeedTrial(ScriptableStats candidate, System.Action<SpeedSweepSample> finished)
    {
        CleanupTrialObjects();
        yield return new WaitForFixedUpdate();
        float startX = alliedSpawner.transform.position.x;
        float sign = Mathf.Sign(enemySpawner.transform.position.x - startX);
        if (sign == 0f) { Debug.LogError("[BalanceSim] Sweep spawners cannot occupy the same X coordinate."); finished?.Invoke(default); yield break; }
        GameObject go = alliedSpawner.SpawnCPU(candidate);
        if (go == null) { Debug.LogError("[BalanceSim] Sweep SpawnCPU failed."); finished?.Invoke(default); yield break; }
        _activeSpawnedObjects.Add(go);
        go.transform.position = alliedSpawner.transform.position;
        FaceToward(go, sign);
        Physics2D.SyncTransforms();
        Stats stats = go.GetComponent<Stats>();
        if (stats == null) { Debug.LogError("[BalanceSim] Sweep candidate lacks Stats."); CleanupTrialObjects(); finished?.Invoke(default); yield break; }
        yield return new WaitForSeconds(0.12f);
        float elapsed = 0f, area = 0f, finalProgress = 0f, timeToGoal = -1f;
        float distance = Mathf.Max(2f, speedSweepGoalDistance);
        while (elapsed < speedSweepTrialSeconds)
        {
            yield return new WaitForFixedUpdate();
            float dt = Time.fixedDeltaTime;
            elapsed += dt;
            if (go == null || stats == null || stats._IsDead) break;
            finalProgress = (go.transform.position.x - startX) * sign;
            area += Mathf.Clamp(finalProgress, 0f, distance) * dt;
            if (timeToGoal < 0f && finalProgress >= distance) timeToGoal = elapsed;
        }
        finished?.Invoke(new SpeedSweepSample
        {
            progressIntegral = area / Mathf.Max(0.01f, speedSweepTrialSeconds),
            goalDistance = distance,
            endProgress = finalProgress,
            timeToGoal = timeToGoal
        });
        CleanupTrialObjects();
    }

    float GetMaximumHostileActionReach(ScriptableStats stats)
    {
        if (stats == null) return 0.5f;
        float maxReach = 0f;
        List<CombatAction> actions = stats.CombatActions;
        if (actions != null)
        {
            foreach (CombatAction action in actions)
            {
                if (action == null || action.targetFriendly || action.maxTargets <= 0) continue;
                float radius = Mathf.Max(0f, stats._HorizontalRange * action.rangePercent);
                float forwardReach = action.extendsForward ? radius * 1.5f : radius;
                if (forwardReach > maxReach) maxReach = forwardReach;
            }
        }
        return maxReach > 0f ? maxReach : Mathf.Max(0.5f, GetTrueStoppingRange(stats));
    }

    void CleanupTrialObjects()
    {
        for (int i = _activeSpawnedObjects.Count - 1; i >= 0; i--)
        {
            if (_activeSpawnedObjects[i] != null)
            {
                // Destroy is deferred until end-of-frame; disable immediately so rapid
                // timescale-10 trials cannot interact with previous-trial colliders.
                _activeSpawnedObjects[i].SetActive(false);
                Destroy(_activeSpawnedObjects[i]);
            }
        }
        _activeSpawnedObjects.Clear();
    }

    /// <summary>
    /// Because Hit #1 on every wave has 0s cooldown wait (the cooldown recharges during the 2.5s inter-wave march!),
    /// a unit only waits for _ActionCooldown * castCooldown on ~40% of its attacks across waves, plus a ~0.25s base animation window.
    /// </summary>
    public static float GetEffectiveCombatCycleSeconds(ScriptableStats s)
    {
        var primary = PowerMath.GetPrimaryOffensiveAction(s.CombatActions);
        float castMult = primary != null ? primary.castCooldown : 1f;
        float startupSec = s._AnimationStartupTime / 1000f;
        float recoverySec = s._AnimationRecoveryTime / 1000f;
        float endlagSec = s._ExtraEndlag;
        float baseAnimSec = Mathf.Max(0.25f, startupSec + recoverySec + endlagSec);
        float moveCooldownSec = s._ActionCooldown * castMult * 0.40f;

        return Mathf.Max(baseAnimSec + moveCooldownSec, 0.25f);
    }

    public void LogReactiveCharacterStatsToConsole()
    {
        HashSet<ScriptableStats> uniqueStats = new HashSet<ScriptableStats>();
        if (reactiveTrialResults != null)
            foreach (ReactiveTrialResult trial in reactiveTrialResults)
            {
                if (trial == null || !trial.flaggedForInspection) continue;
                if (trial.teamAAsset != null) uniqueStats.Add(trial.teamAAsset);
                if (trial.teamBAsset != null) uniqueStats.Add(trial.teamBAsset);
            }
        if (reactiveSelectedPairs != null)
            foreach (ReactivePairing pairing in reactiveSelectedPairs)
            {
                if (pairing == null) continue;
                if (pairing.teamA != null) uniqueStats.Add(pairing.teamA);
                if (pairing.teamB != null) uniqueStats.Add(pairing.teamB);
            }

        if (uniqueStats.Count == 0)
        {
            Debug.LogWarning("[BalanceSim] No reactive character assets are loaded. Load the saved replay cases or configure selected pairs first.");
            return;
        }

        foreach (ScriptableStats stats in uniqueStats)
        {
            StringBuilder details = new StringBuilder();
            details.AppendLine($"[BalanceSim Character Stats] {stats.name}");
            details.AppendLine($"Cost: {stats._spawnCost}; HP: {stats._MaxHealth}; attack damage: {stats._AttackDamage}");
            details.AppendLine($"Knockback strength: {stats._KnockBackDamage}; knockback trigger threshold: {stats._KnockBackMaxHealth}; launch speed/angle: {stats._KnockBackVelocity}/{stats._KnockBackAngle}°");
            details.AppendLine($"Move speed: {stats._MoveSpeed}; horizontal hit range: {stats._HorizontalRange}; engagement detection range: {stats.GetEngagementDetectionRange()}");
            details.AppendLine($"Base action cooldown: {stats._ActionCooldown}s; animation startup/recovery: {stats._AnimationStartupTime / 1000f:0.###}/{stats._AnimationRecoveryTime / 1000f:0.###}s; extra endlag: {stats._ExtraEndlag}s; estimated effective cycle: {GetEffectiveCombatCycleSeconds(stats):0.###}s");
            float effectiveCycle = GetEffectiveCombatCycleSeconds(stats);
            details.AppendLine($"Attack speed estimate: {1f / Mathf.Max(0.001f, effectiveCycle):0.###} attacks/s ({effectiveCycle:0.###}s per effective cycle); stored attack frequency: {stats.AttackFrequency:0.###}");

            List<CombatAction> actions = stats.CombatActions;
            if (actions == null || actions.Count == 0)
            {
                details.AppendLine("Actions: none configured");
            }
            else
            {
                details.AppendLine("Actions:");
                foreach (CombatAction action in actions)
                {
                    if (action == null) continue;
                    float hitRange = Mathf.Max(0f, stats._HorizontalRange * action.rangePercent);
                    string delivery = action is SummonCharacterAction ? "summon" :
                        action is ProjectileCombatAction || action.legacyUseProjectile ? "projectile" :
                        action.zoneSpawnPosition == ZoneSpawnPosition.Touch ? "melee/touch" : "self/zone";
                    details.AppendLine($"- {action.actionName}: {delivery}; hit range {hitRange:0.###}m{(action.extendsForward ? " (extends forward)" : string.Empty)}; cast cooldown {action.castCooldown:0.###}x; targets {action.maxTargets}; health change multiplier {action.healthChangePercent:0.###}; knockback multiplier {action.knockbackPercent:0.###}");
                }
            }
            Debug.Log(details.ToString(), stats);
        }
    }

    public static float GetTrueAttackCycleSeconds(ScriptableStats s) => GetEffectiveCombatCycleSeconds(s);

    public static float GetTrueStoppingRange(ScriptableStats s)
    {
        if (s == null) return 0f;
        return s.GetEngagementDetectionRange();
    }
}

#if UNITY_EDITOR
[CustomEditor(typeof(BalanceSimulationRunner))]
public class BalanceSimulationRunnerEditor : Editor
{
    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();

        BalanceSimulationRunner runner = (BalanceSimulationRunner)target;
        GUILayout.Space(10);

        if (Application.isPlaying && runner.reactiveTrialResults != null)
        {
            EditorGUILayout.HelpBox("Load the saved manifest to replay flagged cases at the configured inspection speed.", MessageType.Info);
            if (GUILayout.Button("Load saved reactive replay cases")) runner.LoadSavedReactiveReplayCases();
            if (GUILayout.Button("Print reactive character stats to Console")) runner.LogReactiveCharacterStatsToConsole();
            int flaggedCount = 0;
            int caseNumber = 0;
            for (int i = 0; i < runner.reactiveTrialResults.Count; i++)
            {
                BalanceSimulationRunner.ReactiveTrialResult trial = runner.reactiveTrialResults[i];
                if (trial == null || !trial.flaggedForInspection) continue;
                flaggedCount++;
                caseNumber++;
                string teamAName = trial.teamAAsset != null ? trial.teamAAsset.name : trial.teamAName;
                string teamBName = trial.teamBAsset != null ? trial.teamBAsset.name : trial.teamBName;
                string teamASide = trial.orientation == 0 ? "left" : "right";
                string teamBSide = trial.orientation == 0 ? "right" : "left";
                EditorGUILayout.LabelField($"Replay {caseNumber}: {teamAName} (Team A, negative, {teamASide}) vs {teamBName} (Team B, positive, {teamBSide})", EditorStyles.boldLabel);
                EditorGUILayout.LabelField($"Case: {trial.caseId}", EditorStyles.miniLabel);
                if (trial.validForAccuracy || trial.validForDuration)
                {
                    string predictedWinner = trial.predictedHealthMargin < -0.0001f ? teamAName : trial.predictedHealthMargin > 0.0001f ? teamBName : "Tie";
                    string actualWinner = string.IsNullOrEmpty(trial.outcome) ? "Unknown" : trial.outcome;
                    string resultText = $"Expected: {predictedWinner}; margin {trial.predictedHealthMargin:+0.000;-0.000;0.000}; duration {trial.predictedDurationSeconds:0.000}s\nObserved: {actualWinner}; margin {trial.actualHealthMargin:+0.000;-0.000;0.000}; duration {trial.durationSeconds:0.000}s\nRemaining HP: {teamAName} {trial.teamARemainingHp:0.##}/{trial.teamAInitialHp:0.##}, {teamBName} {trial.teamBRemainingHp:0.##}/{trial.teamBInitialHp:0.##}\nLanded hit effects: {teamAName} {trial.teamAHitsLanded}, {teamBName} {trial.teamBHitsLanded}\nForecast: {trial.predictedHitCount} hits, {trial.predictedKnockbackCount} knockbacks; re-entry {trial.predictedEngagementReentryDelaySeconds:0.000}s; first post-knockback hit {trial.predictedFirstPostKnockbackHitDelaySeconds:0.000}s";
                    EditorGUILayout.HelpBox(resultText, MessageType.Info);
                }
                else
                {
                    EditorGUILayout.HelpBox("Expected and observed results are not saved for this case yet. Run the validation case and export the results to populate them.", MessageType.Warning);
                }
                trial.inspectionNotes = EditorGUILayout.TextArea(trial.inspectionNotes, GUILayout.MinHeight(36));
                if (GUILayout.Button("Replay this case at inspection speed")) runner.ReplayFlaggedReactiveTrial(i);
            }
            if (flaggedCount == 0) EditorGUILayout.HelpBox("No reactive cases are currently flagged for inspection.", MessageType.Info);
        }

        if (GUILayout.Button("1. Auto-Grab References from Project", GUILayout.Height(24)))
        {
            Undo.RecordObject(runner, "Auto-Grab References");
            runner.AutoWireReferences();
            EditorUtility.SetDirty(runner);
        }

        GUILayout.Space(4);
        GUI.backgroundColor = new Color(0.3f, 0.8f, 0.4f);
        if (GUILayout.Button("2. ▶ Run Full Roster Simulation (Play Mode)", GUILayout.Height(32)))
        {
            runner.StartSimulationSuite();
        }

        if (GUILayout.Button("Run Reactive 1v1 Validation Only", GUILayout.Height(26)))
        {
            runner.StartReactiveValidationSuite();
        }

        GUI.backgroundColor = new Color(0.9f, 0.4f, 0.4f);
        if (GUILayout.Button("■ Stop Simulation", GUILayout.Height(22)))
        {
            runner.StopSimulationSuite();
        }

        GUI.backgroundColor = Color.white;
        GUILayout.Space(4);
        if (GUILayout.Button("3. Recalculate & Save All ScriptableStats Now", GUILayout.Height(26)))
        {
            runner.UpdateAllScriptableStatsAndClans();
        }

        GUILayout.Space(4);
        GUI.backgroundColor = new Color(0.2f, 0.7f, 1.0f);
        if (GUILayout.Button("4. 📊 Export Full Diagnostic CSV (Inputs & Outputs)", GUILayout.Height(32)))
        {
            runner.ExportDiagnosticCSV();
        }
        GUI.backgroundColor = Color.white;
    }
}
#endif
