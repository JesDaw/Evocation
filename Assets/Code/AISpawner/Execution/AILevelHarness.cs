using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using AIDecisionTrace;
using AIEnemy;

/// <summary>
/// Unified decision owner. All paid enemy spawns/upgrades go through AICommitmentBook and
/// the one SpawnObjects/Money gateway. No separate brain MonoBehaviour or alternate buyer.
/// All scoring coefficients and contact geometry are PROVISIONAL pending controlled Unity tests.
/// </summary>
[DisallowMultipleComponent]
public class AILevelHarness : MonoBehaviour
{
    public AIClan aiClan;
    public static AILevelHarness Instance { get; private set; }
    public bool IsRunning { get { return running; } }
    public int CurrentPhaseIndex { get { return phaseIndex; } }
    public float VirtualBudget { get { return allowance.Allowance; } }
    public float CurrentActivityBudgetPercent { get; private set; }
    public float tickInterval = 0.5f; // retained for old scene/inspector compatibility; AIClan owns OODA now.
    public bool showDebugLogs;

    // Historical serialized fields retained to avoid silently stripping data from existing scenes.
    [SerializeField, HideInInspector] float maxThreatLevel = 100f;
    [SerializeField, HideInInspector] bool useRelativeThreatForActivity;
    [SerializeField] MapZone aiSpawnZone;
    [SerializeField, HideInInspector] float outcomeUtilityScale = 10f;
    [SerializeField, HideInInspector] int maxSpawnsPerTick = 3;
    [SerializeField, HideInInspector] float swarmEvaluationWindow = 4f;
    [SerializeField, HideInInspector] int maxSwarmCopies = 5;

    [Header("Unified AI - provisional scoring")]
    [SerializeField] UtilityConfig utility = new UtilityConfig();
    [SerializeField] ThreatPolicyParams threat = new ThreatPolicyParams();
    [SerializeField] CommitmentBookParams commitmentSettings = new CommitmentBookParams();
    [SerializeField] AnchorPlanParams contact = new AnchorPlanParams();
    [SerializeField, Min(0f)] float fallbackUsefulMatchSeconds = 180f;
    [SerializeField, Min(0f)] float proactiveReferenceInvestment = 200f;
    [SerializeField, Range(0f, 1f)] float tentativeSynchronizationBonus = 0.15f;
    [SerializeField, Range(1, 6)] int pairSearchRosterTopK = 4;
    [SerializeField, Min(1f)] float proactiveRendezvousDistance = 25f;

    [SerializeField] int matchSeed = 12345;
    [SerializeField] UpgradeReservationParams emergencySettings = new UpgradeReservationParams();
    [Header("Provisional goal-directed stalling")]
    [SerializeField] StallPlanSettings stallPlans = new StallPlanSettings();

    readonly SpendAllowanceLedger allowance = new SpendAllowanceLedger();
    readonly AICommitmentBook book = new AICommitmentBook();
    readonly AISyncPlanBook syncPlans = new AISyncPlanBook();
    readonly DefaultThreatPolicy threatPolicy = new DefaultThreatPolicy();
    readonly UpgradeReservationPolicy emergency = new UpgradeReservationPolicy();
    readonly List<ExecutionEvent> executionEvents = new List<ExecutionEvent>();
    readonly List<AIDecisionRecord> decisionRecords = new List<AIDecisionRecord>();
    readonly Dictionary<int, ScriptableStats> assets = new Dictionary<int, ScriptableStats>();
    readonly Dictionary<int, Stats> livingStats = new Dictionary<int, Stats>();
    readonly Dictionary<int, AnchorPlanEvaluation> candidateContacts = new Dictionary<int, AnchorPlanEvaluation>();
    readonly Dictionary<int, PairContactPlan> candidatePairs = new Dictionary<int, PairContactPlan>();
    sealed class PairContactPlan
    {
        public float firstDue, followDue, contactAt, idealX, noisyX;
    }

    readonly List<ExpectedOutcomeCalculator.CombatProfile> proactiveReference =
        new List<ExpectedOutcomeCalculator.CombatProfile>();
    CharacterCooldownHandler cooldowns = new CharacterCooldownHandler();
    UnityGateway gateway;
    Coroutine thinkingLoop;
    bool running;
    bool initialized;
    int phaseIndex;
    int rosterRevision;
    int tickIndex;
    ulong seed;
    float lastActivity = 0.5f;
    OperationalState lastPosture;
    bool missingBaseHealthWarned;
    public IList<AIDecisionRecord> DecisionHistory { get { return decisionRecords.AsReadOnly(); } }
    public IList<ExecutionEvent> ExecutionHistory { get { return executionEvents.AsReadOnly(); } }
    public AICommitmentBook CommitmentBook { get { return book; } }

    // Compatibility for old non-authoritative director/executor diagnostics.
    public float CooldownRemainingForPlan(ScriptableStats unit)
    { return cooldowns.CooldownRemaining(unit); }

