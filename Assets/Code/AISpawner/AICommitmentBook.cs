// AICommitmentBook.cs -- commitment lifecycle + fast execution scheduler.  Pure C#.
//
// ONE paid spawn path: every purchase and every wallet upgrade is executed here through
// IAIPurchaseGateway.  Funding reserves are AI bookkeeping (SpendAllowanceLedger), never a wallet.
//
// The scheduler NEVER re-scores competing compositions.  It only (re)validates and executes the
// already-selected commitment, so it can run every frame without re-sampling decision noise.
//
// Lifecycle (engineering names, roadmap 4.5):
//   Candidate -> Funding (intentional saving) -> Scheduled (waiting for a due time) -> DueRevalidate
//   -> SpawnSucceeded -> Completed        or Cancelled / Expired / SpawnFailed
using System;
using System.Collections.Generic;

namespace AIEnemy
{
    public sealed class ExecutionEvent
    {
        public float time;
        public int commitmentId;
        public string kind = "";        // Spawned | UpgradedWallet | UpgradedForUnit | Completed | Cancelled | Expired | SpawnFailed | StageAdvanced
        public string unitName = "";
        public int unitKey;
        public SpawnResultKind result;
        public int moneyBefore, moneyAfter;
        public float allowanceBefore, allowanceAfter;
        public string detail = "";
        public float deviationFromIdealDue;   // actual spawn time - intended due time
    }

    [Serializable]
    public sealed class CommitmentBookParams
    {
        public int maxQueuedItems = 2;               // PROVISIONAL default (roadmap 4.5)
        public float spawnerDisabledGraceSeconds = 5f;
        public int historyLimit = 200;
        public float authoredStageGapSeconds = 0.3f; // provisional minimum separation between authored steps
    }

    public sealed class AICommitmentBook
    {
        public CommitmentBookParams prm = new CommitmentBookParams();
        public InvestmentCommitment Active { get; private set; }
        public readonly List<InvestmentCommitment> History = new List<InvestmentCommitment>();
        public InvestmentCommitment LastFinished { get; private set; }

        int nextCommitmentId = 1;
        int nextDecisionSerial = 1;
        float spawnerDisabledSince = -1f;
        float lastPaidActionAt = float.NegativeInfinity;

        public int AllocateDecisionSerial() { return nextDecisionSerial++; }
        public int CurrentDecisionSerial { get { return nextDecisionSerial - 1; } }
        public bool HasActive { get { return Active != null && !Active.IsTerminal; } }

        // ---------------------------------------------------------------- creation

        public InvestmentCommitment Begin(InvestmentCandidate c, int tickId, int decisionSerial, float now,
            int phaseIndex, int rosterRevision, IList<int> unitKeys, IList<string> unitNames)
        {
            InvestmentCommitment k = new InvestmentCommitment
            {
                commitmentId = nextCommitmentId++,
                originTick = tickId,
                decisionSerial = decisionSerial,
                candidateKey = c.rngKey,
                candidateKind = c.kind,
                label = c.label,
                utilityAtSelection = c.noisyUtility,
                zoneId = c.zoneId,
                synchronizationPlanId = c.synchronizationPlanId,
                anchorInstanceId = c.anchorInstanceId,
                targetId = c.targetId,
                createdTime = now,
                phaseIndexAtCreation = phaseIndex,
                rosterRevisionAtCreation = rosterRevision,
                state = CommitmentState.Funding
            };
            switch (c.kind)
            {
                case CandidateKind.Upgrade: k.kind = CommitmentKind.Upgrade; k.fundingGoal = c.totalCost; break;
                case CandidateKind.Save: k.kind = CommitmentKind.Save; break;
                default: k.kind = CommitmentKind.Spawn; break;
            }

            if (unitKeys != null)
            {
                int maxItems = Math.Max(1, prm.maxQueuedItems);
                for (int i = 0; i < unitKeys.Count; i++)
                {
                    float stageDue = c.kind == CandidateKind.AuthoredFamily
                        ? now + i * Math.Max(0.01f, prm.authoredStageGapSeconds) : now;
                    string nm = unitNames != null && i < unitNames.Count ? unitNames[i] : "";
                    if (i < maxItems)
                        k.items.Add(new ScheduledSpawnItem { unitKey = unitKeys[i], unitName = nm,
                            intendedDueTime = stageDue, actualDueTime = stageDue });
                    else
                    { k.remainingAuthoredUnitKeys.Add(unitKeys[i]); k.remainingAuthoredUnitNames.Add(nm); }
                }
            }
            Active = k;
            spawnerDisabledSince = -1f;
            return k;
        }

