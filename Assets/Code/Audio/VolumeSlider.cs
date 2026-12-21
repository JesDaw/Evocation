using UnityEngine;
using UnityEngine.UI;

public class VolumeSlider : MonoBehaviour
{
    [SerializeField] GameVolumeSO gameVolumeSO;
    enum VolumeType { Master, Music, SFX }
    [SerializeField] VolumeType volumeType;
    [SerializeField] Slider slider;
    [SerializeField] bool DebugLogs;

    void Awake()
    {
        if (slider == null) TryGetComponent(out slider);
        if (gameVolumeSO == null)
            gameVolumeSO = Resources.Load<GameVolumeSO>("GameVolumeSO");
    }

    void OnEnable()
    {
        if (slider == null || gameVolumeSO == null) return;
        switch (volumeType)
        {
            case VolumeType.Master: slider.SetValueWithoutNotify(gameVolumeSO.MasterVolume); break;
            case VolumeType.Music: slider.SetValueWithoutNotify(gameVolumeSO.MusicVolume); break;
            case VolumeType.SFX: slider.SetValueWithoutNotify(gameVolumeSO.SFXVolume); break;
        }
        slider.onValueChanged.AddListener(ApplySliderValue);
    }

    void OnDisable()
    {
        if (slider != null) slider.onValueChanged.RemoveListener(ApplySliderValue);
    }

    // Retained for any existing Inspector UnityEvent bindings.
    public void OnSliderValueChanged()
    {
        if (slider != null) ApplySliderValue(slider.value);
    }

    private void ApplySliderValue(float value)
    {
        if (gameVolumeSO == null) return;
        switch (volumeType)
        {
            case VolumeType.Master:
                gameVolumeSO.MasterVolume = value;
                AudioVolumeSettings.SetBusVolume("bus:/", value);
                break;
            case VolumeType.Music:
                gameVolumeSO.MusicVolume = value;
                AudioVolumeSettings.SetBusVolume("bus:/Music", value);
                break;
            case VolumeType.SFX:
                gameVolumeSO.SFXVolume = value;
                AudioVolumeSettings.SetBusVolume("bus:/SoundEffects", value);
                break;
        }
        if (DebugLogs) Debug.Log($"[VolumeSlider] {volumeType}: {value}");
    }
}
