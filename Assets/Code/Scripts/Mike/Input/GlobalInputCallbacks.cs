using UnityEngine.InputSystem;
using static InputBridge;

public class GlobalInputCallbacks : IA_Global.IGlobalActions
{
    void IA_Global.IGlobalActions.OnToggleDev(InputAction.CallbackContext ctx)
    {
        // Why: the dev console exists only in the Editor and Development Builds (C4). The chat command
        // /iamadeveloper that unlocked it is gone, so there the key opens it directly.
        if (!UnityEngine.Debug.isDebugBuild || !ctx.started) return;
        // Why: test scenes without the Console prefab have no console; the input context would switch to an invisible one.
        if (DevConsole.instance == null) return;

        // Why: the console's log alerts start hidden; /iamadeveloper used to show them.
        if (TextChatManager.Instance != null) TextChatManager.Instance.ShowConsoleNotifications();
        ToggleContext(InputContext.DevConsole);
    }

    void IA_Global.IGlobalActions.OnToggleUI(InputAction.CallbackContext ctx)
    {
        if (ctx.started)
        {
            if (CurrentContext == InputContext.Player || CurrentContext == InputContext.noClip) SetContext(InputContext.UI);
            else ToggleContext(CurrentContext);
        }
    }

    void IA_Global.IGlobalActions.OnToggleBug(InputAction.CallbackContext ctx)
    {
        if (ctx.started)
        {
            // Don't allow toggling bug reporter from the dev console
            if (CurrentContext == InputContext.DevConsole) return;
            ToggleContext(InputContext.BugReporter);
        }
    }

    public void OnToggleChat(InputAction.CallbackContext ctx)
    {
        if (ctx.started)
        {
            // Don't allow opening chat unless we're in the player context
            if (CurrentContext != InputContext.Player) return;
            if (CurrentContext != InputContext.Chat) SetContext(InputContext.Chat);
        }
    }

    public void OnToggleRadial(InputAction.CallbackContext context)
    {
        switch(context.phase)
        {
            case InputActionPhase.Started:
                if (CurrentContext == InputContext.Player) LockAt(InputContext.Radial);
                break;

            case InputActionPhase.Canceled:

                if (CurrentContext == InputContext.Radial)
                {
                    Unlock();
                    SetContext(InputContext.Player);
                }
                break;
        }
    }
}