        /// <summary>Stage 2: overwrite an item's due time (ideal and the single noise-perturbed value).</summary>
        public void SetItemTimes(InvestmentCommitment k, int itemIndex, float intendedDue, float actualDue, float earliestFunding)
        {
            if (k == null || itemIndex < 0 || itemIndex >= k.items.Count) return;
            k.items[itemIndex].intendedDueTime = intendedDue;
            k.items[itemIndex].actualDueTime = actualDue;
            k.items[itemIndex].earliestFundingTime = earliestFunding;
        }

        // ---------------------------------------------------------------- cancellation

        public void Cancel(CancelReason reason, string detail, float now, SpendAllowanceLedger ledger, List<ExecutionEvent> events)
        {
            InvestmentCommitment c = Active;
            if (c == null || c.IsTerminal) return;
            c.state = reason == CancelReason.PlanExpired ? CommitmentState.Expired : CommitmentState.Cancelled;
            c.cancelReason = reason; c.cancelDetail = detail;
            for (int i = 0; i < c.items.Count; i++) if (!c.items[i].performed) c.items[i].skipped = true;
            if (ledger != null) ledger.ReleaseReserve();      // no phantom reservation, no phantom spend
            if (events != null)
                events.Add(new ExecutionEvent { time = now, commitmentId = c.commitmentId,
                    kind = reason == CancelReason.PlanExpired ? "Expired" : "Cancelled", detail = reason + ": " + detail });
            Finish(c);
        }

        void Finish(InvestmentCommitment c)
        {
            LastFinished = c;
            History.Add(c);
            if (History.Count > prm.historyLimit) History.RemoveAt(0);
            Active = null;
        }

        // ---------------------------------------------------------------- fast scheduler

