# Enemy AI Script Roles

Reference for the enemy AI workstream. Roles below come from the supplied `AI_System_Full_Script_Inventory_2026-12-21.md`, checked against the current project source tree where available. The inventory itself says it was assembled from prior packages and is not a current-project scan; its descriptions are treated as reference material, not task instructions. This document records current understanding and does not certify runtime behavior or scene wiring.

## Main decision and purchase path

| Script | Role |
|---|---|
| `Execution/AILevelHarness.cs` | Unity-facing brain and coordinator. Samples units/world/economy, builds and scores investment candidates, runs decisions and commitments, invokes the purchase gateway, tracks decision/execution history, and exposes CSV export. Also contains `UnityGateway`, `CharacterCooldownHandler`, and `CharacterUtility`. |
| `Configuration/AIClan.cs` | ScriptableObject personality/configuration: phases and rosters, activity/reactivity/adaptation, difficulty, curves, compositions, and routing preferences. |
| `AIContractsV1.cs` | Shared AI data contracts and interfaces for snapshots, candidates, operational state, commitments, funding, decisions, threat policy, and purchase gateway. |
| `AIRng.cs` | Seeded keyed randomness for repeatable decision noise, execution variation, and authored draws; also provides `AIMath`. |
| `AIOperationalPolicy.cs` | Computes reactivity/activity/spend allowance and threat evaluation; contains the virtual `SpendAllowanceLedger`. The ledger controls AI permission to spend, while `Money` remains actual currency state. |
| `AIUtilityModel.cs` | Scores/ranks military and upgrade investments, blends reactive and proactive value, discounts funding delay, adds continuation/noise, and builds proactive reference compositions. Contains `UpgradeMath` and `AIProactiveReference`. |
| `AICommitmentBook.cs` | Saves and schedules committed purchases, manages ordered spawn queues and cancellation, executes through the sole gateway, and records execution events. |
| `AIContactGeometry.cs` | Estimates travel/contact timing and candidate anchor/target positions; includes anchor search and temporary synchronization-plan lifecycle. Physical estimates need validation against Unity movement/combat. |
| `AIAuthoredFamily.cs` | Validates authored ordered compositions against current roster, draws a valid template deterministically, creates its candidate, and governs emergency upgrade-reserve release. |
| `AIStallInvestmentPlanner.cs` | Forecasts bounded blocker-then-save options and weighs time gained against financing delay; it proposes candidates and does not purchase. |

## World, economy, and routing inputs

| Script | Role |
|---|---|
| `Evaluation/ExpectedOutcomeCalculator.cs` | Lanchester-inspired expected combat outcome and marginal candidate effect. Raw outcome is positive for the player. Used in reactive scoring and zone comparisons; coefficients remain a validation target. |
| `Evaluation/UnitTracker.cs` | Observes living armies and zones, computes overall/zone outcomes and threat measures, and exposes AI base health/transforms to the harness. |
| `Routing/MapZone.cs` | Scene component tracking units in a map region and providing localized expected-outcome comparisons. Zone IDs should be checked in multi-zone scenes. |
| `LevelResources/Money.cs` | Authoritative player/AI money, income, capacity, and paid wallet upgrades. |
| `SpawnCharacter/SpawnObjects.cs` | Production spawn path and prefab integration. `Spawn()` is paid; `SpawnCPU()` is a direct controlled-simulation path that does not charge money. |
| `Routing/AILaneSwitcher.cs` | Independent lane/fork routing based on local advantage and preferences; separate from unit purchase decisions. |

## Decision diagnostics and editor tools

