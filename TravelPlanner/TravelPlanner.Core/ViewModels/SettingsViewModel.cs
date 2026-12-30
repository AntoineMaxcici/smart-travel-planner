using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;

namespace TravelPlanner.Core.ViewModels;

/// <summary>
/// Settings, opened from the gear on My Trips: the display name and preferred currency, the app's appearance (light or
/// dark), changing the password, and deleting the account (with the password, after a confirmation).
/// </summary>
public partial class SettingsViewModel(IAccountApi api, ISessionService session, INavigationService navigation,
    IDialogService dialogs, IAppPreferences? preferences = null, IAppearanceService? appearanceService = null) : ObservableObject
{
    public IReadOnlyList<CurrencyInfo> Currencies { get; } = Dtos.Currencies.Supported;

    // Loading
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowForm), nameof(ShowLoading))]
    private bool isLoading;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowForm))]
    private bool isLoaded;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasLoadError))]
    private string? loadError;
    public bool HasLoadError => !string.IsNullOrWhiteSpace(LoadError);
    public bool ShowForm => IsLoaded && !IsLoading;
    public bool ShowLoading => IsLoading && !IsLoaded;

    [ObservableProperty]
    private string email = "";

    // Profile: name and currency
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasProfileChanges)), NotifyCanExecuteChangedFor(nameof(SaveProfileCommand))]
    private string displayName = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasProfileChanges)), NotifyCanExecuteChangedFor(nameof(SaveProfileCommand))]
    private CurrencyInfo? selectedCurrency;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SaveProfileCommand), nameof(ChangePasswordCommand), nameof(DeleteAccountCommand))]
    private bool isSavingProfile;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasProfileMessage))]
    private string? profileMessage;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasProfileError))]
    private string? profileError;
    public bool HasProfileMessage => !string.IsNullOrWhiteSpace(ProfileMessage);
    public bool HasProfileError => !string.IsNullOrWhiteSpace(ProfileError);
    private AccountSettingsDto? saved;

    public bool HasProfileChanges => saved is not null
        && (DisplayName.Trim() != (saved.DisplayName ?? "") || SelectedCurrency?.Code != saved.PreferredCurrency);

    // Password
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ChangePasswordCommand))]
    private string currentPassword = "";
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ChangePasswordCommand))]
    private string newPassword = "";
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ChangePasswordCommand))]
    private string confirmPassword = "";
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SaveProfileCommand), nameof(ChangePasswordCommand), nameof(DeleteAccountCommand))]
    private bool isChangingPassword;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPasswordMessage))]
    private string? passwordMessage;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPasswordError))]
    private string? passwordError;
    public bool HasPasswordMessage => !string.IsNullOrWhiteSpace(PasswordMessage);
    public bool HasPasswordError => !string.IsNullOrWhiteSpace(PasswordError);
    public string PasswordRulesText => $"At least {RegisterRequest.MinimumPasswordLength} characters. Other devices will be signed out.";

    // Delete account: the red button first shows the password box, then a confirmation dialog.
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowDeleteStart))]
    private bool isDeleteConfirmationVisible;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(DeleteAccountCommand))]
    private string deletePassword = "";
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SaveProfileCommand), nameof(ChangePasswordCommand), nameof(DeleteAccountCommand))]
    private bool isDeleting;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasDeleteError))]
    private string? deleteError;
    public bool HasDeleteError => !string.IsNullOrWhiteSpace(DeleteError);
    public bool ShowDeleteStart => !IsDeleteConfirmationVisible;

    private bool IsWorking => IsSavingProfile || IsChangingPassword || IsDeleting;

    [RelayCommand]
    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        if (IsLoading) return;
        IsLoading = true;
        LoadError = null;
        try
        {
            Show(await api.GetAsync(cancellationToken));
            IsLoaded = true;
        }
        catch (UnauthorizedSessionException) { /* The session ended; the app is returning to sign-in. */ }
        catch (Exception ex) when (IsExpected(ex)) { LoadError = Describe(ex, "Your settings couldn't be loaded."); }
        finally { IsLoading = false; }
    }

    private bool CanSaveProfile() => !IsWorking && HasProfileChanges;

    [RelayCommand(CanExecute = nameof(CanSaveProfile))]
    private async Task SaveProfileAsync(CancellationToken cancellationToken)
    {
        ProfileMessage = null;
        ProfileError = null;
        var name = DisplayName.Trim();
        if (name.Length == 0) { ProfileError = "Enter the name to show in the app."; return; }
        if (name.Length > UpdateProfileRequest.MaximumDisplayNameLength)
        {
            ProfileError = $"Use at most {UpdateProfileRequest.MaximumDisplayNameLength} characters for your name.";
            return;
        }
        IsSavingProfile = true;
        try
        {
            var updated = await api.UpdateProfileAsync(
                new UpdateProfileRequest { DisplayName = name, PreferredCurrency = SelectedCurrency?.Code }, cancellationToken);
            Show(updated);
            if (session.User is { } user) session.UpdateUser(user with { DisplayName = updated.DisplayName });
            ProfileMessage = "Saved.";
        }
        catch (UnauthorizedSessionException) { }
        catch (Exception ex) when (IsExpected(ex)) { ProfileError = Describe(ex, "Your changes couldn't be saved."); }
        finally { IsSavingProfile = false; }
    }

    private bool CanChangePassword() => !IsWorking && CurrentPassword.Length > 0 && NewPassword.Length > 0 && ConfirmPassword.Length > 0;

    [RelayCommand(CanExecute = nameof(CanChangePassword))]
    private async Task ChangePasswordAsync(CancellationToken cancellationToken)
    {
        PasswordMessage = null;
        PasswordError = null;
        if (NewPassword.Length < RegisterRequest.MinimumPasswordLength)
        {
            PasswordError = $"Your new password needs at least {RegisterRequest.MinimumPasswordLength} characters.";
            return;
        }
        if (NewPassword != ConfirmPassword) { PasswordError = "The new passwords don't match."; return; }
        if (NewPassword == CurrentPassword) { PasswordError = "Choose a new password that is different from the current one."; return; }
        IsChangingPassword = true;
        try
        {
            var signIn = await api.ChangePasswordAsync(
                new ChangePasswordRequest { CurrentPassword = CurrentPassword, NewPassword = NewPassword }, cancellationToken);
            // The old tokens stopped working; this device keeps going with the new ones.
            await session.UseSignInAsync(signIn, cancellationToken);
            CurrentPassword = NewPassword = ConfirmPassword = "";
            PasswordMessage = "Password changed. Your other devices have been signed out.";
        }
        catch (UnauthorizedSessionException) { }
        catch (Exception ex) when (IsExpected(ex)) { PasswordError = Describe(ex, "Your password couldn't be changed."); }
        finally { IsChangingPassword = false; }
    }

    [RelayCommand]
    private void StartDelete()
    {
        DeleteError = null;
        DeletePassword = "";
        IsDeleteConfirmationVisible = true;
    }

    [RelayCommand]
    private void CancelDelete()
    {
        DeletePassword = "";
        DeleteError = null;
        IsDeleteConfirmationVisible = false;
    }

    private bool CanDeleteAccount() => !IsWorking && DeletePassword.Length > 0;

    [RelayCommand(CanExecute = nameof(CanDeleteAccount))]
    private async Task DeleteAccountAsync(CancellationToken cancellationToken)
    {
        DeleteError = null;
        var confirmed = await dialogs.ConfirmAsync("Delete your account?",
            $"Your account ({Email}), all your trips and plans, and your own interests will be deleted. This can't be undone.",
            "Delete account", "Keep account");
        if (!confirmed) return;
        IsDeleting = true;
        try
        {
            await api.DeleteAccountAsync(DeletePassword, cancellationToken);
            DeletePassword = "";
            // Signing out returns the app to the sign-in page.
            await session.SignOutAsync();
        }
        catch (UnauthorizedSessionException) { }
        catch (Exception ex) when (IsExpected(ex)) { DeleteError = Describe(ex, "Your account couldn't be deleted."); }
        finally { IsDeleting = false; }
    }

    [RelayCommand]
    private Task BackAsync() => IsWorking ? Task.CompletedTask : navigation.GoBackAsync();

    private void Show(AccountSettingsDto settings)
    {
        saved = settings;
        Email = settings.Email;
        DisplayName = settings.DisplayName ?? "";
        SelectedCurrency = Currencies.FirstOrDefault(c => c.Code == settings.PreferredCurrency);
        // The trip page converts prices into this device's copy of the currency, so it follows the account's.
        preferences?.SetPreferredCurrency(settings.PreferredCurrency);
        OnPropertyChanged(nameof(HasProfileChanges));
        SaveProfileCommand.NotifyCanExecuteChanged();
    }

    // Any edit clears the last "Saved." note.
    partial void OnDisplayNameChanged(string value) => ProfileMessage = null;
    partial void OnSelectedCurrencyChanged(CurrencyInfo? value) => ProfileMessage = null;

    private static bool IsExpected(Exception ex) =>
        ex is AccountApiException or AuthException or HttpRequestException or OperationCanceledException;

    private static string Describe(Exception ex, string action) => ex switch
    {
        HttpRequestException => "Cannot reach Triply. Check your connection and try again.",
        OperationCanceledException => $"{action} The request timed out. Please try again.",
        _ => ex.Message
    };
}
