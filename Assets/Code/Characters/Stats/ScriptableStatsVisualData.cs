using System.Collections.Generic;
using UnityEngine;

[System.Serializable]
public class ScriptableStatsVisualData
{
    public AnimatorOverrideController _animator;
    public animationRigs[] _Sprites;
    [Range(0, 10)] public float _AnimationMoveSpeed = 1f;
    public List<GameObject> vfx = new List<GameObject>();
    public List<Vector2> vfxOffsets = new List<Vector2>();
    [Tooltip("in ms")] public float _AnimationStartupTime;
    [Tooltip("in ms")] public float _AnimationRecoveryTime;
}

[System.Serializable]
public class animationRigs
{
    public enum animationKey { Idle, Running, Attack, Knockback }
    public animationKey Key;
    public GameObject Rig;
    public Vector2 Offset;
}
