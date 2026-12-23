using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Position-aware event forecast for one CPU on each side. This is kept separate from
/// the production aggregate forecast until it is validated against held-out Unity trials.
/// </summary>
internal static class ExpectedOutcomeDuelSimulator
{
    const float MinimumActionRecoverySeconds = 0.02f;
    const float ProjectileHitDistance = 0.2f;
    const float MeterEpsilon = 0.0001f;

    sealed class UnitState
    {
        public ExpectedOutcomeCalculator.CombatProfile profile;
        public float x;
        public float hp;
        public float knockbackMeter;
        public bool knockedBack;
        public float knockbackStartedAt;
        public float knockbackEndsAt;
        public float knockbackStartX;
        public float slideDirection;
        public float[] cooldowns;
        public int currentAction = -1;
        public float actionStartedAt;
        public float hitAttemptAt;
        public float actionEndsAt;
        public bool hitAttempted;

        public UnitState(ExpectedOutcomeCalculator.CombatProfile source)
        {
            profile = source;
            x = source.startingX;
            hp = Mathf.Max(0f, source.hp);
            knockbackMeter = Mathf.Max(0f, source.initialKnockbackMeter);
            cooldowns = new float[source.offensiveActions != null ? source.offensiveActions.Count : 0];
        }

        public bool IsDead => hp <= 0f;
        public bool IsActionBusy => currentAction >= 0;

        public void TickCooldowns(float deltaTime)
        {
            for (int i = 0; i < cooldowns.Length; i++)
                cooldowns[i] = Mathf.Max(0f, cooldowns[i] - deltaTime);
        }

        public float GetSlideSpeed(float normalizedTime)
        {
            AnimationCurve curve = profile.knockbackSpeedCurve;
            if (curve == null || curve.length == 0)
                return Mathf.Max(0f, profile.knockbackDefaultSpeed);
            return Mathf.Max(0f, curve.Evaluate(Mathf.Clamp01(normalizedTime)));
        }
    }

    sealed class ProjectileState
    {
        public int attackerIndex;
        public int targetIndex;
        public ExpectedOutcomeCalculator.OffensiveActionProfile action;
        public float startX;
        public float currentX;
        public float lastKnownTargetX;
        public float progress;
        public float aliveTime;
        public bool destroyed;
        public ExpectedOutcomeCalculator.DuelEventTrace launchTrace;
    }

    struct PendingHit
    {
        public int attackerIndex;
        public int targetIndex;
        public float damage;
        public float knockback;
        public ExpectedOutcomeCalculator.DuelEventTrace trace;
        public ExpectedOutcomeCalculator.OffensiveActionProfile action;
        public string eventType;
    }

