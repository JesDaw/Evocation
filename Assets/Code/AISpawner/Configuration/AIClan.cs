
using UnityEngine;

[CreateAssetMenu(fileName = "New Clan", menuName = "AI Clan")]
public class AIClan : ScriptableObject
{
    public AIClanPhase[] Phases;

    [Header("Unified AI Personality")]
    [Tooltip("0 = self-directed proactive, 1 = focused on countering current player forces.")]
    [Range(0f, 1f)] public float baseReactivity = 0.3f;

    [Tooltip("0.5 allocates allowance at income rate; 1 allocates at 2x income while reserves exist.")]
    [Range(0f, 1f)] public float baseActivity = 0.5f;

    [Tooltip("One shared adaptation strength for both axes. Zero freezes both at their baselines.")]
    [Range(0f, 2f)] public float adaptation = 0.5f;

    [Header("Difficulty Settings")]
    [Tooltip("Per-candidate utility factor Uniform(1-noise,1). Difficulty, not repetition prevention.")]
    [Range(0f, 1f)] public float decisionNoise = 0.05f;
    [Min(0.05f)] public float oodaInterval = 0.5f;
    [Range(0f, 1f)] public float executionSpacingNoise = 0f;
    [Min(0f)] public float maximumSpatialError = 10f;

    [Header("Activity Adaptation Curves")] // Basically, the AI changes how much she's willing to spend money based on how much trouble it thinks it's in
    [Tooltip("Y=1 is neutral. Y values multiply wallet curve Y; curve X is threat [0,1].")]
    public AnimationCurve threatActivityCurve = AnimationCurve.Linear(0, 1, 1, 1.5f);
    [Tooltip("Y=1 is neutral. X is actual money / current capacity.")]
    public AnimationCurve walletActivityCurve = AnimationCurve.Linear(0, 1, 1, 1.5f); //I forgot what this is for

    [Header("Manual authored composition family")]
    [Tooltip("Fixed family candidate score. If it wins, one VALID ordered preset is drawn with seeded RNG.")]
    [Range(0f, 1f)] public float authoredFamilyScore = 0f;
    public AIAuthoredComposition[] authoredCompositions = new AIAuthoredComposition[0];

    [Header("Lane Routing Personality")]
    [Tooltip("Use this clan's routing thresholds at every fork. When disabled, forks keep their existing scene-specific thresholds.")]
    public bool useClanLaneRoutingSettings = false; //This should probably be always true. we might be able to get rid of this brilliant logic

    [Tooltip("Threshold when the sum of reachable lane outcomes favors the Player (positive or zero). Larger values make concentrating on AI-favored lanes more likely.")]
    [Min(0f)]
    public float netPositiveExpectedOutcomeDiscrepancyWindow = 0f;

    [Tooltip("Threshold when the sum of reachable lane outcomes favors the AI (negative). Larger values make concentrating on AI-favored lanes more likely.")]
    [Min(0f)]
    public float netNegativeExpectedOutcomeDiscrepancyWindow = 0f;

}

[System.Serializable]
public class AIClanPhase
{
    public string Name;
    public ScriptableStats[] Characters;
}

[System.Serializable]
public class AIAuthoredComposition
{
    public string name = "New composition"; //If names aren't used in the logic, then they don't need to exist. we don't need names in the debug logs
    public bool enabled = true;
    public ScriptableStats[] orderedUnits = new ScriptableStats[0];
}
