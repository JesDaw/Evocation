// AIContactGeometry.cs -- Stage 2 helpers.  Pure C#, no UnityEngine.
//
// A PLANNING APPROXIMATION, not a game-physics replacement.  Real stopping distance, collider
// reach and the first actual attack time MUST be measured in Unity (Stage 0 / D6).  Until then the
// reach inputs are provisional (PowerMath range) and every result carries that caveat.
//
// Coordinates: local-forward.  AI spawn = 0, AI units advance toward increasing local X, incoming
// player units toward decreasing local X.  The shipping world has the AI base on the RIGHT and AI
// units moving toward -X, so LocalFrame(spawnWorldX, forwardSign = -1) converts consistently.
using System;
using System.Collections.Generic;

namespace AIEnemy
{
    public struct LocalFrame
    {
        public float spawnWorldX;
        public float forwardSign;   // -1: AI advances toward -X (the shipping layout)

        public LocalFrame(float spawnWorldX, float forwardSign)
        { this.spawnWorldX = spawnWorldX; this.forwardSign = forwardSign >= 0f ? 1f : -1f; }

        public float ToLocal(float worldX) { return (worldX - spawnWorldX) * forwardSign; }
        public float ToWorld(float localX) { return spawnWorldX + localX * forwardSign; }
    }

    public struct ContactResult
    {
        public bool valid;
        public string note;
        public bool alreadyInRange;
        public bool playerStopsFirst;
        public float aiFirstAttackTime;      // first USEFUL AI attack (absolute time)
        public float playerFirstAttackTime;  // recorded separately: player's damage clock may start earlier
        public float aiLocalXAtContact;
        public float playerLocalXAtContact;  // where the shared target stands when the AI first reaches it
        public float playerLocalXWhenStopped;// lowest X the player will occupy (its stop point)
    }

    public static class AIContactGeometry
    {
        const float Inf = float.PositiveInfinity;

        /// <summary>
        /// Two-case stopping model (roadmap 4.4).  Each unit stops moving once the other is inside its own
        /// reach.  The unit with the larger reach stops first; the other keeps approaching alone.
        /// Handles speed 0, past/overlapping positions and already-in-range starts explicitly.
        /// </summary>
        public static ContactResult Solve(float t0, float xAI, float xPlayer,
            float vAI, float vPlayer, float rAI, float rPlayer)
        {
            ContactResult r = new ContactResult();
            vAI = Math.Max(0f, vAI); vPlayer = Math.Max(0f, vPlayer);
            rAI = Math.Max(0f, rAI); rPlayer = Math.Max(0f, rPlayer);

            float s0 = xPlayer - xAI;
            bool aiFirst = rAI >= rPlayer;
            float rFirst = aiFirst ? rAI : rPlayer;
            float rSecond = aiFirst ? rPlayer : rAI;
            float vSecond = aiFirst ? vPlayer : vAI;
            r.playerStopsFirst = !aiFirst;

            float tFirst, tSecond;       // absolute times at which the first/second unit can attack
            if (s0 <= rFirst)
            {
                // already inside the longer reach: the first unit attacks now; the other closes alone
                tFirst = t0;
                r.alreadyInRange = s0 <= rSecond;
                tSecond = s0 <= rSecond ? t0 : (vSecond > 1e-6f ? t0 + (s0 - rSecond) / vSecond : Inf);
            }
            else
            {
                float closing = vAI + vPlayer;
                if (closing <= 1e-6f) { r.valid = false; r.note = "both units stationary and out of range"; return r; }
                tFirst = t0 + (s0 - rFirst) / closing;
                tSecond = rFirst - rSecond <= 0f ? tFirst
                        : (vSecond > 1e-6f ? tFirst + (rFirst - rSecond) / vSecond : Inf);
            }

            r.aiFirstAttackTime = aiFirst ? tFirst : tSecond;
            r.playerFirstAttackTime = aiFirst ? tSecond : tFirst;

            if (float.IsInfinity(r.aiFirstAttackTime))
            { r.valid = false; r.note = "AI can never close the gap (speed 0 and the player stops outside AI reach)"; return r; }

            float playerStopTime = r.playerFirstAttackTime;
            float playerMoveUntil = Math.Min(r.aiFirstAttackTime, float.IsInfinity(playerStopTime) ? r.aiFirstAttackTime : playerStopTime);
            r.aiLocalXAtContact = xAI + vAI * (r.aiFirstAttackTime - t0);
            r.playerLocalXAtContact = xPlayer - vPlayer * Math.Max(0f, playerMoveUntil - t0);
            r.playerLocalXWhenStopped = float.IsInfinity(playerStopTime)
                ? r.playerLocalXAtContact
                : xPlayer - vPlayer * Math.Max(0f, playerStopTime - t0);
            r.valid = true;
            r.note = "provisional reach inputs unless measured in Unity";
            return r;
        }

