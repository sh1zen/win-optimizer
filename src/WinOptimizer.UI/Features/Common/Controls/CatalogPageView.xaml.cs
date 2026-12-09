using FluentIcons.Common;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinOptimizer.UI.Features.Common.Helpers;

namespace WinOptimizer.UI.Features.Common.Controls;

/// <summary>Hosts a page heading, scrollable card grid, and optional detail content.</summary>
public sealed partial class CatalogPageView : UserControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(CatalogPageView), new PropertyMetadata(string.Empty));
    public static readonly DependencyProperty DescriptionProperty = DependencyProperty.Register(
        nameof(Description), typeof(string), typeof(CatalogPageView), new PropertyMetadata(string.Empty));
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon), typeof(Icon), typeof(CatalogPageView), new PropertyMetadata(Icon.Settings));
    public static readonly DependencyProperty IsLoadingProperty = DependencyProperty.Register(
        nameof(IsLoading), typeof(bool), typeof(CatalogPageView), new PropertyMetadata(false, OnIsLoadingChanged));

    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string Description { get => (string)GetValue(DescriptionProperty); set => SetValue(DescriptionProperty, value); }
    public Icon Icon { get => (Icon)GetValue(IconProperty); set => SetValue(IconProperty, value); }
    public bool IsLoading { get => (bool)GetValue(IsLoadingProperty); set => SetValue(IsLoadingProperty, value); }
    public UIElementCollection Cards => CardGrid.Children;

    public UIElement? DetailContent
    {
        get => DetailHost.Content as UIElement;
        set => DetailHost.Content = value;
    }

    public CatalogPageView()
    {
        InitializeComponent();
        PageScrollHelper.Attach(this, OverviewScrollView);
    }

    internal void ShowDetail(bool show)
    {
        Overview.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        DetailHost.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void OnIsLoadingChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var view = (CatalogPageView)sender;
        var loading = (bool)args.NewValue;
        view.LoadingRing.IsActive = loading;
        view.LoadingRing.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        view.OverviewScrollView.Visibility = loading ? Visibility.Collapsed : Visibility.Visible;
    }
}
