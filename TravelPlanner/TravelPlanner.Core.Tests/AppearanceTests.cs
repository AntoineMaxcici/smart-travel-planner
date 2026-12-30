using TravelPlanner.Core.Services;
using TravelPlanner.Core.ViewModels;

namespace TravelPlanner.Core.Tests;

// Settings > Appearance: System (the default), Light or Dark, kept on this device and applied at once.
public sealed class AppearanceTests
{
    private sealed class RecordingAppearance : IAppearanceService
    {
        public List<AppAppearance> Applied { get; } = [];
        public void Apply(AppAppearance appearance) => Applied.Add(appearance);
    }

    private readonly MemoryPreferences preferences = new();
    private readonly RecordingAppearance appearance = new();

    private SettingsViewModel Open() =>
        new(new StubAccountApi(), new StubSession(), new StubNavigation(), new StubDialogs(), preferences, appearance);

    [Fact]
    public void TheDefaultFollowsTheDevice()
    {
        var vm = Open();
        Assert.Equal(AppAppearance.System, vm.SelectedAppearance);
        Assert.True(vm.IsSystemAppearance);
        Assert.False(vm.IsLightAppearance);
        Assert.False(vm.IsDarkAppearance);
        Assert.Empty(appearance.Applied);
        Assert.Equal(AppAppearance.System, preferences.ReadAppearance());
    }

    [Theory]
    [InlineData(AppAppearance.Dark, "Dark")]
    [InlineData(AppAppearance.Light, "Light")]
    public void AChoiceIsAppliedAndSavedOnTheDevice(AppAppearance choice, string saved)
    {
        var vm = Open();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.SelectAppearanceCommand.Execute(choice);

        Assert.Equal(choice, vm.SelectedAppearance);
        Assert.Equal([choice], appearance.Applied);
        Assert.Equal(saved, preferences.Get(AppearanceSettings.Key));
        Assert.Contains(nameof(SettingsViewModel.IsSystemAppearance), changed);
        Assert.Contains(choice == AppAppearance.Dark ? nameof(SettingsViewModel.IsDarkAppearance) : nameof(SettingsViewModel.IsLightAppearance), changed);
    }

    [Fact]
    public void TheChoiceIsThereNextTime()
    {
        Open().SelectAppearanceCommand.Execute(AppAppearance.Dark);

        var again = Open();

        Assert.Equal(AppAppearance.Dark, again.SelectedAppearance);
        Assert.True(again.IsDarkAppearance);
        // Opening Settings doesn't apply it again: the app did that when it started.
        Assert.Single(appearance.Applied);
        Assert.Equal(AppAppearance.Dark, preferences.ReadAppearance());
    }

    [Fact]
    public void BackToSystemSavesNothing()
    {
        var vm = Open();
        vm.SelectAppearanceCommand.Execute(AppAppearance.Dark);
        vm.SelectAppearanceCommand.Execute(AppAppearance.System);
        Assert.Null(preferences.Get(AppearanceSettings.Key));
        Assert.Equal([AppAppearance.Dark, AppAppearance.System], appearance.Applied);
        Assert.Equal(AppAppearance.System, Open().SelectedAppearance);
    }

    [Theory]
    [InlineData("dark")]
    [InlineData("Sepia")]
    [InlineData("7")]
    [InlineData("")]
    public void SomethingUnknownSavedFollowsTheDevice(string saved)
    {
        preferences.Set(AppearanceSettings.Key, saved);
        Assert.Equal(AppAppearance.System, preferences.ReadAppearance());
        Assert.Equal(AppAppearance.System, Open().SelectedAppearance);
    }

    [Fact]
    public void AnUnknownChoiceIsIgnored()
    {
        var vm = Open();
        vm.SelectAppearanceCommand.Execute((AppAppearance)9);
        Assert.Equal(AppAppearance.System, vm.SelectedAppearance);
        Assert.Empty(appearance.Applied);
    }

    [Fact]
    public void WithoutDeviceStorageItStillSwitches()
    {
        var vm = new SettingsViewModel(new StubAccountApi(), new StubSession(), new StubNavigation(), new StubDialogs(), appearanceService: appearance);
        vm.SelectAppearanceCommand.Execute(AppAppearance.Dark);
        Assert.Equal([AppAppearance.Dark], appearance.Applied);
        Assert.True(vm.IsDarkAppearance);
    }
}