        // ---------------------------------------------------------------- spawn timing for a follow-up unit B

        /// <summary>Time B needs, from its spawn point, to enter useful range of a target at targetX.</summary>
        public static float TravelSeconds(float targetX, float reachB, float speedB, float spawnLocalX)
        {
            float dist = Math.Max(0f, targetX - reachB - spawnLocalX);
            if (dist <= 0f) return 0f;
            return speedB > 1e-6f ? dist / speedB : Inf;
        }

        /// <summary>
        /// tB = tA - (xP_at_tA - rB - xSpawnB)/vB : the LATEST spawn that still enters range by the contact time.
        /// Returns -infinity when B cannot move.
        /// </summary>
        public static float LatestUsefulSpawnTime(float tContact, float targetXAtContact, float reachB, float speedB, float spawnLocalX)
        {
            float travel = TravelSeconds(targetXAtContact, reachB, speedB, spawnLocalX);
            return float.IsInfinity(travel) ? float.NegativeInfinity : tContact - travel;
        }

        // ---------------------------------------------------------------- execution-spacing noise (spatial)

        /// <summary>
        /// Perturbs the planned contact X by a bounded signed displacement:
        ///   dx = signedUnit(-1..1) * noise(0..1) * maxDisplacement, clamped into the target's reachable path.
        /// Sampled ONCE per commitment by the caller (keyed draw).  noise 0 returns idealX exactly.
        /// </summary>
        public static float PerturbContactX(float idealX, float signedUnit, float noise, float maxDisplacement, float minX, float maxX)
        {
            float n = AIMath.Clamp01(noise);
            if (n <= 0f) return idealX;
            float lo = Math.Min(minX, maxX), hi = Math.Max(minX, maxX);
            return AIMath.Clamp(idealX + AIMath.Clamp(signedUnit, -1f, 1f) * n * Math.Max(0f, maxDisplacement), lo, hi);
        }

        /// <summary>Absolute time at which the (moving) target stands at contactX.</summary>
        public static float TargetArrivalTime(float t0, float xTargetNow, float vTarget, float contactX)
        {
            if (contactX >= xTargetNow) return t0;
            return vTarget > 1e-6f ? t0 + (xTargetNow - contactX) / vTarget : Inf;
        }

        /// <summary>Converts the (possibly displaced) contact X into B's legal due spawn time.</summary>
        public static float SpawnTimeForContactX(float t0, float xTargetNow, float vTarget,
            float contactX, float reachB, float speedB, float spawnLocalX)
        {
            float tTarget = TargetArrivalTime(t0, xTargetNow, vTarget, contactX);
            if (float.IsInfinity(tTarget)) return Inf;
            float travel = TravelSeconds(contactX, reachB, speedB, spawnLocalX);
            if (float.IsInfinity(travel)) return Inf;
            return tTarget - travel;
        }

        // ---------------------------------------------------------------- survival / same-target checks

        /// <summary>Will the anchor probably still be alive when B starts hitting?  Approximation, instrument it.</summary>
        public static bool AnchorSurvivesUntil(float anchorHp, float incomingDps, float firstIncomingHitTime, float bEnterRangeTime, float margin)
        {
            if (incomingDps <= 1e-6f) return true;
            float death = firstIncomingHitTime + Math.Max(0f, anchorHp) / incomingDps;
            return bEnterRangeTime + margin <= death;
        }

        public sealed class TargetInfo
        {
            public int instanceId;
            public float localX;
            public float speed;
            public float reach;
            public float dps;
            public float hp;
            public int zoneId = -1; // same-zone lower bound for route compatibility
            public float stopLocalX = float.NegativeInfinity; // optional: prevent extrapolation through a known stop
        }

