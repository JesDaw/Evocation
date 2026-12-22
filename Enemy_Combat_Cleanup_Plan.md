# Enemy Combat Cleanup

Make CPU combat resolve attacks consistently and make action configuration flexible enough to support different attack and detection ranges, reliable target switching, and distinct projectile and summon behaviors. This is the first stage of a larger enemy AI project; future combat testing may reveal more fixes.

## Implementation status (2026-12-22)

- Implemented the combat range split, swing-time candidate refresh, per-action target entry tracking, same-frame hit queue, separate projectile and summon action classes, legacy action migration menu, and EditMode/PlayMode test cases.
- The Unity editor recompile completed successfully after these changes.
- Automated test execution is still pending: Unity CLI reports that this project is already open in the running editor, while that editor's test/pipeline endpoint is unavailable. The editor was left open. The user can run the new tests through Unity Test Runner or demonstrate their acceptance workflow.
- Existing ScriptableStats assets use a compatibility fallback until migration is run. In the Unity editor, run **Tools > Combat > Migrate Legacy Combat Actions** to convert and save those configured actions into the subclass-selector list.
- The existing script-role inventory document was preserved; this combat work is its next implementation step.

## In scope

- Define simultaneous attack behavior so two CPUs fighting identical copies can end in a tie when their attacks land together.
- Separate CPU engagement detection from attack hit detection. CPU engagement detection controls when it stops and tries to attack, even when no target is in attack range; attack hit detection controls whether a swing connects.
- Recheck targets when an attack swings so a dead or invalid target does not prevent hitting another valid target in range; keep the current target while valid, then choose the nearest valid target. If candidates occupy the same position, choose the one that entered attack range first.
- Separate projectile launch actions from summon-character actions as distinct action types selected through the Unity subclass selector. They are not required to share a `CharacterInstantiationAction` base.
- Add automated checks for these fixes during this pass where the Unity test setup can cover them. If a needed test case proves difficult to automate with the available setup, record the gap so the user can show the desired testing workflow later.

## Current implementation findings

- `CombatAction` currently stores a single `rangePercent`; `CpuMoveState` uses it to detect targets for action selection/stopping and `CombatLogic` uses it for the hit query. The agreed behavior separates these: CPU engagement detection governs stop-and-swing behavior, while each action's attack detection governs hit resolution. A CPU may intentionally stop and swing while out of attack range.
- `CpuMoveState` selects and stores `_ActionTarget`. `CpuCombatActionState` cancels startup if that target is dead before the animation's attack signal. `CombatLogic.CalculateHitbox` does query live in-range targets at the swing, but that query is never reached when the stored target has already died.
- Direct attack effects are applied synchronously in `CombatLogic` when the attack signal occurs. The agreed behavior is to resolve attacks landing in the same frame together, before their damage or knockback changes the other attacks' targets.
- The same-frame rule includes direct/melee and projectile collision hits. Their damage and knockback must enter one shared resolution pass so deaths and knockback do not suppress another hit registered in that frame.
- `CombatAction` combines melee/direct effects and projectile delivery using `UseProjectile` and `ProjectileSettings`. `SpawnProjectile` is a separate `SpecialProjectile` component that spawns CPUs; it is not currently an action subclass. The project already includes a `SerializeReference` subclass selector used elsewhere, but `ScriptableStats.combatActions` currently serializes concrete `CombatAction` data by value. Making that list polymorphic may affect player spells, balance simulation cloning, stat initialization, existing unit assets, and editor tooling.
- `AttackDetection` can query circles/boxes and find the closest target, while `CpuMoveState` generally orders targets by distance. Agreed targeting is to retain the current target while valid, then choose nearest; exact position ties use first entry into attack range.
- The project includes Unity Test Framework 1.6.0 and an existing NUnit test assembly with EditMode tests and coroutine-based Unity tests. `Assets/Code/Tests/Tests.asmdef` is editor-only, so runtime PlayMode coverage may need a separate test assembly or test-assembly adjustment. No test was run during planning.

## Verification

- Pure/EditMode checks can cover independent range settings, target ordering/reacquisition policy, and action subtype serialization/configuration.
- PlayMode checks can cover simultaneous CPU attacks and resulting death/knockback, reacquisition at swing time, and actual projectile versus summon execution.
- These checks target the known fixes. Broader combat balance or newly discovered behavior remains for the later test-system step.
- The user wants automation attempted now where feasible and is willing to demonstrate the desired workflow later if a case cannot be automated with the available setup.

## Implementation outline

1. **Protect existing action data and map consumers.** Inventory current combat-action assets and every consumer, then establish a migration path for the polymorphic action selector that preserves existing attack settings and asset references. Include `Stats`, player spell conversion, balance profile cloning, and editor tooling.
2. **Split engagement detection from attack hit range.** Give the CPU its own configurable engagement detection distance for stop-and-swing behavior, and keep hit range on each action. Preserve the agreed behavior that a CPU can stand and swing while out of hit range.
3. **Make swing-time target selection dependable.** Keep a selected target while valid. At swing time, recheck the action's hit area; if that target is invalid, choose the nearest live in-range target, breaking exact-position ties by which target entered range first.
4. **Resolve same-frame hits as a batch.** Collect direct/melee and projectile collision damage and knockback before applying effects. Apply the registered hits together, then process health/death and knockback outcomes so equal CPU copies can trade lethal hits.
5. **Split projectile and summon action implementations.** Add distinct action types to the subclass selector and migrate existing projectile/summon configurations without changing their intended behavior.
6. **Add and run automated checks.** Use EditMode tests for range, target-order, and action serialization rules; use PlayMode tests for simultaneous melee/projectile hits, target reacquisition, and real action execution. Record any case the current Unity setup cannot automate so the user can demonstrate the desired workflow.

## Acceptance criteria

- Two identical CPUs that land lethal attacks in the same frame apply both hits and end in the expected tie state, including when the hits are projectile impacts.
- CPU engagement detection and attack hit range can be configured independently. A CPU stops and swings at engagement range even if every swing misses due to attack reach.
- If the chosen target dies or leaves attack range before impact, a swing can hit the nearest valid target; a valid current target remains selected, and exact-position ties follow first-entry order.
- Projectile launch and summon character are distinct selectable action types, and existing configured actions retain their intended behavior after migration.
- Automated coverage for these outcomes passes, or any automation gap is clearly documented for follow-up with the user.

## Deferred

- Further combat fixes discovered by later tests.
- Broader enemy-AI behavior and evaluation workflow work beyond the combat foundation.

## Existing code references

- `Assets/Code/Combat/AttackLogic/CombatAction.cs`
- `Assets/Code/Combat/AttackLogic/CombatLogic.cs`
- `Assets/Code/Combat/AttackLogic/AttackDetection.cs`
- `Assets/Code/Characters/CPUStateMachine/CpuMoveState.cs`
- `Assets/Code/Characters/CPUStateMachine/CpuCombatActionState.cs`
- `Assets/Code/SpawnCharacter/SpawnProjectile.cs`
