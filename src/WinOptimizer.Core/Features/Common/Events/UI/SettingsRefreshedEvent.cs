namespace WinOptimizer.Core.Features.Common.Events.UI;

/// <summary>
/// Notifies section views when settings, language or application mode change.
/// Views refresh their filters and badges.
/// </summary>
public class SettingsRefreshedEvent : IDomainEvent
{
    public DateTime Timestamp { get; }
    public Guid EventId { get; }

    /// <summary>
    /// The display name of the section whose settings were refreshed.
    /// </summary>
    public string SectionDisplayName { get; }

    public SettingsRefreshedEvent(string sectionDisplayName)
    {
        Timestamp = DateTime.UtcNow;
        EventId = Guid.NewGuid();
        SectionDisplayName = sectionDisplayName;
    }
}