        /// <summary>
        /// Nearest valid enemy (by distance from fromX) at `timeOffset` seconds from now, assuming each enemy keeps
        /// advancing at its own speed (it never passes below stopX).  Ties break by lower instance id.
        /// </summary>
        public static TargetInfo NearestTargetAt(float fromX, IList<TargetInfo> enemies, float timeOffset)
        {
            TargetInfo best = null;
            float bestDist = Inf;
            for (int i = 0; i < enemies.Count; i++)
            {
                TargetInfo e = enemies[i];
                if (e == null || e.hp <= 0f) continue;
                float x = Math.Max(e.stopLocalX, e.localX - e.speed * Math.Max(0f, timeOffset));
                // CPU units do not turn around to chase opponents that passed behind them.
                if (x < fromX - 0.001f) continue;
                float d = x - fromX;
                if (d < bestDist - 1e-5f || (Math.Abs(d - bestDist) <= 1e-5f && best != null && e.instanceId < best.instanceId))
                { best = e; bestDist = d; }
            }
            return best;
        }
    }

    // ===================================================================== bounded anchor search

    public sealed class AnchorOption
    {
        public int instanceId;
        public float localX, speed, reach, hp;
        public int zoneId = -1;
    }

    public sealed class FollowUpUnit
    {
        public int unitKey;
        public float reach, speed;
        public float spawnLocalX = 0f;
        public float earliestFundableTime;   // absolute; from money, allowance, cooldown and wallet capacity
    }

    [Serializable]
    public sealed class AnchorPlanParams
    {
        public float horizonSeconds = 10f;          // PROVISIONAL (roadmap ~10 s)
        public float arrivalToleranceSeconds = 1f;  // useful-window tolerance after contact
        public float survivalMarginSeconds = 0.5f;
        public int topK = 5;                        // PROVISIONAL search bound
        public float spacingNoise = 0f;             // 0..1
        public float maxDisplacement = 10f;         // world units at full noise (user example +-10)
        public bool forkBetweenSpawnAndContact = false;
    }

    public sealed class AnchorPlanEvaluation
    {
        public int anchorInstanceId;
        public int targetInstanceId;
        public ContactResult contact;
        public float idealContactX, noisyContactX;
        public float idealContactTime, noisyContactTime;
        public float anchorHp;
        public float latestUsefulSpawn;
        public float dueSpawnTime;          // after the single spacing-noise sample
        public bool feasible;
        public bool sameTargetVerified;
        public float confidence;
        public string reason = "";
    }

    public static class AIAnchorSearch
    {
        /// <summary>
        /// Evaluates every living anchor (bounded by topK AFTER ranking by earliest contact) as the partner for
        /// follow-up unit B against the nearest valid enemy.  Returns only the explored options with reasons;
        /// infeasible ones are kept so the trace can show why they were rejected.
        /// </summary>
        public static List<AnchorPlanEvaluation> Evaluate(float now, FollowUpUnit b, IList<AnchorOption> anchors,
            IList<AIContactGeometry.TargetInfo> enemies, AnchorPlanParams prm, ulong seed, int commitmentKey)
        {
            List<AnchorPlanEvaluation> results = new List<AnchorPlanEvaluation>();
            for (int i = 0; i < anchors.Count; i++)
            {
                AnchorOption a = anchors[i];
                if (a == null || a.hp <= 0f) continue;
                AnchorPlanEvaluation ev = new AnchorPlanEvaluation { anchorInstanceId = a.instanceId, anchorHp = a.hp };

                AIContactGeometry.TargetInfo target = AIContactGeometry.NearestTargetAt(a.localX, enemies, 0f);
                if (target == null) { ev.reason = "no valid enemy ahead"; results.Add(ev); continue; }
                if (a.zoneId >= 0 && target.zoneId >= 0 && a.zoneId != target.zoneId)
                { ev.reason = "anchor and target are in different MapZones; route compatibility unknown"; results.Add(ev); continue; }
                ev.targetInstanceId = target.instanceId;

                ev.contact = AIContactGeometry.Solve(now, a.localX, target.localX, a.speed, target.speed, a.reach, target.reach);
                if (!ev.contact.valid) { ev.reason = ev.contact.note; results.Add(ev); continue; }

                ev.idealContactTime = ev.contact.aiFirstAttackTime;
                ev.idealContactX = ev.contact.playerLocalXAtContact;
                results.Add(ev);
            }

            // rank by earliest contact, then keep the topK feasible-looking ones for the full test
            results.Sort(delegate (AnchorPlanEvaluation x, AnchorPlanEvaluation y)
            {
                float tx = x.contact.valid ? x.idealContactTime : float.PositiveInfinity;
                float ty = y.contact.valid ? y.idealContactTime : float.PositiveInfinity;
                int c = tx.CompareTo(ty);
                return c != 0 ? c : x.anchorInstanceId.CompareTo(y.anchorInstanceId);
            });

            int explored = 0;
            for (int i = 0; i < results.Count; i++)
            {
                AnchorPlanEvaluation ev = results[i];
                if (!ev.contact.valid) continue;
                if (explored >= Math.Max(1, prm.topK)) { ev.reason = "skipped: beyond search bound K=" + prm.topK; continue; }
                explored++;
                FinishEvaluation(ev, now, b, enemies, prm, seed, commitmentKey);
            }
            return results;
        }