    void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;
        gateway = new UnityGateway(this);
        seed = AIRng.SeedFrom(matchSeed);
        emergency.prm = emergencySettings;
        // Retain legacy components in the scene until serialized asset migration is verified,
        // but do not let their old plan lifecycle masquerade as a second live AI.
        AITacticalPlanExecutor oldExecutor = GetComponent<AITacticalPlanExecutor>();
        if (oldExecutor != null) oldExecutor.enabled = false;
        AIStrategicDirector oldDirector = GetComponent<AIStrategicDirector>();
        if (oldDirector != null) oldDirector.enabled = false;
        AIOperationalObserver oldObserver = GetComponent<AIOperationalObserver>();
        if (oldObserver != null) oldObserver.enabled = false;
    }

    void Start()
    {
        if (Money.AIInstance != null) InitializeIfNeeded();
        if (aiClan != null) BuildRoster();
        // The legacy AITacticalPlanExecutor and AIStrategicDirector may remain attached for
        // migration. They are NEVER consulted for decisions or purchases by this harness.
    }

    bool Ready()
    {
        return aiClan != null && aiClan.Phases != null && aiClan.Phases.Length > 0
            && phaseIndex >= 0 && phaseIndex < aiClan.Phases.Length
            && Money.AIInstance != null && SpawnObjects.EnemyInstance != null
            && UnitTracker.Instance != null;
    }

    void InitializeIfNeeded()
    {
        if (initialized || Money.AIInstance == null) return;
        allowance.Reset(Money.AIInstance.CurrentMoney, Money.AIInstance.CurrentMoney);
        initialized = true;
        book.prm = commitmentSettings;
        threatPolicy.p = threat;
    }

    void BuildRoster()
    {
        assets.Clear();
        if (aiClan == null || aiClan.Phases == null || phaseIndex >= aiClan.Phases.Length) return;
        AIClanPhase phase = aiClan.Phases[phaseIndex];
        if (phase == null || phase.Characters == null) return;
        foreach (ScriptableStats unit in phase.Characters)
        {
            if (unit == null) continue;
            assets[unit.GetInstanceID()] = unit;
            if (!cooldowns.nextSpawnableTime.ContainsKey(unit)) cooldowns.nextSpawnableTime[unit] = 0f;
        }
        rosterRevision++;
        CacheProactiveReference();
        // Normalize threat in units of one median phase character, never in raw DPS*HP.
        List<float> referenceStrengths = new List<float>();
        foreach (ScriptableStats unit in assets.Values)
        {
            PowerMath.UnitProfile p = PowerMath.GetProfile(unit);
            referenceStrengths.Add(Mathf.Max(1f, PowerMath.GetDPS(p) * p.HP + 0.1f * p.HP));
        }
        referenceStrengths.Sort();
        if (referenceStrengths.Count > 0)
            threat.referenceStrength = referenceStrengths[referenceStrengths.Count / 2];
        threatPolicy.p = threat;
    }

    void CacheProactiveReference()
    {
        proactiveReference.Clear();
        List<ScriptableStats> items = new List<ScriptableStats>(assets.Values);
        items.Sort(delegate(ScriptableStats a, ScriptableStats b) { return a.GetInstanceID().CompareTo(b.GetInstanceID()); });
        float[] costs = new float[items.Count];
        float minimumRepresentativeBudget = 0f;
        for (int i = 0; i < items.Count; i++) { costs[i] = Mathf.Max(0f, items[i]._spawnCost); minimumRepresentativeBudget += costs[i]; }
        float budget = Mathf.Max(proactiveReferenceInvestment, minimumRepresentativeBudget);
        int[] copies = AIProactiveReference.EqualCostCopies(costs, budget);
        for (int i = 0; i < items.Count; i++)
            for (int j = 0; j < copies[i]; j++)
                proactiveReference.Add(ExpectedOutcomeCalculator.BuildCandidateProfile(items[i]));
    }

    public void IncramentPhase()
    {
        if (aiClan != null && aiClan.Phases != null && phaseIndex < aiClan.Phases.Length - 1)
        { phaseIndex++; BuildRoster(); }
    }

    public void ChangePhaseByName(string phaseName)
    {
        if (aiClan == null || aiClan.Phases == null) return;
        for (int i = 0; i < aiClan.Phases.Length; i++)
            if (aiClan.Phases[i] != null && aiClan.Phases[i].Name == phaseName)
            { phaseIndex = i; BuildRoster(); return; }
    }

    public void StartAI()
    {
        if (running) return;
        if (!Ready()) { Debug.LogError("[Unified AI] Missing clan, roster, money, spawner or tracker."); return; }
        InitializeIfNeeded();
        BuildRoster();
        running = true;
        thinkingLoop = StartCoroutine(ThinkLoop());
    }

    public void StopAI()
    {
        bool wasRunning = running;
        running = false;
        if (thinkingLoop != null) { StopCoroutine(thinkingLoop); thinkingLoop = null; }
        book.Cancel(CancelReason.AiStopped, "AI stopped", Time.time, allowance, executionEvents);
        syncPlans.CancelAll(CancelReason.AiStopped, "AI stopped");
        // Important: on leaving Play Mode the runtime harness and its histories vanish.
        // Persist before scene teardown so the Editor folder-picker can retrieve the run later.
        // `wasRunning` also prevents duplicate exports from OnDisable + OnDestroy.
        if (wasRunning && decisionRecords.Count > 0)
            AIUnifiedCSV.TryExport(decisionRecords, executionEvents);
    }

    void OnDisable() { StopAI(); }
    void OnDestroy() { StopAI(); if (Instance == this) Instance = null; }

    void Update()
    {
        if (!running || Money.AIInstance == null) return;
        float income = Money.AIInstance.MoneyIsActive ? Money.AIInstance.MoneyGainPerSec : 0f;
        allowance.Accrue(Time.deltaTime, lastActivity, income, Money.AIInstance.CurrentMoney);
        CurrentActivityBudgetPercent = 2f * lastActivity;
        // Execute before expiring contact plan metadata at its intended intersection instant.
        book.Tick(Time.time, gateway, allowance, phaseIndex, rosterRevision, true, executionEvents);
        syncPlans.Tick(Time.time, gateway.IsAlive);
    }

    IEnumerator ThinkLoop()
    {
        while (running)
        {
            if (Ready()) Think();
            float wait = aiClan != null ? aiClan.oodaInterval : tickInterval;
            yield return new WaitForSeconds(Mathf.Max(0.05f, wait));
        }
        thinkingLoop = null;
    }

    void Think()
    {
        AISnapshot snap = CaptureSnapshot();
        bool fallback;
        string threatNote;
        ThreatDiagnostic threatDetails;
        float t = threatPolicy.EvaluateDetailed(snap, out fallback, out threatNote, out threatDetails);
        AIClanPhase phase = aiClan.Phases[phaseIndex];
        float ct = aiClan.threatActivityCurve != null ? aiClan.threatActivityCurve.Evaluate(t) : 1f;
        float cw = aiClan.walletActivityCurve != null ? aiClan.walletActivityCurve.Evaluate(
            AIOperationalPolicy.WalletSaturation(snap.money, snap.walletCapacity)) : 1f;
        OperationalState op = new OperationalState();
        op.threat = t;
        op.baseActivity = aiClan.baseActivity;
        op.baseReactivity = aiClan.baseReactivity;
        op.adaptation = aiClan.adaptation;
        op.walletSaturation = AIOperationalPolicy.WalletSaturation(snap.money, snap.walletCapacity);
        op.threatCurveValue = ct;
        op.walletCurveValue = cw;
        op.curveProduct = ct * cw;
        op.activity = AIOperationalPolicy.ComputeActivity(aiClan.baseActivity, aiClan.adaptation, ct, cw);
        op.reactivity = AIOperationalPolicy.ComputeReactivity(aiClan.baseReactivity, aiClan.adaptation, t);
        op.proactivity = 1f - op.reactivity;
        op.reactiveAvailable = snap.playerUnits.Count > 0;
        op.effectiveReactivity = op.reactiveAvailable ? op.reactivity : 0f;
        op.desiredSpendRate = AIOperationalPolicy.SpendRate(op.activity, snap.incomePerSecond);
        op.allowanceBefore = allowance.Allowance;
        op.allowanceAfter = allowance.Allowance;
        op.reservedAllowance = allowance.Reserved;
        op.reasons.Add(threatNote);
        if (book.HasActive && book.Active.kind == CommitmentKind.Upgrade &&
            emergency.ShouldEmergencyRelease(op.threat, Time.time))
        {
            book.Cancel(CancelReason.Emergency, "incoming threat overrides reserved upgrade", Time.time,
                allowance, executionEvents);
            emergency.RegisterRelease(Time.time);
            op.reasons.Add("upgrade reserve released for threat; reentry lockout is active");
        }
        op.decisionSeed = seed;
        op.assessmentTime = Time.time;
        lastActivity = op.activity;
        lastPosture = op;
        CurrentActivityBudgetPercent = 2f * op.activity;
        snap.allowance = allowance.Allowance;
        snap.reservedAllowance = allowance.Reserved;

        AIDecisionRecord record = new AIDecisionRecord {
            tickId = snap.tickId, gameTime = snap.gameTime, phaseIndex = phaseIndex,
            rosterRevision = rosterRevision, seed = seed, op = op,
            threatDetail = threatDetails,
            moneyBefore = snap.money, allowanceBefore = allowance.Allowance,
            threatUsedFallback = fallback, usefulTimeUsedFallback = snap.usefulRemainingIsFallback
        };
        int serial = book.AllocateDecisionSerial();
        record.decisionSerial = serial;
        List<InvestmentCandidate> candidates = record.candidates;
        candidateContacts.Clear();
        candidatePairs.Clear();
        GenerateCandidates(snap, op, candidates);
        GenerateStallThenSaveCandidates(snap, op, candidates);
        GenerateTwoUnitPackages(snap, op, candidates);
        GenerateAnchorCandidates(snap, op, candidates);
        GenerateAuthoredCandidate(snap, candidates);
        GenerateUpgradeCandidate(snap, op, candidates);
        GenerateSaveCandidate(op, candidates);
        // A scheduled package is a real competing option even after its first unit spawned.
        // Re-score what remains, retaining the original commitment key and due times.
        EnsureActiveCommitmentCandidate(snap, op, candidates);
        AnnotateRelativeCombat(candidates);
        InvestmentCommitment previous = book.Active;
        int winner = AIUtilityModel.Select(candidates, aiClan.decisionNoise, seed, serial,
            book.HasActive, previous != null ? previous.candidateKey : -1, utility,
            previous != null ? previous.decisionSerial : -1,
            previous != null ? Mathf.Max(0f, Time.time - previous.createdTime) : 0f,
            previous != null && previous.state == CommitmentState.Funding);
        if (winner >= 0)
        {
            InvestmentCandidate choice = candidates[winner];
            record.selectedCandidateId = choice.candidateId;
            bool unchanged = previous != null && previous.candidateKey == choice.rngKey;
            // Do not destroy a valid existing schedule to re-roll its timing on every OODA tick.
            if (unchanged) { record.newDecision = false; record.commitmentId = previous.commitmentId; record.action = "Continued " + previous.label; }
            else
            {
                if (book.HasActive) book.Cancel(CancelReason.Superseded, "higher-value investment selected", Time.time, allowance, executionEvents);
                BeginSelected(choice, snap, serial, record);
            }
        }
        else { record.action = "No beneficial feasible candidates; waiting"; record.newDecision = true; }
        record.moneyAfter = Money.AIInstance.CurrentMoney;
        record.allowanceAfter = allowance.Allowance;
        // Keep the entire match's decision history for the unified candidates and threat CSVs.
        // The previous 500-tick rolling limit silently discarded early playtest decisions.
        // History lives only for the current harness instance and is exported on StopAI.
        decisionRecords.Add(record);
        CaptureLegacyTrace(record, phase);
        if (showDebugLogs) Debug.Log("[Unified AI] " + record.action + " threat=" + t.ToString("F2") + " activity=" + op.activity.ToString("F2"));
    }

    // The active package is not automatically regenerated by the new-candidate search after
    // its first unit is spawned.  Represent it explicitly at each OODA tick so its continuation
    // bonus competes fairly against newly proposed investments.  This NEVER reschedules items.
    void EnsureActiveCommitmentCandidate(AISnapshot snap, OperationalState op,
        List<InvestmentCandidate> candidates)
    {
        InvestmentCommitment active = book.Active;
        if (active == null || active.kind != CommitmentKind.Spawn ||
            active.candidateKind == CandidateKind.SpawnSingle) return;
        List<int> remaining = new List<int>();
        List<string> names = new List<string>();
        ScheduledSpawnItem firstPending = null;
        for (int i = 0; i < active.items.Count; i++)
        {
            ScheduledSpawnItem item = active.items[i];
            if (item.performed || item.skipped) continue;
            if (firstPending == null) firstPending = item;
            remaining.Add(item.unitKey); names.Add(item.unitName);
        }
        for (int i = 0; i < active.remainingAuthoredUnitKeys.Count; i++)
        {
            remaining.Add(active.remainingAuthoredUnitKeys[i]);
            names.Add(active.remainingAuthoredUnitNames[i]);
        }
        if (remaining.Count == 0) return; // scheduler will complete the commitment
        if (Time.time > active.expiryTime) return; // scheduler owns expiration
        if (active.anchorInstanceId >= 0 && !gateway.IsAlive(active.anchorInstanceId)) return;
        if (active.targetId >= 0 && !gateway.IsAlive(active.targetId)) return;

        // Replace any regenerated candidate with the same key: it represents a NEW full package,
        // not the partially executed one.  There must be exactly one candidate per commitment key.
        for (int i = candidates.Count - 1; i >= 0; i--)
            if (candidates[i].rngKey == active.candidateKey) candidates.RemoveAt(i);

        int nextId = 1;
        foreach (InvestmentCandidate existing in candidates)
            nextId = Mathf.Max(nextId, existing.candidateId + 1);
        InvestmentCandidate c = new InvestmentCandidate {
            candidateId = nextId, rngKey = active.candidateKey,
            kind = active.candidateKind,
            source = active.candidateKind == CandidateKind.AuthoredFamily
                ? CandidateSource.Authored : CandidateSource.Organic,
            label = "Continue: " + active.label,
            zoneId = active.zoneId, anchorInstanceId = active.anchorInstanceId,
            targetId = active.targetId, synchronizationPlanId = active.synchronizationPlanId,
            plannedContactTime = active.expiryTime,
            fundingNote = "REMAINING commitment " + active.commitmentId +
                "; original due times are preserved; " + remaining.Count + " unit(s) pending",
            fundingGoalUnitKey = active.fundingGoalUnitKey,
            fundingGoalCost = active.fundingGoalCost,
            stallSecondsEstimated = active.plannedStallSeconds
        };
        float rosterMax = 0f;
        float intrinsic = 0f;
        float strongest = 1f;
        foreach (ScriptableStats unit in assets.Values)
        {
            PowerMath.UnitProfile p = PowerMath.GetProfile(unit);
            float power = PowerMath.GetDPS(p) * p.HP + 0.1f * p.HP;
            strongest = Mathf.Max(strongest, power);
            rosterMax = Mathf.Max(rosterMax, unit._spawnCost);
        }
        List<ExpectedOutcomeCalculator.CombatProfile> aiTeam =
            new List<ExpectedOutcomeCalculator.CombatProfile>();
        List<ExpectedOutcomeCalculator.CombatProfile> playerTeam =
            new List<ExpectedOutcomeCalculator.CombatProfile>();
        foreach (UnitSnap u in snap.aiUnits) aiTeam.Add(LiveProfile(u));
        foreach (UnitSnap u in snap.playerUnits) playerTeam.Add(LiveProfile(u));
        float beforeR = op.reactiveAvailable
            ? ExpectedOutcomeCalculator.EvaluateProfiles(aiTeam, playerTeam) : 0f;
        float beforeP = ExpectedOutcomeCalculator.EvaluateProfiles(aiTeam, proactiveReference);
        bool valid = true;
        for (int i = 0; i < remaining.Count; i++)
        {
            ScriptableStats unit;
            if (!assets.TryGetValue(remaining[i], out unit) || unit == null)
            { valid = false; break; }
            c.totalCost += unit._spawnCost;
            c.orderedUnitKeys.Add(remaining[i]); c.orderedUnitNames.Add(names[i]);
            PowerMath.UnitProfile p = PowerMath.GetProfile(unit);
            intrinsic += Mathf.Max(0f, PowerMath.GetDPS(p) * p.HP + 0.1f * p.HP);
            aiTeam.Add(ExpectedOutcomeCalculator.BuildCandidateProfile(unit));
        }
        if (!valid) return; // scheduler handles roster cancellation on its next update
        c.incrementalCost = c.totalCost;
        c.rawReactive = op.reactiveAvailable
            ? beforeR - ExpectedOutcomeCalculator.EvaluateProfiles(aiTeam, playerTeam) : 0f;
        c.rawProactive = Mathf.Max(
            beforeP - ExpectedOutcomeCalculator.EvaluateProfiles(aiTeam, proactiveReference),
            0.2f * intrinsic / strongest);
        float cooldown = firstPending != null && assets.ContainsKey(firstPending.unitKey)
            ? cooldowns.CooldownRemaining(assets[firstPending.unitKey]) : 0f;
        float firstCost = firstPending != null && assets.ContainsKey(firstPending.unitKey)
            ? assets[firstPending.unitKey]._spawnCost : assets[remaining[0]]._spawnCost;
        FundingEstimate f = AIUtilityModel.EstimateFunding(firstCost, cooldown,
            snap, allowance, op.desiredSpendRate, true);
        c.funding = f.status;
        c.eligible = f.status != FundingStatus.Impossible;
        c.fundingDelaySeconds = f.delaySeconds;
        c.earliestFeasibleTime = Time.time + f.delaySeconds;
        c.fundingNote += "; first pending unit: " + f.note;
        if (active.candidateKind == CandidateKind.AuthoredFamily)
        {
            // USER-DECIDED family policy: a fixed authored score; do not discount for delay.
            c.combat = Mathf.Clamp01(aiClan.authoredFamilyScore);
            c.economic = 1f;
            c.utility = c.combat;
        }
        else
        {
            AIUtilityModel.ScoreMilitary(c, op, utility, rosterMax, true);
            // Preserve a funded goal's planning value only while its bought blocker is
            // actually still alive and within the predicted stalling interval.
            // The temporary value fades to zero; it is NOT an unbreakable commitment.
            if (active.candidateKind == CandidateKind.StallThenSave && active.items.Count > 1 &&
                active.items[0].performed && gateway.IsAlive(active.items[0].spawnedInstanceId))
            {
                float duration = Mathf.Max(0.01f, active.plannedStallSeconds);
                float elapsed = Mathf.Max(0f, Time.time - active.items[0].actualSpawnTime);
                float stallFractionRemaining = Mathf.Clamp01(1f - elapsed / duration);
                float retainedUtility = active.initialPlanUtility * stallFractionRemaining;
                c.utility = Mathf.Max(c.utility, retainedUtility);
                c.fundingNote += "; live blocker retains " + stallFractionRemaining.ToString("F2") +
                    " of original plan utility";
            }
            if (active.candidateKind == CandidateKind.ReinforceLivingAnchor)
                c.utility *= 1f + tentativeSynchronizationBonus * 0.75f;
            else if (active.candidateKind == CandidateKind.OrderedPackage)
                c.utility *= 1f + tentativeSynchronizationBonus * 0.5f;
        }
        candidates.Add(c);
    }

    // Your relative [0,1] combat ranking, reported alongside absolute scores for comparison.
    // Ranking excludes authored/upgrade/save candidates to keep designer scores on their own scale.
    // It does NOT influence selection: min/max changes with the candidate pool on each tick.
    void AnnotateRelativeCombat(List<InvestmentCandidate> candidates)
    {
        float low = float.PositiveInfinity, high = float.NegativeInfinity;
        foreach (InvestmentCandidate c in candidates)
        {
            if (!c.eligible || c.funding == FundingStatus.Impossible ||
                c.kind == CandidateKind.AuthoredFamily || c.kind == CandidateKind.Upgrade ||
                c.kind == CandidateKind.Save || !AIMath.IsFinite(c.combat)) continue;
            low = Mathf.Min(low, c.combat);
            high = Mathf.Max(high, c.combat);
        }
        if (float.IsInfinity(low)) return;
        foreach (InvestmentCandidate c in candidates)
        {
            if (!c.eligible || c.funding == FundingStatus.Impossible ||
                c.kind == CandidateKind.AuthoredFamily || c.kind == CandidateKind.Upgrade ||
                c.kind == CandidateKind.Save || !AIMath.IsFinite(c.combat)) continue;
            c.relativeCombat = high > low + 1e-5f
                ? Mathf.Clamp01((c.combat - low) / (high - low))
                : (c.combat > 0f ? 1f : 0f);
        }
    }

    AISnapshot CaptureSnapshot()
    {
        AISnapshot s = new AISnapshot {
            tickId = ++tickIndex, gameTime = Time.time, phaseIndex = phaseIndex,
            rosterRevision = rosterRevision, aiActive = running,
            spawnerReady = SpawnObjects.EnemyInstance.SpawningIsActive
        };
        Money m = Money.AIInstance;
        s.money = m.CurrentMoney;
        s.walletCapacity = m.CurrentMoneyCapacity;
        s.maxWalletCapacity = m.MaxWalletCapacity;
        s.currentWalletTierIndex = m.CurrentMaxMoneyIndex;
        s.incomePerSecond = m.MoneyIsActive ? m.MoneyGainPerSec : 0f;
        s.canUpgradeWalletTier = m.HasHigherWalletTier;
        s.nextUpgradePrice = m.NextMoneyUpgradePrice;
        s.nextWalletCapacity = m.CapacityAtTier(m.CurrentMaxMoneyIndex + 1);
        s.nextIncomePerSecond = m.IncomeAtTier(m.CurrentMaxMoneyIndex + 1);
        s.allowance = allowance.Allowance;
        s.reservedAllowance = allowance.Reserved;
        for (int tier = 0; tier < m.WalletTierCount; tier++)
            s.walletTiers.Add(new WalletTierSnap { capacity = m.CapacityAtTier(tier),
                priceToNext = m.UpgradePriceAtTier(tier), incomePerSecond = m.IncomeAtTier(tier) });
        s.usefulRemainingIsFallback = Timer.Instance == null;
        s.usefulRemainingSeconds = Timer.Instance != null ? Mathf.Max(0f, Timer.Instance.RemainingTimeSeconds) : fallbackUsefulMatchSeconds;
        s.baseDistanceKnown = UnitTracker.Instance.HasAIBase;
        s.aiBaseX = UnitTracker.Instance.AIBaseWorldX;
        float liveBaseHp, liveBaseMaxHp;
        s.baseHealthKnown = UnitTracker.Instance.TryGetAIBaseHealth(out liveBaseHp, out liveBaseMaxHp);
        if (!s.baseHealthKnown && !missingBaseHealthWarned)
        {
            missingBaseHealthWarned = true;
            Debug.LogWarning("[Unified AI] AI base Stats unavailable at UnitTracker.EnemyBase. " +
                "Base-HP threat sensitivity and stall->save plans are disabled until it is found.");
        }
        if (s.baseHealthKnown)
        {
            s.baseCurrentHp = liveBaseHp;
            s.baseMaxHp = liveBaseMaxHp;
            s.baseHealthFraction = Mathf.Clamp01(liveBaseHp / Mathf.Max(1f, liveBaseMaxHp));
        }
        s.aiForwardSign = -1f;
        s.zoneOutcomeRaw = UnitTracker.Instance.CalculateOverallExpectedOutcome() / 100f;
        HashSet<int> seen = new HashSet<int>();
        MapZone[] zones = UnitTracker.Instance.zones;
        if (zones != null)
            foreach (MapZone zone in zones)
            {
                if (zone == null) continue;
                s.zoneOutcomeById[zone.ZoneNumber] = zone.ExpectedOutcome();
                CaptureUnits(zone.EnemyUnits, true, zone.ZoneNumber, s, seen);
                CaptureUnits(zone.PlayerUnits, false, zone.ZoneNumber, s, seen);
                CaptureUnits(zone.AllyUnits, false, zone.ZoneNumber, s, seen);
            }
        return s;
    }

    void CaptureUnits(List<GameObject> list, bool isAI, int zone, AISnapshot snap, HashSet<int> seen)
    {
        if (list == null) return;
        foreach (GameObject go in list)
        {
            if (go == null) continue;
            Stats st = go.GetComponent<Stats>();
            if (st == null || st._IsDead || st._CurrentHealth <= 0f || st.scriptableStats == null) continue;
            int id = st.GetInstanceID();
            if (!seen.Add(id)) continue; // zones may overlap; never double count a live unit
            PowerMath.UnitProfile p = PowerMath.GetProfile(st);
            UnitSnap item = new UnitSnap {
                instanceId = id, unitKey = st.scriptableStats.GetInstanceID(), name = st.scriptableStats.name,
                isAI = isAI, x = st.transform.position.x,
                hp = st._CurrentHealth, maxHp = Mathf.Max(st._CurrentHealth, p.HP),
                dps = PowerMath.GetDPS(p), speed = Mathf.Max(0f, p.Move), reach = Mathf.Max(0f, p.Range), zoneId = zone
            };
            if (isAI) snap.aiUnits.Add(item); else snap.playerUnits.Add(item);
            livingStats[id] = st;
        }
    }

    ExpectedOutcomeCalculator.CombatProfile LiveProfile(UnitSnap unit)
    {
        Stats st;
        if (unit != null && livingStats.TryGetValue(unit.instanceId, out st) && st != null && !st._IsDead)
        {
            PowerMath.UnitProfile p = PowerMath.GetProfile(st);
            return new ExpectedOutcomeCalculator.CombatProfile(PowerMath.GetDPS(p), unit.hp, p.Range,
                p.Move, p.MaxTargets, PowerMath.GetUtilityPower(st));
        }
        return new ExpectedOutcomeCalculator.CombatProfile(unit != null ? unit.dps : 0,
            unit != null ? unit.hp : 0, unit != null ? unit.reach : 0,
            unit != null ? unit.speed : 0, 1);
    }

    float ProactiveMarginal(AISnapshot snap, ScriptableStats asset)
    {
        List<ExpectedOutcomeCalculator.CombatProfile> team = new List<ExpectedOutcomeCalculator.CombatProfile>();
        foreach (UnitSnap u in snap.aiUnits) team.Add(LiveProfile(u));
        float before = ExpectedOutcomeCalculator.EvaluateProfiles(team, proactiveReference);
        team.Add(ExpectedOutcomeCalculator.BuildCandidateProfile(asset));
        float after = ExpectedOutcomeCalculator.EvaluateProfiles(team, proactiveReference);
        float marginal = before - after;
        // The existing EOC has a discontinuous empty-army branch.  Until Stage 0 validates/fixes
        // that model, never make ALL first proactive deployments score zero because of the branch.
        PowerMath.UnitProfile profile = PowerMath.GetProfile(asset);
        float ownStrength = Mathf.Max(0f, PowerMath.GetDPS(profile) * profile.HP + 0.1f * profile.HP);
        float strongestRoster = 1f;
        foreach (ScriptableStats other in assets.Values)
        {
            PowerMath.UnitProfile p = PowerMath.GetProfile(other);
            strongestRoster = Mathf.Max(strongestRoster, PowerMath.GetDPS(p) * p.HP + 0.1f * p.HP);
        }
        // This provisional intrinsic strength proxy is intentionally not described as calibrated.
        float intrinsic = 0.2f * ownStrength / strongestRoster;
        return Mathf.Max(marginal, intrinsic);
    }

    float ReactiveMarginal(ScriptableStats asset)
    {
        float before = UnitTracker.Instance.CalculateOverallExpectedOutcome(AIWeighted: false) / 100f;
        float after = UnitTracker.Instance.CalculateOverallExpectedOutcome(asset, aiSpawnZone,
            AIWeighted: false, extraCharacterCopies: 1) / 100f;
        return before - after;
    }

    void GenerateCandidates(AISnapshot snap, OperationalState op, List<InvestmentCandidate> output)
    {
        int nextId = 1;
        float maxCost = 0f;
        foreach (ScriptableStats unit in assets.Values) maxCost = Mathf.Max(maxCost, unit._spawnCost);
        foreach (ScriptableStats unit in assets.Values)
        {
            if (unit == null) continue;
            InvestmentCandidate c = new InvestmentCandidate {
                candidateId = nextId++, rngKey = unit.GetInstanceID(), kind = CandidateKind.SpawnSingle,
                label = unit.name, totalCost = unit._spawnCost, incrementalCost = unit._spawnCost
            };
            FundingEstimate f = AIUtilityModel.EstimateFunding(c.totalCost,
                cooldowns.CooldownRemaining(unit), snap, allowance, op.desiredSpendRate, book.HasActive);
            c.funding = f.status; c.fundingDelaySeconds = f.delaySeconds;
            c.cooldownRemaining = cooldowns.CooldownRemaining(unit);
            c.fundingNote = f.note; c.earliestFeasibleTime = Time.time + f.delaySeconds;
            if (c.funding == FundingStatus.Impossible) { c.eligible = false; c.rejectReason = f.note; }
            c.rawReactive = op.reactiveAvailable ? ReactiveMarginal(unit) : 0f;
            c.rawProactive = ProactiveMarginal(snap, unit);
            AIUtilityModel.ScoreMilitary(c, op, utility, maxCost, true);
            c.orderedUnitKeys.Add(unit.GetInstanceID()); c.orderedUnitNames.Add(unit.name);
            output.Add(c);
        }
    }


    // Conservative, bounded one-step investment search: affordable blocker now, then save
    // specifically for a better defender. Predictions are deliberately testable heuristics.
    // The resulting two-item commitment uses the SAME scheduler as all other purchases.
    // No fabricated 'synergy', no free money, and no second wallet.
    void GenerateStallThenSaveCandidates(AISnapshot snap, OperationalState op,
        List<InvestmentCandidate> output)
    {
        if (stallPlans == null || !stallPlans.enabled || !snap.baseHealthKnown ||
            !snap.baseDistanceKnown || !op.reactiveAvailable || snap.incomePerSecond <= 0f ||
            snap.playerUnits.Count == 0 || !SpawnObjects.EnemyInstance.HasSpawnLocation) return;

        List<InvestmentCandidate> single = new List<InvestmentCandidate>();
        foreach (InvestmentCandidate c in output)
            if (c.kind == CandidateKind.SpawnSingle && c.eligible) single.Add(c);
        List<InvestmentCandidate> goals = new List<InvestmentCandidate>(single);
        goals.Sort(delegate(InvestmentCandidate a, InvestmentCandidate b)
        { int r = b.rawReactive.CompareTo(a.rawReactive); return r != 0 ? r : a.rngKey.CompareTo(b.rngKey); });
        List<InvestmentCandidate> blockers = new List<InvestmentCandidate>(single);
        blockers.Sort(delegate(InvestmentCandidate a, InvestmentCandidate b)
        { int r = b.combat.CompareTo(a.combat); return r != 0 ? r : a.rngKey.CompareTo(b.rngKey); });

        float earliest = float.PositiveInfinity;
        float incomingDps = 0f;
        UnitSnap closest = null;
        foreach (UnitSnap player in snap.playerUnits)
        {
            if (player == null || player.hp <= 0f || player.dps < 0f) continue;
            float distance = Mathf.Abs(snap.aiBaseX - player.x);
            float t = Mathf.Max(0f, distance - threat.baseReach - player.reach) /
                Mathf.Max(0.25f, player.speed);
            if (t <= stallPlans.maxGoalDelaySeconds)
            {
                incomingDps += Mathf.Max(0f, player.dps);
                if (t < earliest) { earliest = t; closest = player; }
            }
        }
        if (closest == null || incomingDps <= 1e-5f) return;

        int added = 0;
        int maxGoals = Mathf.Max(1, stallPlans.maxGoals);
        int maxBlockers = Mathf.Max(1, stallPlans.maxBlockers);
        float spawnX = SpawnObjects.EnemyInstance.SpawnWorldX;
        for (int i = 0; i < Mathf.Min(maxGoals, goals.Count) && added < stallPlans.maxPlans; i++)
        {
            InvestmentCandidate goal = goals[i];
            if (goal.funding == FundingStatus.AffordableNow ||
                goal.funding == FundingStatus.Impossible || goal.totalCost > snap.walletCapacity ||
                !AIMath.IsFinite(goal.fundingDelaySeconds)) continue;
            ScriptableStats goalAsset;
            if (!assets.TryGetValue(goal.rngKey, out goalAsset)) continue;
            for (int j = 0; j < Mathf.Min(maxBlockers, blockers.Count) && added < stallPlans.maxPlans; j++)
            {
                InvestmentCandidate blocker = blockers[j];
                if (blocker.rngKey == goal.rngKey || blocker.totalCost >= goal.totalCost ||
                    blocker.funding != FundingStatus.AffordableNow) continue;
                ScriptableStats blockerAsset;
                if (!assets.TryGetValue(blocker.rngKey, out blockerAsset)) continue;
                PowerMath.UnitProfile bp = PowerMath.GetProfile(blockerAsset);
                StallPlanningInputs inputs = new StallPlanningInputs {
                    now = snap.gameTime, actualMoney = snap.money, allowance = snap.allowance,
                    incomePerSecond = snap.incomePerSecond, allowancePerSecond = op.desiredSpendRate,
                    baseCurrentHp = snap.baseCurrentHp, incomingDps = incomingDps,
                    earliestEnemyArrivalSeconds = earliest,
                    spawnToEnemyDistance = Mathf.Abs(spawnX - closest.x)
                };
                StallPlanForecast forecast = AIStallInvestmentPlanner.Evaluate(inputs,
                    blocker.totalCost, bp.HP, bp.Move, bp.Range, blocker.combat,
                    goal.totalCost, goal.combat, goal.fundingDelaySeconds, stallPlans);
                int key = unchecked(0x5354414C ^ (blocker.rngKey * 397) ^ (goal.rngKey * 29));
                InvestmentCandidate c = new InvestmentCandidate {
                    candidateId = output.Count + 1, rngKey = key,
                    kind = CandidateKind.StallThenSave, source = CandidateSource.Organic,
                    label = "Stall " + blocker.label + " -> save for " + goal.label,
                    totalCost = blocker.totalCost + goal.totalCost,
                    incrementalCost = blocker.totalCost,
                    funding = FundingStatus.AffordableNow,
                    fundingDelaySeconds = 0f,
                    eligible = forecast.feasible,
                    rawReactive = goal.rawReactive, rawProactive = goal.rawProactive,
                    normReactive = goal.normReactive, normProactive = goal.normProactive,
                    combat = goal.combat, economic = 1f, utility = forecast.feasible ? forecast.utility : 0f,
                    fundingGoalUnitKey = goal.rngKey, fundingGoalCost = goal.totalCost,
                    stallSecondsEstimated = forecast.predictedStallSeconds,
                    stallAddedFundingSeconds = forecast.addedFundingSeconds,
                    defensiveDeadlineSeconds = forecast.baseLossDeadlineSeconds,
                    fundingNote = "goal delay before=" + goal.fundingDelaySeconds.ToString("F1") +
                        " after=" + forecast.goalFundedAfterSeconds.ToString("F1") +
                        " stall=" + forecast.predictedStallSeconds.ToString("F1") +
                        " net=" + forecast.netStallSeconds.ToString("F1") +
                        " deadline=" + forecast.baseLossDeadlineSeconds.ToString("F1") +
                        "; " + forecast.reason,
                    rejectReason = forecast.feasible ? "" : forecast.reason
                };
                c.orderedUnitKeys.Add(blocker.rngKey);
                c.orderedUnitKeys.Add(goal.rngKey);
                c.orderedUnitNames.Add(blocker.label);
                c.orderedUnitNames.Add(goal.label);
                output.Add(c);
                added++;
            }
        }
    }

    // Bounded Stage 2 proactive two-unit contact plans.  These are aimed at a forward
    // rendezvous point, not a fabricated predicted enemy.  Actual shared-target combat
    // still needs Stage 0 Unity contact measurements; this proxy is clearly provisional.
    void GenerateTwoUnitPackages(AISnapshot snap, OperationalState op, List<InvestmentCandidate> output)
    {
        if (!SpawnObjects.EnemyInstance.HasSpawnLocation) return;
        List<InvestmentCandidate> seeds = new List<InvestmentCandidate>();
        foreach (InvestmentCandidate c in output)
            if (c.kind == CandidateKind.SpawnSingle && c.funding != FundingStatus.Impossible)
                seeds.Add(c);
        seeds.Sort(delegate(InvestmentCandidate a, InvestmentCandidate b)
        { return b.utility.CompareTo(a.utility); });
        int n = Mathf.Min(pairSearchRosterTopK, seeds.Count);
        if (n < 2) return;
        float pos = Mathf.Max(1f, proactiveRendezvousDistance);
        List<ExpectedOutcomeCalculator.CombatProfile> aiTeam = new List<ExpectedOutcomeCalculator.CombatProfile>();
        List<ExpectedOutcomeCalculator.CombatProfile> playerTeam = new List<ExpectedOutcomeCalculator.CombatProfile>();
        foreach (UnitSnap u in snap.aiUnits) aiTeam.Add(LiveProfile(u));
        foreach (UnitSnap u in snap.playerUnits) playerTeam.Add(LiveProfile(u));
        float beforeReactive = ExpectedOutcomeCalculator.EvaluateProfiles(aiTeam, playerTeam);
        float beforeProactive = ExpectedOutcomeCalculator.EvaluateProfiles(aiTeam, proactiveReference);
        float maxUnitPower = 1f;
        foreach (ScriptableStats u in assets.Values)
        {
            PowerMath.UnitProfile p = PowerMath.GetProfile(u);
            maxUnitPower = Mathf.Max(maxUnitPower, PowerMath.GetDPS(p) * p.HP + 0.1f * p.HP);
        }
        for (int i = 0; i < n; i++)
        for (int j = 0; j < n; j++)
        {
            InvestmentCandidate first = seeds[i], second = seeds[j];
            ScriptableStats a = assets[first.orderedUnitKeys[0]], b = assets[second.orderedUnitKeys[0]];
            PowerMath.UnitProfile ap = PowerMath.GetProfile(a), bp = PowerMath.GetProfile(b);
            if (ap.Move <= 0f || bp.Move <= 0f) continue;
            float startA = Mathf.Max(Time.time, first.earliestFeasibleTime);
            if (float.IsInfinity(startA) || float.IsNaN(startA)) continue;
            float travelA = AIContactGeometry.TravelSeconds(pos, ap.Range, ap.Move, 0f);
            float travelB = AIContactGeometry.TravelSeconds(pos, bp.Range, bp.Move, 0f);
            float at = startA + travelA;
            float dueB = at - travelB;
            if (dueB <= startA + 0.05f) continue; // ordering should produce distinct useful launch times
            // Fundability check accounts for first purchase and continued earnings.
            float income = Mathf.Max(0f, snap.incomePerSecond);
            float rate = Mathf.Max(0f, op.desiredSpendRate);
            float dtA = Mathf.Max(0f, startA - Time.time);
            float moneyAtA = Mathf.Min(snap.walletCapacity, snap.money + income * dtA);
            float allowanceAtA = Mathf.Min(moneyAtA, snap.allowance + rate * dtA);
            if (moneyAtA < a._spawnCost || allowanceAtA < a._spawnCost) continue;
            float gap = dueB - startA;
            float moneyAtB = Mathf.Min(snap.walletCapacity, moneyAtA - a._spawnCost + income * gap);
            float allowanceAtB = Mathf.Min(moneyAtB, allowanceAtA - a._spawnCost + rate * gap);
            if (moneyAtB + 1e-4f < b._spawnCost || allowanceAtB + 1e-4f < b._spawnCost) continue;
            if (second.cooldownRemaining > dueB - Time.time) continue;
            aiTeam.Add(ExpectedOutcomeCalculator.BuildCandidateProfile(a));
            aiTeam.Add(ExpectedOutcomeCalculator.BuildCandidateProfile(b));
            float rawReactive = op.reactiveAvailable ? beforeReactive -
                ExpectedOutcomeCalculator.EvaluateProfiles(aiTeam, playerTeam) : 0f;
            float rawProactive = beforeProactive - ExpectedOutcomeCalculator.EvaluateProfiles(aiTeam, proactiveReference);
            // Same EOC empty-army caveat as single-unit proactive value.
            float fallback = 0.2f * ((PowerMath.GetDPS(ap) * ap.HP + 0.1f * ap.HP) +
                (PowerMath.GetDPS(bp) * bp.HP + 0.1f * bp.HP)) / maxUnitPower;
            rawProactive = Mathf.Max(rawProactive, fallback);
            aiTeam.RemoveAt(aiTeam.Count - 1);
            aiTeam.RemoveAt(aiTeam.Count - 1);
            int key = unchecked(0x50414952 ^ first.rngKey * 31 ^ second.rngKey * 127);
            InvestmentCandidate c = new InvestmentCandidate { candidateId = output.Count + 1,
                rngKey = key, kind = CandidateKind.OrderedPackage, label = a.name + " -> " + b.name,
                totalCost = a._spawnCost + b._spawnCost, incrementalCost = a._spawnCost + b._spawnCost,
                rawReactive = rawReactive, rawProactive = rawProactive,
                funding = startA <= Time.time ? FundingStatus.AffordableNow : FundingStatus.NeedsSaving,
                fundingDelaySeconds = Mathf.Max(0f, startA - Time.time),
                fundingNote = "provisional two-unit forward rendezvous, fundability forecast after first purchase",
                earliestFeasibleTime = startA, plannedContactX = pos, plannedContactTime = at,
                synergyConfidence = 0.5f, synergyNote = "no target required; rendezvous not guaranteed attack" };
            c.orderedUnitKeys.Add(a.GetInstanceID()); c.orderedUnitKeys.Add(b.GetInstanceID());
            c.orderedUnitNames.Add(a.name); c.orderedUnitNames.Add(b.name);
            float rosterMax = 0f;
            foreach (ScriptableStats u in assets.Values) rosterMax = Mathf.Max(rosterMax, u._spawnCost);
            AIUtilityModel.ScoreMilitary(c, op, utility, rosterMax, true);
            // No fabricated exact synergy: bounded heuristic preference, visible in diagnostics.
            c.utility *= 1f + tentativeSynchronizationBonus * 0.5f;
            output.Add(c);
            float signed = AIRng.SignedUnit(seed, tickIndex, key);
            float noisyX = Mathf.Max(0f, pos + signed * aiClan.executionSpacingNoise * aiClan.maximumSpatialError);
            float noisyDueB = at - AIContactGeometry.TravelSeconds(noisyX, bp.Range, bp.Move, 0f);
            candidatePairs[key] = new PairContactPlan { firstDue = startA,
                followDue = Mathf.Max(startA + 0.05f, noisyDueB), contactAt = at,
                idealX = pos, noisyX = noisyX };
        }
    }

    void GenerateAnchorCandidates(AISnapshot snap, OperationalState op, List<InvestmentCandidate> output)
    {
        if (snap.aiUnits.Count == 0 || snap.playerUnits.Count == 0 || !SpawnObjects.EnemyInstance.HasSpawnLocation)
            return;
        LocalFrame frame = new LocalFrame(SpawnObjects.EnemyInstance.SpawnWorldX, -1f);
        List<AnchorOption> anchors = new List<AnchorOption>();
        foreach (UnitSnap u in snap.aiUnits)
            anchors.Add(new AnchorOption { instanceId = u.instanceId, localX = frame.ToLocal(u.x),
                speed = u.speed, reach = u.reach, hp = u.hp, zoneId = u.zoneId });
        List<AIContactGeometry.TargetInfo> enemies = new List<AIContactGeometry.TargetInfo>();
        foreach (UnitSnap u in snap.playerUnits)
            enemies.Add(new AIContactGeometry.TargetInfo { instanceId = u.instanceId,
                localX = frame.ToLocal(u.x), speed = u.speed, reach = u.reach,
                hp = u.hp, dps = u.dps, zoneId = u.zoneId });
        contact.spacingNoise = aiClan.executionSpacingNoise;
        contact.maxDisplacement = aiClan.maximumSpatialError;
        // Route connectivity cannot yet be known reliably; safe V1 rule: do not claim guaranteed
        // synergy when forked lanes are present. The per-scenario fork constraint needs Unity wiring.
        foreach (InvestmentCandidate baseCandidate in new List<InvestmentCandidate>(output))
        {
            if (baseCandidate.kind != CandidateKind.SpawnSingle || baseCandidate.funding == FundingStatus.Impossible) continue;
            ScriptableStats asset;
            if (!assets.TryGetValue(baseCandidate.orderedUnitKeys[0], out asset)) continue;
            PowerMath.UnitProfile p = PowerMath.GetProfile(asset);
            FollowUpUnit b = new FollowUpUnit { unitKey = baseCandidate.orderedUnitKeys[0],
                speed = p.Move, reach = p.Range, spawnLocalX = 0f,
                earliestFundableTime = baseCandidate.earliestFeasibleTime };
            List<AnchorPlanEvaluation> options = AIAnchorSearch.Evaluate(Time.time, b, anchors,
                enemies, contact, seed, baseCandidate.rngKey ^ tickIndex);
            int examined = 0;
            foreach (AnchorPlanEvaluation e in options)
            {
                if (!e.feasible) continue;
                if (++examined > 2) break; // bounded alternatives for each roster unit
                InvestmentCandidate c = new InvestmentCandidate {
                    candidateId = output.Count + 1,
                    rngKey = unchecked(baseCandidate.rngKey * 397 ^ e.anchorInstanceId * 17 ^ e.targetInstanceId),
                    kind = CandidateKind.ReinforceLivingAnchor,
                    label = "Support " + baseCandidate.label + " => " + e.anchorInstanceId,
                    zoneId = -1, anchorInstanceId = e.anchorInstanceId, targetId = e.targetInstanceId,
                    totalCost = baseCandidate.totalCost, incrementalCost = baseCandidate.incrementalCost,
                    funding = baseCandidate.funding, fundingDelaySeconds = baseCandidate.fundingDelaySeconds,
                    fundingNote = baseCandidate.fundingNote,
                    earliestFeasibleTime = e.dueSpawnTime,
                    rawReactive = baseCandidate.rawReactive, rawProactive = baseCandidate.rawProactive,
                    normReactive = baseCandidate.normReactive, normProactive = baseCandidate.normProactive,
                    combat = baseCandidate.combat, economic = baseCandidate.economic,
                    synergyConfidence = e.confidence,
                    synergyNote = e.reason + " (synergy multiplier is PROVISIONAL)",
                    plannedContactX = e.idealContactX, plannedContactTime = e.idealContactTime
                };
                c.orderedUnitKeys.Add(asset.GetInstanceID()); c.orderedUnitNames.Add(asset.name);
                c.utility = Mathf.Max(0f, baseCandidate.utility * (1f + tentativeSynchronizationBonus * e.confidence));
                output.Add(c);
                candidateContacts[c.rngKey] = e;
            }
        }
    }

    void GenerateAuthoredCandidate(AISnapshot snap, List<InvestmentCandidate> output)
    {
        if (aiClan.authoredFamilyScore <= 0f || aiClan.authoredCompositions == null) return;
        List<AuthoredTemplateDef> templates = new List<AuthoredTemplateDef>();
        for (int i = 0; i < aiClan.authoredCompositions.Length; i++)
        {
            AIAuthoredComposition a = aiClan.authoredCompositions[i];
            if (a == null || a.orderedUnits == null) continue;
            AuthoredTemplateDef t = new AuthoredTemplateDef { templateId = i,
                name = a.name, enabled = a.enabled, unitKeys = new int[a.orderedUnits.Length],
                unitNames = new string[a.orderedUnits.Length] };
            for (int j = 0; j < a.orderedUnits.Length; j++)
            { t.unitKeys[j] = a.orderedUnits[j] != null ? a.orderedUnits[j].GetInstanceID() : 0;
              t.unitNames[j] = a.orderedUnits[j] != null ? a.orderedUnits[j].name : "(missing)"; }
            templates.Add(t);
        }
        AuthoredValidation val = AIAuthoredFamily.Validate(templates, assets.ContainsKey,
            delegate(int key) { ScriptableStats unit; return assets.TryGetValue(key, out unit) ? unit._spawnCost : float.PositiveInfinity; },
            snap.maxWalletCapacity, new AuthoredFamilyParams());
        InvestmentCandidate family = AIAuthoredFamily.BuildFamilyCandidate(aiClan.authoredFamilyScore,
            val, output.Count + 1, unchecked(0x41555448 ^ phaseIndex),
            delegate(int key) { ScriptableStats unit; return assets.TryGetValue(key, out unit) ? unit._spawnCost : float.PositiveInfinity; });
        if (family != null) output.Add(family);
    }

    void GenerateUpgradeCandidate(AISnapshot snap, OperationalState op, List<InvestmentCandidate> output)
    {
        if (!snap.canUpgradeWalletTier || snap.nextUpgradePrice <= 0f) return;
        InvestmentCandidate c = new InvestmentCandidate { candidateId = output.Count + 1,
            rngKey = 0x55504752, kind = CandidateKind.Upgrade, source = CandidateSource.System,
            label = "Upgrade wallet", totalCost = Mathf.Floor(snap.nextUpgradePrice),
            incrementalCost = Mathf.Floor(snap.nextUpgradePrice) };
        FundingEstimate f = AIUtilityModel.EstimateFunding(c.totalCost, 0f, snap, allowance, op.desiredSpendRate, book.HasActive);
        c.funding = f.status; c.fundingDelaySeconds = f.delaySeconds; c.fundingNote = f.note;
        c.eligible = f.status != FundingStatus.Impossible && !emergency.IsLockedOut(Time.time);
        bool unlocks = false;
        foreach (ScriptableStats a in assets.Values)
            if (a._spawnCost > snap.walletCapacity && a._spawnCost <= snap.nextWalletCapacity) { unlocks = true; break; }
        AIUtilityModel.ScoreUpgrade(c, new UpgradeInputs { threat = op.threat,
            walletSaturation = op.walletSaturation, activity = op.activity, unlocksRosterUnit = unlocks }, snap, utility);
        output.Add(c);
    }

    void GenerateSaveCandidate(OperationalState op, List<InvestmentCandidate> output)
    {
        // Optional explicitly valued no-purchase stance; never blocks a meaningfully stronger unit.
        InvestmentCandidate c = new InvestmentCandidate { candidateId = output.Count + 1,
            rngKey = 0x53415645, kind = CandidateKind.Save, source = CandidateSource.System,
            label = "Conserve funds", funding = FundingStatus.AffordableNow,
            utility = Mathf.Max(0f, 0.03f * (1f - op.activity)), eligible = true };
        output.Add(c);
    }

    void BeginSelected(InvestmentCandidate choice, AISnapshot snap, int serial, AIDecisionRecord record)
    {
        if (choice.kind == CandidateKind.AuthoredFamily)
        {
            List<AuthoredTemplateDef> templates = new List<AuthoredTemplateDef>();
            AIAuthoredComposition[] authored = aiClan.authoredCompositions;
            for (int i = 0; i < authored.Length; i++)
            {
                AIAuthoredComposition a = authored[i];
                if (a == null || a.orderedUnits == null) continue;
                AuthoredTemplateDef td = new AuthoredTemplateDef { templateId = i,
                    name = a.name, enabled = a.enabled, unitKeys = new int[a.orderedUnits.Length],
                    unitNames = new string[a.orderedUnits.Length] };
                for (int j = 0; j < a.orderedUnits.Length; j++)
                { td.unitKeys[j] = a.orderedUnits[j] != null ? a.orderedUnits[j].GetInstanceID() : 0;
                  td.unitNames[j] = a.orderedUnits[j] != null ? a.orderedUnits[j].name : "(missing)"; }
                templates.Add(td);
            }
            AuthoredValidation valid = AIAuthoredFamily.Validate(templates, assets.ContainsKey,
                delegate(int key) { ScriptableStats a; return assets.TryGetValue(key, out a) ? a._spawnCost : float.PositiveInfinity; },
                snap.maxWalletCapacity, new AuthoredFamilyParams());
            AuthoredTemplateDef picked = AIAuthoredFamily.Draw(seed, serial, valid.valid);
            if (picked == null) { record.action = "No valid authored composition"; return; }
            choice.orderedUnitKeys.Clear(); choice.orderedUnitNames.Clear();
            choice.orderedUnitKeys.AddRange(picked.unitKeys);
            choice.orderedUnitNames.AddRange(picked.unitNames);
            choice.totalCost = AIAuthoredFamily.TotalCost(picked,
                delegate(int key) { ScriptableStats a; return assets.TryGetValue(key, out a) ? a._spawnCost : 0f; });
            choice.label = "Authored: " + picked.name;
        }
        InvestmentCommitment k = book.Begin(choice, snap.tickId, serial, Time.time,
            phaseIndex, rosterRevision, choice.orderedUnitKeys, choice.orderedUnitNames);
        if (choice.kind == CandidateKind.AuthoredFamily && aiClan.authoredCompositions != null)
        {
            // Keep complete chosen sequence in a single commitment; staged queue never truncates it.
            for (int i = 0; i < aiClan.authoredCompositions.Length; i++)
                if (aiClan.authoredCompositions[i] != null && "Authored: " + aiClan.authoredCompositions[i].name == choice.label)
                { k.authoredTemplateId = i; break; }
        }
        PairContactPlan pair;
        if (choice.kind == CandidateKind.OrderedPackage && candidatePairs.TryGetValue(choice.rngKey, out pair))
        {
            SynchronizationPlan p = syncPlans.Create(Time.time, -1, -1, -1,
                pair.idealX, pair.noisyX, pair.contactAt, pair.contactAt, 0.5f);
            k.synchronizationPlanId = p.planId;
            k.expiryTime = pair.contactAt;
            book.SetItemTimes(k, 0, pair.firstDue, pair.firstDue, pair.firstDue);
            book.SetItemTimes(k, 1, pair.contactAt -
                AIContactGeometry.TravelSeconds(pair.idealX,
                    PowerMath.GetProfile(assets[choice.orderedUnitKeys[1]]).Range,
                    PowerMath.GetProfile(assets[choice.orderedUnitKeys[1]]).Move, 0f),
                pair.followDue, pair.followDue);
        }
        AnchorPlanEvaluation contactResult;
        if (choice.kind == CandidateKind.ReinforceLivingAnchor &&
            candidateContacts.TryGetValue(choice.rngKey, out contactResult))
        {
            SynchronizationPlan p = syncPlans.Create(Time.time, contactResult.anchorInstanceId,
                contactResult.targetInstanceId, choice.zoneId, contactResult.idealContactX,
                contactResult.noisyContactX, contactResult.idealContactTime,
                contactResult.noisyContactTime, contactResult.confidence);
            k.synchronizationPlanId = p.planId;
            k.expiryTime = p.expiryTime;
            book.SetItemTimes(k, 0, contactResult.idealContactTime -
                AIContactGeometry.TravelSeconds(contactResult.idealContactX,
                PowerMath.GetProfile(assets[choice.orderedUnitKeys[0]]).Range,
                PowerMath.GetProfile(assets[choice.orderedUnitKeys[0]]).Move, 0f),
                contactResult.dueSpawnTime, choice.earliestFeasibleTime);
        }
        record.commitmentId = k.commitmentId;
        record.newDecision = true;
        record.action = "Committed: " + choice.label +
            (choice.fundingGoalUnitKey >= 0 ? " [goal cost " + choice.fundingGoalCost.ToString("F0") + "]" : "") +
            (choice.fundingDelaySeconds > 0.01f ? " (saving / waiting)" : "");
    }

    // Legacy editor recorder remains observational and compilable. Its four legacy score columns
    // cannot faithfully represent the new utility model: prefer the new decision CSV for analysis.
    void CaptureLegacyTrace(AIDecisionRecord r, AIClanPhase phase)
    {
        AITickSnapshot t = AIDecisionRecorder.BeginTick();
        if (t == null) return;
        t.phaseIndex = phaseIndex;
        t.phaseName = phase != null ? phase.Name : "";
        t.phaseCount = aiClan.Phases.Length;
        t.phaseCharacterCount = assets.Count;
        t.tickInterval = aiClan.oodaInterval;
        t.isRunning = running;
        t.updateStatus = AIUpdateStatus.Ok;
        t.executeStatus = AIExecuteStatus.RanPasses;
        t.actualMoneyAtUpdate = r.moneyBefore;
        t.moneyGainPerSec = Money.AIInstance.MoneyGainPerSec;
        t.virtualBudgetBeforeUpdate = r.allowanceBefore;
        t.virtualBudgetAfterUpdate = r.allowanceAfter;
        t.virtualBudgetAtEnd = allowance.Allowance;
        t.actualMoneyAtEnd = Money.AIInstance.CurrentMoney;
        t.normalizedThreat = r.op.threat;
        t.activityBudgetPercent = 2f * r.op.activity;
        t.activityMultiplier = 2f;
        t.curveValue = r.op.curveProduct;
        t.planNumber = r.commitmentId;
        t.planStage = book.Active != null ? book.Active.state.ToString() : "None";
        t.planWaitReason = r.action;
        t.planNextUnit = book.Active != null ? book.Active.label : "";
        AIDecisionRecorder.EndTick(t);
    }

    /// <summary>
    /// In the Unity Editor, open a folder picker before exporting diagnostics.
    /// Canceling does not write files. In player builds, use the known default directory.
    /// </summary>
    [ContextMenu("Export Unified AI CSV (Choose Folder)")]
    public void ExportUnifiedCsv()
    {
#if UNITY_EDITOR
        const string lastFolderKey = "AIUnifiedCSV.LastExportDirectory";
        string initialFolder = UnityEditor.EditorPrefs.GetString(lastFolderKey, Application.dataPath);
        if (!System.IO.Directory.Exists(initialFolder)) initialFolder = Application.dataPath;
        string chosenFolder = UnityEditor.EditorUtility.OpenFolderPanel(
            "Choose folder for Unified AI CSV reports", initialFolder, "");
        if (string.IsNullOrEmpty(chosenFolder)) return; // user canceled
        UnityEditor.EditorPrefs.SetString(lastFolderKey, chosenFolder);
        ExportUnifiedCsvToDirectory(chosenFolder);
#else
        AIUnifiedCSV.Export(decisionRecords, executionEvents);
#endif
    }

    [ContextMenu("Export Unified AI CSV (Default Folder)")]
    public void ExportUnifiedCsvToDefaultFolder()
    {
        if (decisionRecords.Count > 0 || executionEvents.Count > 0)
            AIUnifiedCSV.Export(decisionRecords, executionEvents);
        else if (!Application.isPlaying)
            AIUnifiedCSV.LogLatestSavedRun(); // already on disk: do not write blank files
        else
            Debug.LogWarning("[Unified AI] No decisions yet. Let the AI run before exporting.");
    }

    /// <summary>Alternate entry point for editor menus or automated tests.</summary>
    public void ExportUnifiedCsvToDirectory(string directory)
    {
        if (decisionRecords.Count > 0 || executionEvents.Count > 0)
            AIUnifiedCSV.Export(decisionRecords, executionEvents, directory);
        else if (!Application.isPlaying)
            AIUnifiedCSV.TryCopyLatestSavedRun(directory);
        else
            Debug.LogWarning("[Unified AI] No decisions yet. Let the AI run before exporting.");
    }

    sealed class UnityGateway : IAIPurchaseGateway
    {
        readonly AILevelHarness h;
        public UnityGateway(AILevelHarness harness) { h = harness; }
        public int Money { get { return global::Money.AIInstance != null ? global::Money.AIInstance.CurrentMoney : 0; } }
        public int WalletCapacity { get { return global::Money.AIInstance != null ? global::Money.AIInstance.CurrentMoneyCapacity : 0; } }
        public bool CanUpgradeWalletNow { get { return global::Money.AIInstance != null && global::Money.AIInstance.CanUpGradeMoney(); } }
        public float WalletUpgradePrice { get { return global::Money.AIInstance != null && global::Money.AIInstance.HasHigherWalletTier ? global::Money.AIInstance.NextMoneyUpgradePrice : 0f; } }
        public bool SpawningEnabled { get { return SpawnObjects.EnemyInstance != null && SpawnObjects.EnemyInstance.SpawningIsActive; } }
        public float Now { get { return Time.time; } }
        public bool UnitInCurrentRoster(int key) { return h.assets.ContainsKey(key); }
        public float UnitCost(int key) { ScriptableStats a; return h.assets.TryGetValue(key, out a) ? a._spawnCost : float.PositiveInfinity; }
        public float CooldownRemaining(int key) { ScriptableStats a; return h.assets.TryGetValue(key, out a) ? h.cooldowns.CooldownRemaining(a) : float.PositiveInfinity; }
        public bool IsAlive(int id)
        { Stats st; return h.livingStats.TryGetValue(id, out st) && st != null && !st._IsDead && st._CurrentHealth > 0f; }
        public SpawnResultKind TrySpawn(int key, out int spawnedId, out string detail)
        {
            spawnedId = -1;
            ScriptableStats a;
            if (!h.assets.TryGetValue(key, out a)) { detail = "not in phase roster"; return SpawnResultKind.InvalidPhaseOrRoster; }
            if (!SpawningEnabled) { detail = "spawner disabled"; return SpawnResultKind.SpawnerDisabled; }
            if (CooldownRemaining(key) > 0f) { detail = "cooldown"; return SpawnResultKind.TransientCooldown; }
            if (Money < a._spawnCost) { detail = "money"; return SpawnResultKind.TransientNoMoney; }
            GameObject spawned = SpawnObjects.EnemyInstance.Spawn(a);
            if (spawned == null) { detail = "SpawnObjects.Spawn failed: inspect prefab/stats"; return SpawnResultKind.MissingPrefabOrStats; }
            Stats st = spawned.GetComponent<Stats>();
            spawnedId = st != null ? st.GetInstanceID() : spawned.GetInstanceID();
            if (st != null) h.livingStats[spawnedId] = st;
            h.cooldowns.StartCooldown(a);
            if (h.aiSpawnZone != null) h.aiSpawnZone.SendMessage("AddCharacterToList", spawned, SendMessageOptions.DontRequireReceiver);
            detail = "paid spawn via SpawnObjects";
            return SpawnResultKind.Success;
        }
        public bool TryUpgradeWallet(out int moneySpent, out string detail)
        {
            moneySpent = 0;
            global::Money m = global::Money.AIInstance;
            if (m == null || !m.CanUpGradeMoney()) { detail = "no affordable next tier"; return false; }
            int before = m.CurrentMoney, tier = m.CurrentMaxMoneyIndex;
            m.UpgradeMaxMoney();
            moneySpent = before - m.CurrentMoney;
            bool ok = m.CurrentMaxMoneyIndex > tier;
            detail = ok ? "wallet upgraded using Money" : "Money.UpgradeMaxMoney did not advance tier";
            return ok;
        }
    }
}

// Retained for compatibility with old non-authoritative director and evaluator scripts.
public sealed class CharacterCooldownHandler
{
    public readonly Dictionary<ScriptableStats, float> nextSpawnableTime = new Dictionary<ScriptableStats, float>();
    public void StartCooldown(ScriptableStats unit)
    { if (unit != null) nextSpawnableTime[unit] = Time.time + Mathf.Max(0f, unit._spawnCooldown); }
    public float CooldownRemaining(ScriptableStats unit)
    {
        if (unit == null) return 0f;
        float at;
        return nextSpawnableTime.TryGetValue(unit, out at) ? Mathf.Max(0f, at - Time.time) : 0f;
    }
}

public class CharacterUtility
{
    public ScriptableStats character;
    public int evaluatedCopies = 1;
    public float moneyUtility, spawnCooldownUtility, expendatureRateUtility;
    public bool overBudget;
    public float expectedOutcomeRaw, expectedOutcomeUtility, totalUtility;
    public void Print(float budget)
    { if (character != null) Debug.Log(character.name + " utility=" + totalUtility + " budget=" + budget); }
}
