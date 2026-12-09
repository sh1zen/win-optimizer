using System.ComponentModel;

namespace WinOptimizer.UI.Features.Common.Interfaces;

/// <summary>Presentation contract consumed by the shared section-page constructor.</summary>
public interface ISectionPageViewModel : INotifyPropertyChanged
{
    string PageTitle { get; }
    string PageDescription { get; }
    string SearchText { get; set; }
    string CurrentSectionKey { get; set; }
    bool IsLoading { get; }
    bool IsNotLoading { get; }
    bool IsInDetailPage { get; }
    ISettingsFeatureViewModel? GetSectionViewModel(string sectionKey);
    Task InitializeAsync();
    void OnNavigatedFrom();
}
