using UnityEngine;
using FMODUnity;
using FMOD.Studio;

[System.Serializable]
public class SoundEffect
{
    [SerializeField] EventReference sound;
    [Header("3D Audio")]
    [SerializeField] float minDistance = 1f;
    [SerializeField] float maxDistance = 15f;
    [Header("Event Parameter")]
    [SerializeField] bool setParameter;
    [SerializeField] string parameterName = "Volume";
    [SerializeField] float parameterValue = 1f;

    public bool IsConfigured => !sound.IsNull;

    public void Play(Vector3? location = null)
    {
        if (sound.IsNull)
        {
            Debug.LogWarning("SoundEffect has no FMOD event assigned.");
            return;
        }

        if (!location.HasValue && !setParameter)
        {
            RuntimeManager.PlayOneShot(sound);
            return;
        }

        EventInstance instance = RuntimeManager.CreateInstance(sound);
        if (location.HasValue)
        {
            instance.set3DAttributes(RuntimeUtils.To3DAttributes(location.Value));
            instance.setProperty(EVENT_PROPERTY.MINIMUM_DISTANCE, minDistance);
            instance.setProperty(EVENT_PROPERTY.MAXIMUM_DISTANCE, maxDistance);
        }
        if (setParameter && !string.IsNullOrEmpty(parameterName))
            instance.setParameterByName(parameterName, parameterValue);

        instance.start();
        instance.release();
    }
}