        /// <summary>
        /// Executes whatever is due and funded RIGHT NOW.  Safe to call every frame.  Returns true when
        /// the active commitment changed state or acted (events carry the details).
        /// </summary>
        public bool Tick(float now, IAIPurchaseGateway gw, SpendAllowanceLedger ledger, int currentPhase,
            int rosterRevision, bool aiRunning, List<ExecutionEvent> events)
        {
            InvestmentCommitment c = Active;
            if (c == null) return false;
            if (c.IsTerminal) { Finish(c); return true; }

            if (!aiRunning) { Cancel(CancelReason.AiStopped, "AI stopped", now, ledger, events); return true; }

            // --- global revalidation ---------------------------------------------------------------
            if (currentPhase != c.phaseIndexAtCreation)
            {
                if (c.synchronizationPlanId >= 0)
                { Cancel(CancelReason.PhaseChanged, "phase changed while a contact plan was pending", now, ledger, events); return true; }
                string bad = FirstMissingRosterUnit(c, gw);
                if (bad != null)
                { Cancel(CancelReason.UnitNotInRoster, "phase changed; '" + bad + "' is not in the new roster", now, ledger, events); return true; }
                c.phaseIndexAtCreation = currentPhase;          // revalidated against the new roster
                c.rosterRevisionAtCreation = rosterRevision;
            }
            else if (rosterRevision != c.rosterRevisionAtCreation)
            {
                string bad = FirstMissingRosterUnit(c, gw);
                if (bad != null)
                { Cancel(CancelReason.UnitNotInRoster, "roster changed; '" + bad + "' is gone", now, ledger, events); return true; }
                c.rosterRevisionAtCreation = rosterRevision;
            }

            if (c.expiryTime < float.PositiveInfinity && now > c.expiryTime + 0.001f && HasUnperformed(c))
            { Cancel(CancelReason.PlanExpired, "predicted intersection time reached before the follow-up was sent", now, ledger, events); return true; }

            if (c.anchorInstanceId >= 0 && HasUnperformed(c) && !gw.IsAlive(c.anchorInstanceId))
            { Cancel(CancelReason.AnchorDied, "anchor " + c.anchorInstanceId + " died before the dependent purchase", now, ledger, events); return true; }
            if (c.synchronizationPlanId >= 0 && c.targetId >= 0 && HasUnperformed(c) && !gw.IsAlive(c.targetId))
            { Cancel(CancelReason.TargetGone, "shared target " + c.targetId + " died before contact", now, ledger, events); return true; }

            if (!gw.SpawningEnabled)
            {
                if (spawnerDisabledSince < 0f) spawnerDisabledSince = now;
                if (now - spawnerDisabledSince > prm.spawnerDisabledGraceSeconds)
                { Cancel(CancelReason.SpawningDisabled, "spawner disabled for more than " + prm.spawnerDisabledGraceSeconds + "s", now, ledger, events); return true; }
                return false;
            }
            spawnerDisabledSince = -1f;

            // --- execution -------------------------------------------------------------------------
            if (c.kind == CommitmentKind.Upgrade) return TickUpgrade(c, now, gw, ledger, events);
            // Explicit Save is a real no-purchase stance, not a zero-item package.
            // The OODA planner is allowed to supersede it on the next assessment.
            if (c.kind == CommitmentKind.Save) { c.state = CommitmentState.Funding; return false; }

            bool acted = false;
            int guard = Math.Max(2, prm.maxQueuedItems) + 2;
            while (guard-- > 0 && Active == c && !c.IsTerminal)
            {
                ScheduledSpawnItem item = NextItem(c);
                if (item == null)
                {
                    if (c.remainingAuthoredUnitKeys.Count > 0) { AdvanceAuthoredStage(c, now, events); acted = true; break; }
                    c.state = CommitmentState.Completed;
                    if (events != null) events.Add(new ExecutionEvent { time = now, commitmentId = c.commitmentId, kind = "Completed" });
                    ledger.ReleaseReserve();
                    Finish(c);
                    return true;
                }

                if (now < item.actualDueTime) { c.state = CommitmentState.Scheduled; break; }
                c.state = CommitmentState.DueRevalidate;

                if (!gw.UnitInCurrentRoster(item.unitKey))
                { Cancel(CancelReason.UnitNotInRoster, "'" + item.unitName + "' is not in the current roster", now, ledger, events); return true; }

                float cost = gw.UnitCost(item.unitKey);
                if (!AIMath.IsFinite(cost) || cost < 0f)
                { Cancel(CancelReason.Impossible, "invalid cost for '" + item.unitName + "'", now, ledger, events); return true; }

                // wallet capacity prerequisite (S1-06): upgrade first, never an illegal spawn
                if (cost > gw.WalletCapacity)
                {
                    float price = gw.WalletUpgradePrice;
                    if (price <= 0f && !gw.CanUpgradeWalletNow)
                    { Cancel(CancelReason.Impossible, "cost " + cost + " exceeds capacity " + gw.WalletCapacity + " and no wallet tier remains", now, ledger, events); return true; }
                    ledger.SetReserve(price);
                    c.fundingGoal = price; c.reservedAllowance = ledger.Reserved;
                    if (gw.CanUpgradeWalletNow && ledger.CanSpend(price, true))
                    {
                        float aBefore = ledger.Allowance; int mBefore = gw.Money;
                        int spent; string det;
                        if (gw.TryUpgradeWallet(out spent, out det))
                        {
                            ledger.Spend(spent); ledger.ReleaseReserve();
                            if (events != null) events.Add(new ExecutionEvent { time = now, commitmentId = c.commitmentId, kind = "UpgradedForUnit",
                                unitName = item.unitName, unitKey = item.unitKey, moneyBefore = mBefore, moneyAfter = gw.Money,
                                allowanceBefore = aBefore, allowanceAfter = ledger.Allowance, detail = det });
                            acted = true; continue;     // re-check the same item with the new capacity
                        }
                    }
                    c.state = CommitmentState.Funding;
                    break;
                }

                ledger.SetReserve(cost);
                c.fundingGoal = cost; c.reservedAllowance = ledger.Reserved;

                if (gw.CooldownRemaining(item.unitKey) > 0f || gw.Money < cost || !ledger.CanSpend(cost, true))
                { c.state = CommitmentState.Funding; break; }        // intentional saving / waiting

                int moneyBefore = gw.Money;
                float allowBefore = ledger.Allowance;
                int spawnedId; string detail;
                SpawnResultKind res = gw.TrySpawn(item.unitKey, out spawnedId, out detail);
                int moneyAfter = gw.Money;

                if (res == SpawnResultKind.Success)
                {
                    lastPaidActionAt = now;
                    item.performed = true; item.spawnedInstanceId = spawnedId; item.actualSpawnTime = now;
                    ledger.Spend(cost);                              // exactly once, after the real purchase
                    ledger.ReleaseReserve();
                    c.state = CommitmentState.SpawnSucceeded;
                    string recon = Math.Abs((moneyBefore - moneyAfter) - cost) > 0.5f
                        ? " RECONCILE-MISMATCH(real charge " + (moneyBefore - moneyAfter) + " vs cost " + cost + ")" : "";
                    if (events != null) events.Add(new ExecutionEvent { time = now, commitmentId = c.commitmentId, kind = "Spawned",
                        unitName = item.unitName, unitKey = item.unitKey, result = res, moneyBefore = moneyBefore, moneyAfter = moneyAfter,
                        allowanceBefore = allowBefore, allowanceAfter = ledger.Allowance, detail = detail + recon,
                        deviationFromIdealDue = now - item.intendedDueTime });
                    // Never burst several full-cost spawns in one Update frame.
                    // A follow-up can execute at its own scheduled time on a later scheduler tick.
                    acted = true;
                    break;
                }

                item.failureReason = res + (string.IsNullOrEmpty(detail) ? "" : ": " + detail);
                if (res == SpawnResultKind.TransientNoMoney || res == SpawnResultKind.TransientCooldown)
                { c.state = CommitmentState.Funding; break; }       // not advanced, nothing charged, retry later

                c.state = CommitmentState.SpawnFailed;
                c.cancelReason = CancelReason.FailedPermanently; c.cancelDetail = item.failureReason;
                ledger.ReleaseReserve();
                if (events != null) events.Add(new ExecutionEvent { time = now, commitmentId = c.commitmentId, kind = "SpawnFailed",
                    unitName = item.unitName, unitKey = item.unitKey, result = res, moneyBefore = moneyBefore, moneyAfter = moneyAfter,
                    allowanceBefore = allowBefore, allowanceAfter = ledger.Allowance, detail = item.failureReason });
                Finish(c);
                return true;
            }
            return acted;
        }