        static void FinishEvaluation(AnchorPlanEvaluation ev, float now, FollowUpUnit b,
            IList<AIContactGeometry.TargetInfo> enemies, AnchorPlanParams prm, ulong seed, int commitmentKey)
        {
            if (prm.forkBetweenSpawnAndContact)
            { ev.reason = "fork between spawn and contact: no guaranteed synergy credit (AILaneSwitcher stays independent)"; ev.confidence = 0f; return; }

            if (ev.idealContactTime - now > prm.horizonSeconds)
            { ev.reason = "contact beyond the " + prm.horizonSeconds + "s horizon"; return; }

            AIContactGeometry.TargetInfo t = null;
            for (int i = 0; i < enemies.Count; i++) if (enemies[i] != null && enemies[i].instanceId == ev.targetInstanceId) { t = enemies[i]; break; }
            float vT = t != null ? t.speed : 0f;
            float xTnow = t != null ? t.localX : ev.idealContactX;

            // Single spacing-noise sample: perturb the intended contact X within the target's reachable path
            // [stop point, current X], then convert the displaced X into timing.
            float signed = AIRng.SignedUnit(seed, commitmentKey, ev.anchorInstanceId);
            ev.noisyContactX = AIContactGeometry.PerturbContactX(ev.idealContactX, signed, prm.spacingNoise,
                prm.maxDisplacement, ev.contact.playerLocalXWhenStopped, xTnow);

            // The target may stop moving BEFORE A attacks (rPlayer > rA).  Anchor contact T,
            // NOT the target's arrival at the stop point, is the shared timing reference.
            // Spacing noise changes B's desired stopping POSITION at time T; it does not
            // magically cause the target to keep walking after it has stopped.
            ev.noisyContactTime = ev.idealContactTime;
            float idealTravel = AIContactGeometry.TravelSeconds(ev.idealContactX, b.reach, b.speed, b.spawnLocalX);
            float noisyTravel = AIContactGeometry.TravelSeconds(ev.noisyContactX, b.reach, b.speed, b.spawnLocalX);
            ev.latestUsefulSpawn = ev.idealContactTime + prm.arrivalToleranceSeconds - idealTravel;
            if (float.IsInfinity(noisyTravel)) { ev.reason = "follow-up cannot reach planned contact"; return; }
            float desiredSpawn = ev.idealContactTime - noisyTravel;
            ev.dueSpawnTime = Math.Max(now, Math.Max(desiredSpawn, b.earliestFundableTime));

            // B's actual *useful* range entry is against the original enemy contact position,
            // not the noise-displaced position.  This yields early/late arrival errors.
            float bArrival = ev.dueSpawnTime + idealTravel;
            float bFrontX = Math.Max(b.spawnLocalX, ev.idealContactX - b.reach);
            // Unlike straight-line pursuit, the chosen player target stops when A reaches range.
            // Apply that known stop locally, without mutating the shared enemy list.
            List<AIContactGeometry.TargetInfo> predictedEnemies = new List<AIContactGeometry.TargetInfo>();
            foreach (AIContactGeometry.TargetInfo source in enemies)
            {
                if (source == null) continue;
                predictedEnemies.Add(new AIContactGeometry.TargetInfo {
                    instanceId = source.instanceId, localX = source.localX, speed = source.speed,
                    reach = source.reach, dps = source.dps, hp = source.hp,
                    zoneId = source.zoneId,
                    stopLocalX = source.instanceId == ev.targetInstanceId
                        ? Math.Max(source.stopLocalX, ev.contact.playerLocalXWhenStopped) : source.stopLocalX
                });
            }
            AIContactGeometry.TargetInfo nearestForB = AIContactGeometry.NearestTargetAt(bFrontX,
                predictedEnemies, bArrival - now);
            ev.sameTargetVerified = nearestForB != null && nearestForB.instanceId == ev.targetInstanceId;

            if (float.IsNegativeInfinity(ev.latestUsefulSpawn)) { ev.reason = "follow-up cannot move"; return; }
            if (b.earliestFundableTime > ev.latestUsefulSpawn + 1e-4f)
            { ev.reason = "cannot be funded / off cooldown before the useful window (earliest " + b.earliestFundableTime.ToString("F1") + " > latest " + ev.latestUsefulSpawn.ToString("F1") + ")"; return; }
            if (bArrival > ev.idealContactTime + prm.arrivalToleranceSeconds)
            { ev.reason = "follow-up arrives outside useful contact tolerance"; return; }
            if (!AIContactGeometry.AnchorSurvivesUntil(ev.anchorHp, t != null ? t.dps : 0f,
                ev.contact.playerFirstAttackTime, bArrival, prm.survivalMarginSeconds))
            { ev.reason = "anchor unlikely to survive until follow-up joins"; return; }
            if (!ev.sameTargetVerified)
            { ev.reason = "follow-up would probably attack a nearer enemy: same-target synergy not guaranteed"; ev.confidence = 0.25f; return; }

            ev.feasible = true;
            ev.confidence = 0.75f;   // provisional: reach/stop distances are not yet measured in Unity
            ev.reason = "feasible (provisional reach inputs)";
        }
    }