    public static ExpectedOutcomeCalculator.DetailedForecast Evaluate(
        ExpectedOutcomeCalculator.CombatProfile aiProfile,
        ExpectedOutcomeCalculator.CombatProfile playerProfile,
        float simulationStepSeconds,
        float timeLimitSeconds)
    {
        float step = Mathf.Clamp(simulationStepSeconds, 0.005f, 0.1f);
        float timeLimit = Mathf.Max(step, timeLimitSeconds);
        var units = new[] { new UnitState(aiProfile), new UnitState(playerProfile) };
        var projectiles = new List<ProjectileState>();
        var eventTrace = new List<ExpectedOutcomeCalculator.DuelEventTrace>();

        float firstActionStart = float.NaN;
        float firstAiActionStart = float.NaN;
        float firstPlayerActionStart = float.NaN;
        float firstKnockbackTime = float.NaN;
        float firstPostKnockbackHitTime = float.NaN;
        float firstEngagementReentryTime = float.NaN;
        float aiOpeningDamage = 0f;
        float playerOpeningDamage = 0f;
        int hitCount = 0;
        int knockbackCount = 0;
        float endTime = timeLimit;
        bool resolved = false;

        var pendingHits = new List<PendingHit>(4);
        for (float now = 0f; now <= timeLimit + step * 0.5f; now += step)
        {
            for (int i = 0; i < units.Length; i++)
            {
                UnitState unit = units[i];
                if (unit.knockedBack && now + MeterEpsilon >= unit.knockbackEndsAt)
                {
                    var knockbackEnd = CreateTraceEvent(eventTrace, units, i, now, "KnockbackEnd", null, -1);
                    knockbackEnd.knockbackDurationSeconds = Mathf.Max(0f, now - unit.knockbackStartedAt);
                    knockbackEnd.knockbackSlideDistance = Mathf.Abs(unit.x - unit.knockbackStartX);
                    unit.knockedBack = false;
                    unit.knockbackMeter = Mathf.Max(0f, unit.profile.knockbackThreshold);
                }

                if (unit.knockedBack)
                {
                    unit.TickCooldowns(step);
                    float knockbackDurationSeconds = Mathf.Max(step, unit.profile.knockbackDuration);
                    float normalized = (now - unit.knockbackStartedAt) / knockbackDurationSeconds;
                    unit.x += unit.slideDirection * unit.GetSlideSpeed(normalized) * step;
                }
                else if (!unit.IsActionBusy && !unit.IsDead)
                {
                    unit.TickCooldowns(step);
                }

                if (unit.IsActionBusy && !unit.hitAttempted && now + MeterEpsilon >= unit.hitAttemptAt)
                {
                    unit.hitAttempted = true;
                    UnitState target = units[1 - i];
                    var action = unit.profile.offensiveActions[unit.currentAction];
                    float distanceAtAttempt = Mathf.Abs(target.x - unit.x);
                    bool inHitRange = !target.IsDead && distanceAtAttempt <= action.hitRange + MeterEpsilon;
                    var attemptTrace = CreateTraceEvent(eventTrace, units, i, now,
                        inHitRange ? "HitAttemptInRange" : "HitAttemptMiss", action, unit.currentAction);
                    attemptTrace.separation = distanceAtAttempt;
                    if (inHitRange)
                    {
                        if (action.isProjectile)
                        {
                            // CombatLogic counts a valid projectile launch as a successful action
                            // for cooldown purposes, even though damage arrives at impact.
                            unit.cooldowns[unit.currentAction] = action.cooldownSeconds;
                            attemptTrace.cooldownAfterSeconds = unit.cooldowns[unit.currentAction];
                            if (action.projectileSpeed > 0f && action.projectileMaxTravelTime > 0f && !target.knockedBack)
                            {
                                var launchTrace = CreateTraceEvent(eventTrace, units, i, now, "ProjectileLaunch", action, unit.currentAction);
                                launchTrace.cooldownBeforeSeconds = attemptTrace.cooldownBeforeSeconds;
                                launchTrace.cooldownAfterSeconds = unit.cooldowns[unit.currentAction];
                                projectiles.Add(new ProjectileState
                                {
                                    attackerIndex = i,
                                    targetIndex = 1 - i,
                                    action = action,
                                    startX = unit.x,
                                    currentX = unit.x,
                                    lastKnownTargetX = target.x,
                                    launchTrace = launchTrace
                                });
                            }
                        }
                        else
                        {
                            pendingHits.Add(new PendingHit
                            {
                                attackerIndex = i,
                                targetIndex = 1 - i,
                                damage = action.damagePerHit,
                                knockback = action.knockbackPerHit,
                                trace = CreateTraceEvent(eventTrace, units, i, now, "MeleeImpact", action, unit.currentAction),
                                action = action,
                                eventType = "MeleeImpact"
                            });
                            unit.cooldowns[unit.currentAction] = action.cooldownSeconds;
                            pendingHits[pendingHits.Count - 1].trace.cooldownAfterSeconds = unit.cooldowns[unit.currentAction];
                        }
                    }
                }

                if (unit.IsActionBusy && now + MeterEpsilon >= unit.actionEndsAt)
                {
                    CreateTraceEvent(eventTrace, units, i, now, "ActionRecoveryEnd",
                        unit.profile.offensiveActions[unit.currentAction], unit.currentAction);
                    unit.currentAction = -1;
                }
            }

            for (int i = projectiles.Count - 1; i >= 0; i--)
            {
                ProjectileState projectile = projectiles[i];
                UnitState target = units[projectile.targetIndex];
                projectile.aliveTime += step;
                if (target.IsDead || projectile.aliveTime >= projectile.action.projectileMaxTravelTime)
                {
                    projectiles.RemoveAt(i);
                    continue;
                }

                if (!target.knockedBack)
                    projectile.lastKnownTargetX = target.x;

                float totalDistance = Mathf.Max(0.01f, Mathf.Abs(projectile.lastKnownTargetX - projectile.startX));
                float speedMultiplier = projectile.action.projectileSpeedCurve != null
                    ? projectile.action.projectileSpeedCurve.Evaluate(Mathf.Clamp01(projectile.progress))
                    : 1f;
                if (Mathf.Abs(speedMultiplier) < 0.01f) speedMultiplier = 1f;
                projectile.progress += projectile.action.projectileSpeed * Mathf.Max(0f, speedMultiplier) * step / totalDistance;
                float clampedProgress = Mathf.Clamp01(projectile.progress);
                projectile.currentX = Mathf.Lerp(projectile.startX, projectile.lastKnownTargetX, clampedProgress);

                bool reachedTargetEnd = Mathf.Abs(projectile.currentX - projectile.lastKnownTargetX) <= ProjectileHitDistance ||
                    projectile.progress >= 1f;
                bool hitLiveTarget = !target.knockedBack &&
                    Mathf.Abs(projectile.currentX - target.x) <= ProjectileHitDistance;
                if (hitLiveTarget || reachedTargetEnd)
                {
                    if (hitLiveTarget)
                    {
                        var impactTrace = CreateTraceEvent(eventTrace, units, projectile.attackerIndex, now,
                            "ProjectileImpact", projectile.action, -1);
                        impactTrace.projectileTravelSeconds = projectile.aliveTime;
                        pendingHits.Add(new PendingHit
                        {
                            attackerIndex = projectile.attackerIndex,
                            targetIndex = projectile.targetIndex,
                            damage = projectile.action.damagePerHit,
                            knockback = projectile.action.knockbackPerHit,
                            trace = impactTrace,
                            action = projectile.action,
                            eventType = "ProjectileImpact"
                        });
                        if (projectile.launchTrace != null)
                            projectile.launchTrace.projectileTravelSeconds = projectile.aliveTime;
                    }
                    projectiles.RemoveAt(i);
                }
            }

            if (pendingHits.Count > 0)
            {
                bool[] wasKnockedBack = { units[0].knockedBack, units[1].knockedBack };
                float[] knockbackAccumulated = { 0f, 0f };
                float[] knockbackMetersBefore = { units[0].knockbackMeter, units[1].knockbackMeter };
                int[] knockbackSource = { -1, -1 };
                foreach (PendingHit hit in pendingHits)
                {
                    UnitState target = units[hit.targetIndex];
                    if (target.IsDead) continue;
                    if (hit.trace != null)
                    {
                        hit.trace.targetHpBefore = target.hp;
                        hit.trace.targetKnockbackMeterBefore = target.knockbackMeter;
                    }
                    target.hp = Mathf.Max(0f, target.hp - hit.damage);
                    if (hit.trace != null) hit.trace.targetHpAfter = target.hp;
                    if (hit.damage > 0f || hit.knockback > 0f)
                        hitCount++;
                    if (!wasKnockedBack[hit.targetIndex])
                    {
                        knockbackAccumulated[hit.targetIndex] += hit.knockback;
                        if (knockbackSource[hit.targetIndex] < 0 &&
                            (hit.knockback > 0f || (target.profile.knockbackThreshold <= 0f && hit.damage > 0f)))
                            knockbackSource[hit.targetIndex] = hit.attackerIndex;
                    }

                    if (float.IsNaN(firstPostKnockbackHitTime) && !float.IsNaN(firstKnockbackTime) && hit.damage > 0f)
                        firstPostKnockbackHitTime = now;

                    if (float.IsNaN(firstKnockbackTime))
                    {
                        if (hit.attackerIndex == 0) aiOpeningDamage += hit.damage;
                        else playerOpeningDamage += hit.damage;
                    }
                }

                for (int i = 0; i < units.Length; i++)
                {
                    UnitState target = units[i];
                    if (target.IsDead || target.knockedBack || knockbackSource[i] < 0) continue;

                    target.knockbackMeter -= knockbackAccumulated[i];
                    bool thresholdReached = target.profile.knockbackThreshold <= 0f || target.knockbackMeter <= 0f;
                    if (thresholdReached)
                    {
                        int attackerIndex = knockbackSource[i];
                        StartKnockback(target, units[attackerIndex].x, now);
                        knockbackCount++;
                        if (float.IsNaN(firstKnockbackTime)) firstKnockbackTime = now;
                        var knockbackTrace = CreateTraceEvent(eventTrace, units, i, now,
                            "KnockbackStart", null, -1);
                        knockbackTrace.targetKnockbackMeterBefore = knockbackMetersBefore[i];
                        knockbackTrace.targetKnockbackMeterAfter = target.knockbackMeter;
                        knockbackTrace.knockbackAmount = knockbackAccumulated[i];
                        knockbackTrace.knockbackDurationSeconds = target.profile.knockbackDuration;
                        knockbackTrace.knockbackSlideDistance = EstimateSlideDistance(target.profile);
                    }
                }
                foreach (PendingHit hit in pendingHits)
                    if (hit.trace != null)
                        hit.trace.targetKnockbackMeterAfter = units[hit.targetIndex].knockbackMeter;
                pendingHits.Clear();
            }

            float separation = Mathf.Abs(units[1].x - units[0].x);
            if (!float.IsNaN(firstKnockbackTime) && float.IsNaN(firstEngagementReentryTime) &&
                now >= firstKnockbackTime && separation <= Mathf.Max(units[0].profile.engagementRange, units[1].profile.engagementRange))
            {
                firstEngagementReentryTime = now;
                var reentryTrace = CreateTraceEvent(eventTrace, units, 0, now, "EngagementReentry", null, -1);
                reentryTrace.actorSide = "Either";
            }

            if (units[0].IsDead || units[1].IsDead)
            {
                endTime = now;
                resolved = true;
                break;
            }

            float[] positionsAtDecision = { units[0].x, units[1].x };
            for (int i = 0; i < units.Length; i++)
            {
                UnitState unit = units[i];
                if (unit.IsDead || unit.knockedBack || unit.IsActionBusy) continue;

                UnitState target = units[1 - i];
                float distance = Mathf.Abs(positionsAtDecision[1 - i] - positionsAtDecision[i]);
                if (distance > unit.profile.engagementRange)
                {
                    float direction = Mathf.Sign(positionsAtDecision[1 - i] - positionsAtDecision[i]);
                    unit.x = positionsAtDecision[i] + direction * unit.profile.moveSpeed * step;
                    continue;
                }

                if (unit.profile.offensiveActions == null) continue;
                int readyAction = -1;
                for (int actionIndex = 0; actionIndex < unit.profile.offensiveActions.Count; actionIndex++)
                {
                    if (unit.cooldowns[actionIndex] > MeterEpsilon) continue;
                    readyAction = actionIndex; // Actions are sorted highest priority first.
                    break;
                }
                if (readyAction < 0) continue;

                var action = unit.profile.offensiveActions[readyAction];
                var actionStartTrace = CreateTraceEvent(eventTrace, units, i, now, "ActionStart", action, readyAction);
                actionStartTrace.cooldownBeforeSeconds = unit.cooldowns[readyAction];
                unit.currentAction = readyAction;
                unit.actionStartedAt = now;
                unit.hitAttemptAt = now + Mathf.Max(0f, unit.profile.attackStartupSeconds);
                unit.actionEndsAt = unit.hitAttemptAt + Mathf.Max(MinimumActionRecoverySeconds, unit.profile.attackRecoverySeconds);
                unit.hitAttempted = false;

                if (float.IsNaN(firstActionStart)) firstActionStart = now;
                if (i == 0 && float.IsNaN(firstAiActionStart)) firstAiActionStart = now;
                if (i == 1 && float.IsNaN(firstPlayerActionStart)) firstPlayerActionStart = now;
            }
        }

        float initialAiHp = Mathf.Max(0f, aiProfile.hp);
        float initialPlayerHp = Mathf.Max(0f, playerProfile.hp);
        float aiFraction = initialAiHp > 0f ? Mathf.Clamp01(units[0].hp / initialAiHp) : 0f;
        float playerFraction = initialPlayerHp > 0f ? Mathf.Clamp01(units[1].hp / initialPlayerHp) : 0f;
        float margin = Mathf.Clamp(playerFraction - aiFraction, -1f, 1f);
        float duration = float.IsNaN(firstActionStart)
            ? float.PositiveInfinity
            : resolved ? Mathf.Max(0f, endTime - firstActionStart) : float.PositiveInfinity;

        foreach (ExpectedOutcomeCalculator.DuelEventTrace trace in eventTrace)
            trace.timeFromFirstAttackSeconds = float.IsNaN(firstActionStart)
                ? float.NaN
                : trace.timeFromTrialStartSeconds - firstActionStart;

        return new ExpectedOutcomeCalculator.DetailedForecast
        {
            signedHealthMargin = margin,
            winner = margin > 0.0001f ? ExpectedOutcomeCalculator.ForecastWinner.Player :
                margin < -0.0001f ? ExpectedOutcomeCalculator.ForecastWinner.AI : ExpectedOutcomeCalculator.ForecastWinner.DrawOrUndetermined,
            aiInitialHp = initialAiHp,
            playerInitialHp = initialPlayerHp,
            aiPredictedRemainingHp = units[0].hp,
            playerPredictedRemainingHp = units[1].hp,
            aiPredictedRemainingFraction = aiFraction,
            playerPredictedRemainingFraction = playerFraction,
            aiEffectiveDps = aiProfile.dps,
            playerEffectiveDps = playerProfile.dps,
            aiAverageCycleSeconds = aiProfile.cycleSeconds,
            playerAverageCycleSeconds = playerProfile.cycleSeconds,
            aiFirstHitStartupSeconds = aiProfile.attackStartupSeconds,
            playerFirstHitStartupSeconds = playerProfile.attackStartupSeconds,
            aiOpeningLeadSeconds = !float.IsNaN(firstAiActionStart) && !float.IsNaN(firstPlayerActionStart)
                ? Mathf.Max(0f, firstPlayerActionStart - firstAiActionStart) : 0f,
            playerOpeningLeadSeconds = !float.IsNaN(firstAiActionStart) && !float.IsNaN(firstPlayerActionStart)
                ? Mathf.Max(0f, firstAiActionStart - firstPlayerActionStart) : 0f,
            openingLeadDurationSeconds = !float.IsNaN(firstAiActionStart) && !float.IsNaN(firstPlayerActionStart)
                ? Mathf.Abs(firstAiActionStart - firstPlayerActionStart) : 0f,
            aiOpeningDamage = aiOpeningDamage,
            playerOpeningDamage = playerOpeningDamage,
            predictedBattleDurationSeconds = duration,
            predictedFirstPostKnockbackHitDelaySeconds = !float.IsNaN(firstKnockbackTime) && !float.IsNaN(firstPostKnockbackHitTime)
                ? firstPostKnockbackHitTime - firstKnockbackTime : float.PositiveInfinity,
            predictedEngagementReentryDelaySeconds = !float.IsNaN(firstKnockbackTime) && !float.IsNaN(firstEngagementReentryTime)
                ? firstEngagementReentryTime - firstKnockbackTime : float.PositiveInfinity,
            predictedHitCount = hitCount,
            predictedKnockbackCount = knockbackCount,
            eventTrace = eventTrace,
            usesPositionedDuelSimulation = true,
            usesAggregateTeamApproximation = false,
            durationIsFinite = !float.IsInfinity(duration) && !float.IsNaN(duration)
        };
    }

