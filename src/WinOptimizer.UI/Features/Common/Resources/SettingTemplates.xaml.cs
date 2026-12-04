using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Xaml;
using WinOptimizer.Core.Features.Common.Enums;

namespace WinOptimizer.UI.Features.Common.Resources;

/// <summary>
/// ResourceDictionary with code-behind to enable x:Bind in DataTemplates.
/// This pattern is used by WinUI Gallery and is officially supported by Microsoft.
/// </summary>
public sealed partial class SettingTemplates : ResourceDictionary
{
    public SettingTemplates()
    {
        this.InitializeComponent();
    }

    private void OnSettingCardSizeChanged(object sender, SizeChangedEventArgs args)
    {
        var card = (SettingsCard)sender;
        var inlineWidth = card.Tag is InputType.Toggle or InputType.CheckBox ? 300 : 476;
        card.ContentAlignment = args.NewSize.Width < inlineWidth ? ContentAlignment.Vertical : ContentAlignment.Right;
    }
}
