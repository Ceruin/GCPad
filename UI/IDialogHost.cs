using GCPad.Services;

namespace GCPad.UI;

/// <summary>
/// Lets Razor components trigger native WinForms dialogs (pairing wizard,
/// calibration wizards, forget prompt, startup registry) without
/// depending on the concrete host Form. Registered as a DI singleton so any
/// component can [Inject] it.
/// </summary>
public interface IDialogHost
{
    /// <summary>Opens the pairing wizard. Returns the paired session, or null if cancelled/failed.</summary>
    Task<ControllerSession?> ShowPairWizardAsync(ControllerSession? existingSession = null);

    void ShowStickCalibration(ControllerSession session);
    void ShowTriggerCalibration(ControllerSession session);

    bool ConfirmForget(string nickname);

    bool IsStartupEnabled();
    void SetStartupEnabled(bool enabled);
    void ApplyUpdate(StagedUpdate update);
}
