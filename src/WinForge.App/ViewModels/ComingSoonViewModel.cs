using WinForge.App.Presentation;

namespace WinForge.App.ViewModels;

/// <summary>
/// Placeholder ViewModel for modules planned in future WinForge milestones.
/// </summary>
public sealed class ComingSoonViewModel : ObservableObject
{
    public ComingSoonViewModel(string moduleName, string description)
    {
        ModuleName = moduleName;
        Description = description;
    }

    public string ModuleName { get; }
    public string Description { get; }
}
