// =====================================================================================
// AIContractsV1.cs  --  Contracts-v1 (2026-12-03)
//
// Shared plain-C# data contracts for Stage 1 (core), Stage 2 (coordination) and
// Stage 3 (economics / authored compositions).  NO UnityEngine dependency, so the
// whole Core folder can be compiled and unit-tested outside Unity.
//
// STATUS: static-compiled with mono mcs and unit-tested outside Unity.
//         NOT verified inside Unity.  See the handoff report for the evidence list.
//
// OWNERSHIP (from START HERE section 3):
//   Stage 1 owns this file.  Stage 2/3 code against it.  Changes require an
//   Interface Change Request (field/signature, reason, compatibility, tests).
//
// NAMING NOTE: the roadmap suggested a class called "AIDecisionTrace".  That name is
//   already taken by the existing namespace AIDecisionTrace (M6 recorder), and a type
//   with the same name as a namespace breaks "using AIDecisionTrace;".  The v2 record
//   is therefore called AIDecisionRecord.
// =====================================================================================
using System;
using System.Collections.Generic;

namespace AIEnemy
{
    public static class AIContracts
    {
        public const int Version = 1;
        public const string Revision = "Contracts-v1 2026-12-03";
    }

    // ---------------------------------------------------------------- enums

    public enum CandidateKind
    {
        SpawnSingle,
        ReinforceLivingAnchor,   // Stage 2
        NewContactPlan,          // Stage 2
        OrderedPackage,          // Stage 2/3
        StallThenSave,           // bounded one blocker -> funded expensive defender
        AuthoredFamily,          // Stage 3
        Save,                    // explicit deliberate waiting (reserve goal)
        Upgrade
    }

    public enum CandidateSource { Organic, Authored, System }

    /// <summary>Eligibility is NOT the same thing as instant affordability.</summary>
    public enum FundingStatus
    {
        AffordableNow,       // money, allowance, capacity and cooldown all permit it now
        NeedsSaving,         // fundable by waiting (income / allowance / cooldown)
        NeedsUpgradeFirst,   // cost exceeds wallet capacity; fundable only after a wallet upgrade
        Impossible           // never fundable (invalid data, no upgrade path, not in roster...)
    }

    public enum CommitmentKind { Spawn, Save, Upgrade }

    public enum CommitmentState
    {
        Candidate,
        Funding,        // saving / waiting (a first-class, intentional state)
        Scheduled,      // has a due time (Stage 2) or is funded and waiting for cooldown
        DueRevalidate,
        SpawnSucceeded,
        SpawnFailed,
        Completed,
        Cancelled,
        Expired
    }

    public enum CancelReason
    {
        None,
        Superseded,            // a substantially better investment won
        AnchorDied,
        TargetGone,
        PhaseChanged,
        UnitNotInRoster,
        AiStopped,
        SpawningDisabled,
        WindowLost,            // useful contact window can no longer be met
        PlanExpired,           // predicted intersection time reached
        Impossible,
        Emergency,             // explicit emergency release (logged with threat)
        FailedPermanently
    }

    public enum SpawnResultKind
    {
        Success,
        TransientNoMoney,
        TransientCooldown,
        SpawnerDisabled,
        MissingPrefabOrStats,
        InvalidPhaseOrRoster,
        OtherFailure
    }

    // Wallet tier cost/capacity are configuration facts, not a separate money wallet.
    public sealed class WalletTierSnap
    {
        public int capacity;
        public float priceToNext;
        public float incomePerSecond;
    }

    // ---------------------------------------------------------------- snapshot

    /// <summary>One live unit as sampled at the start of an OODA tick (values, not references).</summary>
    public sealed class UnitSnap
    {
        public int instanceId;
        public int unitKey;            // ScriptableStats.GetInstanceID() (asset identity, NOT the display name)
        public string name;
        public bool isAI;
        public float x;                // world X
        public float hp, maxHp;
        public float dps;              // PowerMath-derived estimate
        public float speed;            // live positive magnitude
        public float reach;            // effective attack reach (provisional: PowerMath range)
        public int zoneId = -1;
    }