| Script | Role |
|---|---|
| `Diagnostics/AIUnifiedCSV.cs` | Current unified candidate/event/threat export for decisions, purchases, commitment changes, and threat inputs; autosaves on normal stop and supports explicit export paths. |
| `Diagnostics/Editor/AIUnifiedCSVMenu.cs` | Editor menu for exporting/copying/opening unified CSV output. |
| `Diagnostics/AIDecisionRecorder.cs` | Legacy bounded M6 tick/plan recorder; harness compatibility capture uses it. Separate from the unified decision history. |
| `Diagnostics/AIDecisionSnapshots.cs` | Legacy per-tick/candidate/pass records, enums, and captured utility inputs. |
| `Diagnostics/AIUnitSnapshots.cs` | Legacy captured asset stats and derived balance measures for unit provenance export. |
| `Diagnostics/AIPlanSnapshots.cs` | Legacy plan, pair-ranking, event, and stage-tick record types. |
| `Diagnostics/AIDecisionDiagnostics.cs` | Reports diagnostic information/warnings from recorded ticks; does not choose actions. |
| `Diagnostics/Editor/AIDecisionInspectorWindow.cs` | Editor viewer for legacy decision candidates/history; its schema and utility meaning differ from unified investment scoring. |
| `Diagnostics/AIDecisionExporter.cs` | Legacy four-file ticks/candidates/units/session CSV export. Distinct from unified CSV. |
| `Diagnostics/Editor/AIOperationalCSVExporter.cs` | Legacy shadow operational comparison export. |
| `Diagnostics/Editor/AIPlanDiagnosticsExporter.cs` | Legacy plan/pair/event/tick export. |
| `Diagnostics/Editor/AITacticalPlanCSVExporter.cs` | Exports legacy tactical executor plan history. |
| `Diagnostics/Editor/AITacticalPlanExecutorEditor.cs` | Custom inspector for the legacy tactical executor. |

## Legacy decision/planning code

| Script | Role |
|---|---|
| `Evaluation/AIUnitEvaluator.cs` | Earlier single-unit utility/scoring engine with budget, cooldown, and predicted outcome components; superseded for unified candidate scoring. Search dependencies before removal. |
| `Planning/AIStrategicDirector.cs` | Earlier strategic objective/composition chooser; inventory reports it disabled by the unified harness on the same object, retained for compatibility. |
| `Planning/AITacticalPlan.cs` | Legacy ordered plan candidate data model. |
| `Execution/AITacticalPlanExecutor.cs` | Legacy multi-unit plan holder/executor and stage/history tracking; inventory reports same-object disabling by unified harness. Old tools may still depend on its type. |
| `Diagnostics/AIOperationalObserver.cs` | Legacy read-only analysis of alternative operating choices; inventory reports it disabled beside the unified harness, while its exporter remains. |
| `SpawnScoring.cs` (`SpawnScorer`) | Earlier zone-level marginal spawn estimator using `ExpectedOutcomeCalculator`; current active references are uncertain. |

## Balance and evaluation tooling

| Script | Role |
|---|---|
| `Utilities/Balancing system/BalanceSimulationRunner.cs` | Stage 0 individual-stat experiments using real CPU trials and synthetic sweeps, regression fitting, and CSV diagnostics; includes opt-in asset writing. Selective replay patch application is unverified by the inventory. |
| `Utilities/Balancing system/BalanceConfig.cs` | ScriptableObject holding anchor unit/cost, fitted combat/ground/stall elasticities, and stall income context. |
| `Utilities/Balancing system/BalanceCSVExporter.cs` | Exports balance tables and estimated powers; may use runner/config settings. |
| `Utilities/Balancing system/ArmyCombatValidationRunner.cs` | Controlled real-army matchup trials validating expected-outcome predictions across compositions, configurations, formations, seeds, and orientations. |
| `AICoreTests.cs` | Inventory-listed standalone regression/smoke tests for geometry, reference compositions, saving, target death, and seeded RNG. Tests were supplied in a prior package; no matching file was found under current `Assets/Code`. |
| `AIThreatStallCoreTests.cs` | Inventory-listed tests for continuation, threat/base HP, and stall-save forecasts. No matching file was found under current `Assets/Code`. |
| `static_source_check.py` | Inventory-listed limited lexical source checker, not a compiler or Unity test. No matching file was found under current `Assets/Code`. |

## Game systems that create authentic combat behavior

These scripts are not the AI brain. Their behavior is part of what the AI predicts or what evaluation trials measure.