    // ===================================================================== temporary plan book

    /// <summary>
    /// Owns SynchronizationPlan lifetimes.  A plan is a temporary relationship, never a persistent group:
    /// it expires at the predicted intended intersection time; its units remain observable via MapZone.
    /// </summary>
    public sealed class AISyncPlanBook
    {
        readonly List<SynchronizationPlan> plans = new List<SynchronizationPlan>();
        int nextId = 1;
        public IList<SynchronizationPlan> All { get { return plans; } }

        public SynchronizationPlan Create(float now, int anchorInstanceId, int targetInstanceId, int zoneId,
            float idealX, float noisyX, float idealTime, float noisyTime, float confidence)
        {
            SynchronizationPlan p = new SynchronizationPlan
            {
                planId = nextId++, anchorInstanceId = anchorInstanceId, targetInstanceId = targetInstanceId,
                zoneId = zoneId, createdTime = now, idealContactX = idealX, noisyContactX = noisyX,
                idealContactTime = idealTime, noisyContactTime = noisyTime,
                expiryTime = idealTime,            // planner relationship ends at intended intersection time
                confidence = confidence
            };
            plans.Add(p);
            if (plans.Count > 400) plans.RemoveAt(0);
            return p;
        }

        public SynchronizationPlan Get(int id)
        {
            for (int i = 0; i < plans.Count; i++) if (plans[i].planId == id) return plans[i];
            return null;
        }

        public void End(SynchronizationPlan p, CancelReason reason, string detail)
        {
            if (p == null || !p.active) return;
            p.active = false; p.endReason = reason; p.endDetail = detail;
        }

        /// <summary>Expires/cancels plans.  Returns how many ended this call.</summary>
        public int Tick(float now, Func<int, bool> isAlive)
        {
            int ended = 0;
            for (int i = 0; i < plans.Count; i++)
            {
                SynchronizationPlan p = plans[i];
                if (!p.active) continue;
                if (p.anchorInstanceId >= 0 && isAlive != null && !isAlive(p.anchorInstanceId))
                { End(p, CancelReason.AnchorDied, "anchor " + p.anchorInstanceId + " is dead or missing"); ended++; continue; }
                if (p.targetInstanceId >= 0 && isAlive != null && !isAlive(p.targetInstanceId))
                { End(p, CancelReason.TargetGone, "target " + p.targetInstanceId + " is dead or missing"); ended++; continue; }
                if (now >= p.expiryTime)
                { End(p, CancelReason.PlanExpired, "predicted intersection time reached"); ended++; }
            }
            return ended;
        }

        public void CancelAll(CancelReason reason, string detail)
        {
            for (int i = 0; i < plans.Count; i++) End(plans[i], reason, detail);
        }
    }
}
