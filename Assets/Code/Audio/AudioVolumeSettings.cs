using UnityEngine;
using FMODUnity;

public static class AudioVolumeSettings
{
    // Optional asset: Assets/Resources/GameVolumeSO.asset
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Initialize()
    {
        GameVolumeSO settings = Resources.Load<GameVolumeSO>("GameVolumeSO");
        if (settings != null) Apply(settings);
    }

    public static void Apply(GameVolumeSO settings)
    {
        if (settings == null) return;
        SetBusVolume("bus:/", settings.MasterVolume);
        SetBusVolume("bus:/Music", settings.MusicVolume);
        SetBusVolume("bus:/SoundEffects", settings.SFXVolume);
    }

    public static void SetBusVolume(string path, float value)
    {
        RuntimeManager.GetBus(path).setVolume(Mathf.Clamp01(value));
    }
}