    /// <summary>
    /// One coherent sampled view of the battlefield.  Immutable by convention during one OODA
    /// evaluation: nothing below may be modified once the snapshot is handed to the planner.
    /// </summary>
    public sealed class AISnapshot
    {
        public int tickId;
        public float gameTime;
        public int phaseIndex;
        public int rosterRevision;
        public bool aiActive;
        public bool spawnerReady;

        // economy (Money / SpawnObjects remain the source of truth)
        public int money;
        public int walletCapacity;
        public float incomePerSecond;
        public bool canUpgradeWalletTier;     // a higher tier exists (not whether it is affordable now)
        public float nextUpgradePrice;
        public int nextWalletCapacity;
        public int maxWalletCapacity;         // capacity of the top tier (a unit above this is never fundable)
        public float nextIncomePerSecond;
        public int currentWalletTierIndex;
        public readonly List<WalletTierSnap> walletTiers = new List<WalletTierSnap>();

        // spend allowance bookkeeping (AI-side logical permission, never a wallet)
        public float allowance;
        public float reservedAllowance;

        public float usefulRemainingSeconds;  // horizon for upgrade valuation
        public bool usefulRemainingIsFallback;

        public readonly List<UnitSnap> aiUnits = new List<UnitSnap>();
        public readonly List<UnitSnap> playerUnits = new List<UnitSnap>();

        // threat inputs (see IAIThreatPolicy)
        public bool baseDistanceKnown;
        public float aiBaseX;
        public bool baseHealthKnown;
        public float baseCurrentHp, baseMaxHp, baseHealthFraction;
        public float aiForwardSign = -1f;    // AI base is on the RIGHT, units advance toward -X
        public float zoneOutcomeRaw;         // EOC-scale, + = player favored; global fallback for containment
        /// <summary>Per-MapZone EOC-scale outcome (+ = player favored), keyed by MapZone.ZoneNumber.</summary>
        public readonly Dictionary<int, float> zoneOutcomeById = new Dictionary<int, float>();

        public float UnreservedAllowance { get { return Math.Max(0f, allowance - reservedAllowance); } }
    }

    // ---------------------------------------------------------------- operational state

    public sealed class OperationalState
    {
        public float baseReactivity, baseActivity, adaptation;
        public float threat;                  // normalized [0,1]
        public float walletSaturation;        // money / capacity [0,1]
        public float threatCurveValue, walletCurveValue, curveProduct;
        public float reactivity;              // R
        public float proactivity;             // 1-R
        public bool reactiveAvailable;        // false when the player has no live forces
        public float effectiveReactivity;     // R actually used in the blend (0 if reactive unavailable)
        public float activity;                // A in [0,1]
        public float desiredSpendRate;        // 2 * A * income   (USER-APPROVED mapping)
        public float allowanceBefore, allowanceAfter, reservedAllowance;
        public ulong decisionSeed;
        public float assessmentTime;
        public readonly List<string> reasons = new List<string>();
    }

    // ---------------------------------------------------------------- candidates

    public sealed class InvestmentCandidate
    {
        public int candidateId;
        public int rngKey;                    // stable key for keyed noise draws (never list position)
        public CandidateKind kind;
        public CandidateSource source = CandidateSource.Organic;

        public int zoneId = -1;
        public int anchorInstanceId = -1;
        public int synchronizationPlanId = -1;
        public int targetId = -1;

        public readonly List<int> orderedUnitKeys = new List<int>();
        public readonly List<string> orderedUnitNames = new List<string>();
        public string label = "";

        public float totalCost, incrementalCost;
        public float earliestFeasibleTime;    // absolute game time
        public int requiredWalletCapacity;
        public FundingStatus funding;
        public float fundingDelaySeconds;     // financing delay (inf when never)
        public string fundingNote = "";
        public float cooldownRemaining;
        // Goal-directed stall -> save plan.  All forecasts provisional, not combat predictions.
        public int fundingGoalUnitKey = -1;
        public float fundingGoalCost;
        public float stallSecondsEstimated, stallAddedFundingSeconds;
        public float defensiveDeadlineSeconds;

