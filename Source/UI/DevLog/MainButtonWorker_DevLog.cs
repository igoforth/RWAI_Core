using RimWorld;
using Verse;

namespace AICore;

// The RWAI_Diagnostics main button: visible in dev mode only, and it toggles the floating feed window instead of
// docking a tab.
public class MainButtonWorker_DevLog : MainButtonWorker
{
    public override bool Visible => Prefs.DevMode && base.Visible;

    public override void Activate() => DevLogWindow.Toggle();
}
