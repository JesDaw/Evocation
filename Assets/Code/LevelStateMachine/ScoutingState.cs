using UnityEngine;
using System;
using UnityEngine.InputSystem;

[Serializable]
public class ScoutingState : LevelState
{
    [Header("Scouting Configuration")]
    [SerializeField] private string confirmationUIName = "ConfirmationUI";
    [Header("Audio")]
    [SerializeField] SoundEffect pauseSound;
    [SerializeField] SoundEffect engageSound;
    [SerializeField] SoundEffect openCharacterSelectSound;
    [SerializeField] SoundEffect closeCharacterSelectSound;
    [SerializeField] SoundEffect backSound;

    bool confirmationUIActive = false;
    bool characterSelectIsOpen = false;
    //bool isInitialized = false;
    
    public override void Initialize(LevelStateManager manager)
    {
        base.Initialize(manager);
        //isInitialized = true;
    }
    
    protected override void OnEnterState()
    {
        confirmationUIActive = false;
        characterSelectIsOpen = false;
        ToggleInputListeners(true);
    }

    protected override void OnExitState()
    {
        ToggleInputListeners(false);
        confirmationUIActive = false;
        characterSelectIsOpen = false;
    }
    
    private void ToggleInputListeners(bool enroll)
    {
        if (GlobalInputManager.Instance == null) return;
        var uiActions = GlobalInputManager.Instance.InputActions.UI;

        if (enroll)
        {
            uiActions.StartEngaugment.performed += OnEngagePressed;
            uiActions.Return.performed += OnReturnPressed;
            uiActions.ToggleCharacterSelect.performed += OnToggleCharacterSelect;
        }
        else
        {
            uiActions.StartEngaugment.performed -= OnEngagePressed;
            uiActions.Return.performed -= OnReturnPressed;
            uiActions.ToggleCharacterSelect.performed -= OnToggleCharacterSelect;
        }
    }

    void OnEngagePressed(InputAction.CallbackContext ctx)
    {
        if (context.CurrentState != this) return;
        if (!characterSelectIsOpen) return;
        if (!confirmationUIActive)
        {
            context.SceneManager.Activate(confirmationUIName, true);
            GlobalInputManager.Instance.SetMode(InputMode.EngaugeScreen);
            confirmationUIActive = true;
            characterSelectIsOpen = false;
            pauseSound?.Play();
            
        }
    }

    public override void StartBattle()
    {
        engageSound?.Play();
        context.TransitionToNextState();
    }
    
    void OnReturnPressed(InputAction.CallbackContext ctx)
    {
        if (context.CurrentState != this || !confirmationUIActive) return;        
    }

    void OnToggleCharacterSelect(InputAction.CallbackContext ctx)
    {
        if (context.CurrentState != this) return;


        if (!characterSelectIsOpen)
        {
            openCharacterSelectSound?.Play();
            context.SceneManager.Activate("LoadoutSelectUI", true);
            characterSelectIsOpen = true;

            GlobalInputManager.Instance.SetMode(InputMode.CharacterSelecting);
            GlobalInputManager.Instance.EnableCursor();
        }
        else
        {
            closeCharacterSelectSound?.Play();
            context.SceneManager.Activate(sceneActivityName, true);
            characterSelectIsOpen = false;
            GlobalInputManager.Instance.DisableCursor();
            GlobalInputManager.Instance.SetMode(InputMode.Scouting);
        }
    }

    public override void Wait()
    {
        if (!confirmationUIActive) return;
        backSound?.Play();
        context.SceneManager.Activate("LoadoutSelectUI", true);
        GlobalInputManager.Instance.SetMode(InputMode.CharacterSelecting);
        confirmationUIActive = false;
        characterSelectIsOpen = true;

    }
}