        // raw and normalized objective components (BOTH kept for the trace)
        public float rawReactive, rawProactive;
        public float normReactive, normProactive;
        public float combat;                  // R*nR + (1-R)*nP  (reactive weight 0 when unavailable)
        public float relativeCombat = float.NaN; // 0..1 min/max organic combat rank; diagnostic ONLY
        public float economic;                // multiplicative factor in [0,1] (delay discount, optional cost pref)
        public float upgradeValue;            // Upgrade only: ROI-saturated value in [0,1)
        public float utility;                 // coherent NONNEGATIVE final utility (pre-noise)

        // difficulty noise (Uniform(1-n,1) per candidate, keyed draw)
        public float noiseFactor = 1f;
        public float continuationBonusApplied;
        public float noisyUtility;

        // Stage 2 evidence (all optional)
        public float synergyConfidence;
        public string synergyNote = "";
        public float plannedContactX = float.NaN, plannedContactTime = float.NaN;

        public bool eligible = true;
        public string rejectReason = "";
        public bool selected;
        public int rank;

        public bool IsFundableLater { get { return funding != FundingStatus.Impossible; } }
    }

    // ---------------------------------------------------------------- commitments

    public sealed class ScheduledSpawnItem
    {
        public int unitKey;
        public string unitName;
        public float intendedDueTime;         // ideal time (no spacing noise)
        public float actualDueTime;           // after the ONE spacing-noise sample
        public float earliestFundingTime;
        public bool performed, skipped;
        public int spawnedInstanceId = -1;
        public string failureReason = "";
        public float actualSpawnTime = float.NaN;
    }

    public sealed class InvestmentCommitment
    {
        public int commitmentId;
        public int originTick;
        public int decisionSerial;            // identifies the noise draw set
        public CommitmentKind kind;
        public CommitmentState state = CommitmentState.Candidate;
        public int candidateKey;              // rngKey of the winning candidate
        public CandidateKind candidateKind;
        public string label = "";
        public float utilityAtSelection;
        public float initialPlanUtility; // pre-noise planned value for a temporary stall->save objective
        public int authoredMinimumGapFrames = 1; // fallback: one paid action per rendered frame
        public int zoneId = -1, synchronizationPlanId = -1, anchorInstanceId = -1, targetId = -1;
        public float createdTime, expiryTime = float.PositiveInfinity;
        public float fundingGoal;             // money the AI is intentionally saving toward
        public int fundingGoalUnitKey = -1;   // durable goal for StallThenSave; not a second wallet
        public float fundingGoalCost;
        public float plannedStallSeconds;
        public float reservedAllowance;       // logical reservation, never an alternate wallet
        public int phaseIndexAtCreation, rosterRevisionAtCreation;
        public CancelReason cancelReason = CancelReason.None;
        public string cancelDetail = "";
        public readonly List<ScheduledSpawnItem> items = new List<ScheduledSpawnItem>();

        // Stage 3: authored sequences longer than the queue depth are executed in ordered stages.
        public readonly List<int> remainingAuthoredUnitKeys = new List<int>();
        public readonly List<string> remainingAuthoredUnitNames = new List<string>();
        public int authoredTemplateId = -1;

        public bool IsTerminal
        {
            get
            {
                return state == CommitmentState.Completed || state == CommitmentState.Cancelled
                    || state == CommitmentState.Expired || state == CommitmentState.SpawnFailed;
            }
        }
    }

