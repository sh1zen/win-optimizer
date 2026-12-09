using CommunityToolkit.Mvvm.Input;
using FluentIcons.Common;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.UI.Features.Common.Helpers;

namespace WinOptimizer.UI.Features.Disks;

/// <summary>Arranges the disks catalog in a responsive grid of tool cards.</summary>
public sealed partial class DisksPage : Page
{
    private readonly ILocalizationService _localization = App.Services.GetRequiredService<ILocalizationService>();

    public string Title => _localization.GetString("Nav_Disks");
    public string Description => _localization.GetString("Disks_Description");

    public DisksPage()
    {
        InitializeComponent();
        PageScrollHelper.Attach(this, PageScroll);
        foreach (var tool in DiskToolCatalog.Tools)
        {
            var card = new Button
            {
                Tag = tool,
                Style = (Style)Resources["DiskTileStyle"],
                ContentTemplate = (DataTemplate)Resources["ToolTile"],
                Command = new RelayCommand(() => OpenTool(tool))
            };
            ToolCards.Children.Add(card);
        }
        ArrangeCards(1);

        Loaded += Page_Loaded;
        Unloaded += Page_Unloaded;
    }

    private void Page_Loaded(object sender, RoutedEventArgs e)
    {
        _localization.LanguageChanged += Language_Changed;
        RefreshText();
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e) => _localization.LanguageChanged -= Language_Changed;
    private void Language_Changed(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(RefreshText);

    private void RefreshText()
    {
        Bindings.Update();
        foreach (var card in ToolCards.Children.Cast<Button>())
        {
            var tool = (DiskTool)card.Tag;
            var title = _localization.GetString(tool.TitleKey());
            var description = _localization.GetString(tool.DescriptionKey());
            card.Content = new DiskToolTile(title, description, tool.GetIcon());
            AutomationProperties.SetName(card, title);
            AutomationProperties.SetHelpText(card, description);
        }
    }

    private void ToolCards_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var columns = e.NewSize.Width switch
        {
            >= 1280 => 4,
            >= 944 => 3,
            >= 588 => 2,
            _ => 1
        };
        if (ToolCards.ColumnDefinitions.Count != columns) ArrangeCards(columns);
    }

    private void ArrangeCards(int columns)
    {
        ToolCards.ColumnDefinitions.Clear();
        ToolCards.RowDefinitions.Clear();
        for (var column = 0; column < columns; column++)
            ToolCards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var index = 0; index < ToolCards.Children.Count; index++)
        {
            if (index % columns == 0) ToolCards.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var card = (Button)ToolCards.Children[index];
            Grid.SetRow(card, index / columns);
            Grid.SetColumn(card, index % columns);
        }
    }

    private void OpenTool(DiskTool tool)
    {
        if (Frame is { } frame && ReferenceEquals(frame.Content, this))
            frame.Navigate(tool.PageType(), tool);
    }
}

internal sealed record DiskToolTile(string Title, string Description, Icon Icon);
