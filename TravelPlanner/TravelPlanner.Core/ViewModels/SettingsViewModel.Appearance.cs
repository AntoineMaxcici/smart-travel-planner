using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TravelPlanner.Core.Services;

namespace TravelPlanner.Core.ViewModels;

// Appearance on Settings: System (the device's light or dark), Light or Dark. Saved on this device only, applied at
// once, and applied again when the app starts (App.xaml.cs). Shown even while the account settings load or fail.
public partial class SettingsViewModel
{
    private IAppPreferences AppearancePreferences => preferences ?? fallbackPreferences;
    private readonly MemoryPreferences fallbackPreferences = new();

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsSystemAppearance), nameof(IsLightAppearance), nameof(IsDarkAppearance))]
    private AppAppearance selectedAppearance = (preferences ?? new MemoryPreferences()).ReadAppearance();

    public bool IsSystemAppearance => SelectedAppearance == AppAppearance.System;
    public bool IsLightAppearance => SelectedAppearance == AppAppearance.Light;
    public bool IsDarkAppearance => SelectedAppearance == AppAppearance.Dark;

    [RelayCommand]
    private void SelectAppearance(AppAppearance appearance)
    {
        if (!Enum.IsDefined(appearance)) return;
        SelectedAppearance = appearance;
    }

    partial void OnSelectedAppearanceChanged(AppAppearance value)
    {
        AppearancePreferences.SaveAppearance(value);
        appearanceService?.Apply(value);
    }
}