    /// <summary>
    /// Temporary, planner-initiated synchronization plan (Stage 2).  NOT a persistent army
    /// group: it expires at the predicted intersection/contact time.
    /// </summary>
    public sealed class SynchronizationPlan
    {
        public int planId;
        public int anchorInstanceId = -1;     // living anchor, or -1 for a two-future-unit package
        public int targetInstanceId = -1;     // intended shared enemy
        public int zoneId = -1;
        public float createdTime;
        public float idealContactX, noisyContactX;   // local-forward coordinates
        public float idealContactTime, noisyContactTime;
        public float expiryTime;              // == predicted intended intersection time
        public float confidence;
        public readonly List<int> participantUnitKeys = new List<int>();
        public readonly List<int> participantInstanceIds = new List<int>();
        public bool active = true;
        public CancelReason endReason = CancelReason.None;
        public string endDetail = "";
    }

    // ---------------------------------------------------------------- decision record (M6 successor)

    /// <summary>Inspectable per-attacker calculation used by the provisional threat model.</summary>
    public sealed class ThreatUnitDiagnostic
    {
        public int unitId, zoneId;
        public string unitName = "";
        public float hp, dps, speed, reach, distanceToBase, arrivalSeconds;
        public float strength, zoneOutcome, containment, residual, urgency, contribution;
        public bool zoneFallback;
    }

    public sealed class ThreatDiagnostic
    {
        public bool basePositionKnown, baseHealthKnown;
        public float baseX, baseHp, baseMaxHp, baseHpFraction;
        public float referenceStrength, rawPressure, baseSensitivity;
        public float normalizedThreat;
        public int attackersCount;
        public readonly List<ThreatUnitDiagnostic> units = new List<ThreatUnitDiagnostic>();
        public string note = "";
    }

    public sealed class AIDecisionRecord
    {
        public int tickId;
        public float gameTime;
        public int phaseIndex;
        public int rosterRevision;
        public int decisionSerial;
        public ulong seed;
        public bool newDecision;              // false when an existing commitment was simply continued
        public OperationalState op;
        public ThreatDiagnostic threatDetail;
        public readonly List<InvestmentCandidate> candidates = new List<InvestmentCandidate>();
        public int selectedCandidateId = -1;
        public int commitmentId = -1;
        public string action = "";            // "Spawned X" / "Saving for X" / "Upgraded wallet" / ...
        public string spawnResult = "";
        public int moneyBefore, moneyAfter;
        public float allowanceBefore, allowanceAfter;
        public bool threatUsedFallback, usefulTimeUsedFallback, emptyArmyBaselineUsed;
        public string notes = "";
    }

    // ---------------------------------------------------------------- extension points ("addon hooks")

    /// <summary>
    /// Stage 2/3 plug in here.  Providers only ADD candidates (and may set extra evidence fields);
    /// they never buy, spawn, upgrade or touch money.  The harness alone scores, selects and executes.
    /// </summary>
    public interface IAICandidateProvider
    {
        string Name { get; }
        void AddCandidates(AISnapshot snapshot, OperationalState op, List<InvestmentCandidate> output);
    }

    /// <summary>Swappable threat policy (D1).  Returns a normalized threat in [0,1].</summary>
    public interface IAIThreatPolicy
    {
        float Evaluate(AISnapshot snapshot, out bool usedFallback, out string note);
    }

    /// <summary>The ONE paid spawn path.  Production implementation wraps SpawnObjects.Spawn.</summary>
    public interface IAIPurchaseGateway
    {
        /// <summary>Attempts one paid spawn.  Must charge real money exactly once on success.</summary>
        SpawnResultKind TrySpawn(int unitKey, out int spawnedInstanceId, out string detail);
        /// <summary>True when a higher wallet tier exists AND the real money covers its price right now.</summary>
        bool CanUpgradeWalletNow { get; }
        float WalletUpgradePrice { get; }
        /// <summary>Executes one wallet upgrade through Money.  True only if the tier actually changed.</summary>
        bool TryUpgradeWallet(out int moneySpent, out string detail);
        int Money { get; }
        int WalletCapacity { get; }
        float CooldownRemaining(int unitKey);
        bool SpawningEnabled { get; }
        bool UnitInCurrentRoster(int unitKey);
        float UnitCost(int unitKey);
        bool IsAlive(int instanceId);
        float Now { get; }
    }
}
