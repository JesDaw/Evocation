using UnityEngine;

public class AnimationEventsController : MonoBehaviour
{
    [SerializeField] Stats CharacterStats;
    [SerializeField] AttackSoundType attackSoundType;

    [Header("Audio")]
    [SerializeField] SoundEffect attackSound;
    [SerializeField] SoundEffect woodStepSound;
    [SerializeField] SoundEffect stoneStepSound;

    bool shouldAttack;

    void Start() { }

    public void attackAnimationEnd()
    {
        shouldAttack = true;
        CharacterStats?.GetComponent<CpuStateManager>()?.ReportCombatTimingDiagnostic("AnimationAttackEvent");
        CharacterStats.OnDealDamage.Invoke();
    }

    public void ResetAttackSignal()
    {
        shouldAttack = false;
    }

    public bool ShouldAttack()
    {
        if (!shouldAttack) return false;
        attackSound?.Play(transform.position);

        ResetAttackSignal();
        return true;
    }

    void OnStep()
    {
        RaycastHit2D hit = Physics2D.Raycast(transform.position, Vector2.down, 1f,
            LayerMask.GetMask("Ground/TopLane", "Ground/MidLane", "Ground/BotLane"));

        if (hit.collider != null)
        {
            switch (hit.collider.tag)
            {
                case "Ground/wood":
                    woodStepSound?.Play(transform.position);
                    break;
                default:
                    stoneStepSound?.Play(transform.position);
                    break;
            }
        }
    }
}

public enum AttackSoundType { Slash, Stab, Smash }