        bool TickUpgrade(InvestmentCommitment c, float now, IAIPurchaseGateway gw, SpendAllowanceLedger ledger, List<ExecutionEvent> events)
        {
            float price = gw.WalletUpgradePrice;
            if (price <= 0f && !gw.CanUpgradeWalletNow)
            { Cancel(CancelReason.Impossible, "no wallet tier left to buy", now, ledger, events); return true; }

            c.fundingGoal = price;
            ledger.SetReserve(price);            // the saving is explicit and protected from ordinary purchases
            c.reservedAllowance = ledger.Reserved;

            if (!gw.CanUpgradeWalletNow || !ledger.CanSpend(price, true)) { c.state = CommitmentState.Funding; return false; }

            int mBefore = gw.Money; float aBefore = ledger.Allowance;
            int spent; string det;
            bool ok = gw.TryUpgradeWallet(out spent, out det);
            if (!ok)
            {
                c.state = CommitmentState.SpawnFailed; c.cancelReason = CancelReason.FailedPermanently; c.cancelDetail = det;
                ledger.ReleaseReserve();
                if (events != null) events.Add(new ExecutionEvent { time = now, commitmentId = c.commitmentId, kind = "SpawnFailed", detail = "upgrade failed: " + det,
                    moneyBefore = mBefore, moneyAfter = gw.Money, allowanceBefore = aBefore, allowanceAfter = ledger.Allowance });
                Finish(c);
                return true;
            }
            ledger.Spend(spent); ledger.ReleaseReserve();
            c.state = CommitmentState.Completed;
            if (events != null) events.Add(new ExecutionEvent { time = now, commitmentId = c.commitmentId, kind = "UpgradedWallet",
                moneyBefore = mBefore, moneyAfter = gw.Money, allowanceBefore = aBefore, allowanceAfter = ledger.Allowance, detail = det });
            Finish(c);
            return true;
        }

        // ---------------------------------------------------------------- helpers

        static ScheduledSpawnItem NextItem(InvestmentCommitment c)
        {
            for (int i = 0; i < c.items.Count; i++)
                if (!c.items[i].performed && !c.items[i].skipped) return c.items[i];
            return null;
        }

        static bool HasUnperformed(InvestmentCommitment c)
        {
            if (c.remainingAuthoredUnitKeys.Count > 0) return true;
            return NextItem(c) != null;
        }

        static string FirstMissingRosterUnit(InvestmentCommitment c, IAIPurchaseGateway gw)
        {
            for (int i = 0; i < c.items.Count; i++)
                if (!c.items[i].performed && !gw.UnitInCurrentRoster(c.items[i].unitKey)) return c.items[i].unitName;
            for (int i = 0; i < c.remainingAuthoredUnitKeys.Count; i++)
                if (!gw.UnitInCurrentRoster(c.remainingAuthoredUnitKeys[i])) return c.remainingAuthoredUnitNames[i];
            return null;
        }

        /// <summary>Authored sequences longer than the queue depth continue in ORDERED stages, never truncated.</summary>
        void AdvanceAuthoredStage(InvestmentCommitment c, float now, List<ExecutionEvent> events)
        {
            int max = Math.Max(1, prm.maxQueuedItems);
            int moved = 0;
            while (moved < max && c.remainingAuthoredUnitKeys.Count > 0)
            {
                c.items.Add(new ScheduledSpawnItem { unitKey = c.remainingAuthoredUnitKeys[0], unitName = c.remainingAuthoredUnitNames[0],
                    intendedDueTime = now + Math.Max(0.01f, prm.authoredStageGapSeconds),
                    actualDueTime = now + Math.Max(0.01f, prm.authoredStageGapSeconds) });
                c.remainingAuthoredUnitKeys.RemoveAt(0); c.remainingAuthoredUnitNames.RemoveAt(0);
                moved++;
            }
            if (events != null) events.Add(new ExecutionEvent { time = now, commitmentId = c.commitmentId, kind = "StageAdvanced",
                detail = moved + " more authored item(s) queued; " + c.remainingAuthoredUnitKeys.Count + " remain" });
        }
    }
}
