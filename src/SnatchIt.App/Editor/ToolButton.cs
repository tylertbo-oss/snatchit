using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls.Primitives;

namespace SnatchIt.App.Editor;

/// <summary>
/// A toolbar ToggleButton that also works for screen readers and other automation. WPF's own automation
/// "toggle" only flips the checked state without raising Click, so nothing would happen.
/// </summary>
internal sealed class ToolButton : ToggleButton
{
    // A subclass doesn't pick up the theme's ToggleButton style by itself. Callers that set Style still override this.
    public ToolButton() => SetResourceReference(StyleProperty, typeof(ToggleButton));

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(ToolButton button) : ToggleButtonAutomationPeer(button), IToggleProvider
    {
        void IToggleProvider.Toggle()
        {
            if (!IsEnabled()) throw new ElementNotEnabledException();
            // Queued, as buttons do for automation, because a click may open a dialog that blocks.
            button.Dispatcher.BeginInvoke(button.OnClick);
        }

        public override object? GetPattern(PatternInterface patternInterface) =>
            patternInterface == PatternInterface.Toggle ? this : base.GetPattern(patternInterface);
    }
}