| Script | Role |
|---|---|
| `LevelResources/Timer.cs` | Match elapsed/countdown time; can inform remaining useful time in economic valuation. |
| `Combat/AttackLogic/CombatAction.cs` | Serializable attack/heal/knockback action settings: target priorities, range, cooldown, AOE, projectile, and status effects. |
| `Combat/AttackLogic/AttackDetection.cs` | Detects targets geometrically within attack regions. |
| `Characters/CPUStateMachine/CpuMoveState.cs` | CPU movement, stopping, collision, and target approach; key to validating contact-time predictions. |
| `Characters/CPUStateMachine/CpuCombatActionState.cs` | CPU attack/cast state, animation/startup, and cooldown progression. |
| `Characters/CPUStateMachine/CpuKnockbackState.cs` | Forced CPU movement/knockback affecting encounter timing. Declared class spelling may differ (`CpuKnockBackState`). |
| `Combat/Projectiles/Projectile.cs` | Runtime projectile travel, collisions, and impact behavior. |
| `Combat/Projectiles/ScriptableProjectiles.cs` | ScriptableObject projectile definitions and configurable effects. |
| `SpawnCharacter/SpawnProjectile.cs` | Special projectile that spawns units as an effect, separate from normal AI-paid purchases. |
| `Combat/ZoneSystem/AreaEffectData.cs` | ScriptableObject settings for persistent area/zone effects. |
| `Combat/ZoneSystem/AreaEffectZone.cs` | Runtime zone that applies configured effects to nearby targets. |
| `Combat/StatusEffects/IterativeStatusEffect.cs` | Repeated/ticking status behavior such as damage or healing over time. |
| `Combat/StatusEffects/StaticStatusEffect.cs` | Persistent stat changes that can affect combat behavior. |

## Additional referenced dependencies

The inventory marked these definitions as unprovided in its source package. Several are present in the current project tree, so their existence is confirmed here, but their role descriptions below remain limited to the inventory's references and should be checked in source before making behavior changes.

| Type/script | Known role or dependency |
|---|---|
| `Characters/Stats/Stats.cs` | Live unit health, death, and combat state; AI base health is read by the harness/tracker. |
| `Characters/Stats/ScriptableStats.cs` | Unit roster/asset data including costs, attacks, and prefab configuration. |
| `Utilities/Balancing system/PowerMath.cs` | Builds unit profiles and derived DPS/range/strength measures used by prediction and balance tooling. |
| `LevelResources/GameMechanicsManager.cs` | Game lifecycle; inventory identifies it as a caller of harness start/stop. |
| `Characters/CPUStateMachine/CpuBaseState.cs` | Base type for inspected CPU states. |
| `Combat/StatusEffects/StatusEffectBase.cs` | Base type for status-effect assets (inventory calls this `StatusEffect`; confirm exact type locally). |
| `SpawnCharacter/SpecialProjectile.cs` | Parent type of `SpawnProjectile`. |
| `Utilities/Balancing system/ClanStats.cs` | Clan data consumed by balance export. |
| `SpawnCharacter/FriendReferenceHolder.cs`, `EnemyReferenceHolder.cs` | Side/orientation transform references used by `SpawnProjectile`. |

The inventory also calls out other likely transitive dependencies such as CPU controllers, scene setup, hero/input, and UI scripts. A full source and scene-serialization dependency scan remains future work.

## Working ownership notes

- Unified decisions run through `AILevelHarness` and the active core. `AICommitmentBook` plus the real `SpawnObjects`/`Money` gateway form the purchase path.
- Use `AIUnifiedCSV` as the evidence source for the unified model. Legacy exporters have different schemas and utility meanings.
- Preserve existing Unity `.meta` identities when modifying scene-referenced scripts/assets. Do not infer deletion safety from the inventory's “legacy” label; search source and serialized scenes first.
- Keep combat-predictor changes separate from AI tuning until controlled matchup validation establishes the model error.
- Presence in `Assets` does not prove a component is attached, enabled, or wired correctly in scenes. No Unity runtime validation was performed for this reference.
