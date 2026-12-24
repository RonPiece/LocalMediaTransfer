using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace LocalMediaTransfer.GUI.AppServices;

public sealed partial class MaskedValue : UserControl
{
    private string _label = "";
    private string _value = "";
    private bool _revealed;

    public MaskedValue()
    {
        InitializeComponent();
        Unloaded += (_, _) => Render(false);
    }

    public void SetValueText(string label, string? value)
    {
        _label = label;
        _value = value ?? "";
        Render(false);
    }

    private void Reveal_Click(object sender, RoutedEventArgs e) => Render(!_revealed);

    private void Render(bool reveal)
    {
        _revealed = reveal && _value.Length > 0;
        Display.Text = _value.Length == 0 ? "Unavailable" : _revealed ? _value : new string('•', _value.Length);
        Display.IsTextSelectionEnabled = _revealed;
        Reveal.IsEnabled = _value.Length > 0;
        EyeSlash.Visibility = _revealed ? Visibility.Visible : Visibility.Collapsed;
        string action = (_revealed ? "Hide " : "Show ") + _label;
        AutomationProperties.SetName(Reveal, action);
        ToolTipService.SetToolTip(Reveal, action);
    }
}
