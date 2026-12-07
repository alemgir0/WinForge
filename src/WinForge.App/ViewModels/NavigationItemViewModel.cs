using WinForge.App.Presentation;

namespace WinForge.App.ViewModels;

/// <summary>
/// Represents a navigation entry in the application sidebar.
/// </summary>
public sealed class NavigationItemViewModel : ObservableObject
{
    private bool _isSelected;

    public NavigationItemViewModel(string title, object targetViewModel)
    {
        Title = title;
        TargetViewModel = targetViewModel;
    }

    public string Title { get; }
    public string AutomationId => $"Nav_{Title}";
    public object TargetViewModel { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetField(ref _isSelected, value);
    }
}