    static void StartKnockback(UnitState target, float attackerX, float now)
    {
        target.knockedBack = true;
        target.knockbackStartedAt = now;
        target.knockbackEndsAt = now + Mathf.Max(0.01f, target.profile.knockbackDuration);
        target.knockbackStartX = target.x;
        float awayDirection = Mathf.Sign(target.x - attackerX);
        target.slideDirection = Mathf.Approximately(awayDirection, 0f) ? 1f : awayDirection;
        target.knockbackMeter = Mathf.Max(0f, target.profile.knockbackThreshold);
        // Knockback cancels the attack sequence. A cooldown already set by a simultaneous
        // successful hit remains and continues ticking during knockback.
        target.currentAction = -1;
        target.hitAttempted = false;
    }

    static ExpectedOutcomeCalculator.DuelEventTrace CreateTraceEvent(
        List<ExpectedOutcomeCalculator.DuelEventTrace> trace,
        UnitState[] units,
        int actorIndex,
        float timeSeconds,
        string eventType,
        ExpectedOutcomeCalculator.OffensiveActionProfile? action,
        int actionIndex)
    {
        UnitState actor = units[Mathf.Clamp(actorIndex, 0, units.Length - 1)];
        UnitState target = units[1 - Mathf.Clamp(actorIndex, 0, units.Length - 1)];
        var row = new ExpectedOutcomeCalculator.DuelEventTrace
        {
            timeFromTrialStartSeconds = timeSeconds,
            eventType = eventType,
            actorSide = actorIndex == 0 ? "AI" : "Player",
            targetSide = actorIndex == 0 ? "Player" : "AI",
            actorX = actor.x,
            targetX = target.x,
            separation = Mathf.Abs(target.x - actor.x),
            engagementRange = actor.profile.engagementRange,
            actorMoveSpeed = actor.profile.moveSpeed,
            targetMoveSpeed = target.profile.moveSpeed,
            attackStartupSeconds = actor.profile.attackStartupSeconds,
            attackRecoverySeconds = actor.profile.attackRecoverySeconds,
            configuredCooldownSeconds = action.HasValue ? action.Value.cooldownSeconds : float.NaN,
            actorHpBefore = actor.hp,
            actorHpAfter = actor.hp,
            targetHpBefore = target.hp,
            targetHpAfter = target.hp,
            targetKnockbackMeterBefore = target.knockbackMeter,
            targetKnockbackMeterAfter = target.knockbackMeter,
            knockbackThreshold = target.profile.knockbackThreshold,
            knockbackDurationSeconds = target.profile.knockbackDuration
        };
        if (action.HasValue)
        {
            row.actionName = action.Value.actionName;
            row.attackHitRange = action.Value.hitRange;
            row.damage = action.Value.damagePerHit;
            row.knockbackAmount = action.Value.knockbackPerHit;
            row.cooldownBeforeSeconds = actionIndex >= 0 && actionIndex < actor.cooldowns.Length
                ? actor.cooldowns[actionIndex]
                : float.NaN;
            row.cooldownAfterSeconds = float.NaN;
        }
        else
        {
            row.actionName = string.Empty;
            row.attackHitRange = float.NaN;
            row.damage = float.NaN;
            row.knockbackAmount = float.NaN;
            row.cooldownBeforeSeconds = float.NaN;
            row.cooldownAfterSeconds = float.NaN;
        }
        row.projectileTravelSeconds = float.NaN;
        row.knockbackSlideDistance = float.NaN;
        trace.Add(row);
        return row;
    }

    static float EstimateSlideDistance(ExpectedOutcomeCalculator.CombatProfile profile)
    {
        float duration = Mathf.Max(0f, profile.knockbackDuration);
        if (duration <= 0f) return 0f;
        const int sampleCount = 32;
        float step = duration / sampleCount;
        float distance = 0f;
        for (int i = 0; i < sampleCount; i++)
        {
            float normalized = (i + 0.5f) / sampleCount;
            AnimationCurve curve = profile.knockbackSpeedCurve;
            float speed = curve != null && curve.length > 0
                ? curve.Evaluate(normalized)
                : profile.knockbackDefaultSpeed;
            distance += Mathf.Max(0f, speed) * step;
        }
        return distance;
    }
}
