using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Maui.LifecycleEvents;
using TravelPlanner.Core.Services;
using TravelPlanner.Core.ViewModels;
using TravelPlanner.Maui.Controls;
using TravelPlanner.Maui.Services;
using TravelPlanner.Maui.Views;

namespace TravelPlanner.Maui;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>().ConfigureFonts(fonts =>
        {
            fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
            fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
            // The Tourvex template's fonts (SIL Open Font License, see Licenses/OFL-Barlow.txt).
            fonts.AddFont("BarlowCondensed-SemiBold.ttf", "BarlowCondensedSemibold");
            fonts.AddFont("BarlowCondensed-Medium.ttf", "BarlowCondensedMedium");
            fonts.AddFont("BarlowCondensed-Regular.ttf", "BarlowCondensedRegular");
            fonts.AddFont("BarlowCondensed-Italic.ttf", "BarlowCondensedItalic");
            fonts.AddFont("BarlowSemiCondensed-Regular.ttf", "BarlowSemiRegular");
            fonts.AddFont("BarlowSemiCondensed-SemiBold.ttf", "BarlowSemiSemibold");
        });
        TvInputs.RemoveNativeBorders();
#if WINDOWS
        // Open the desktop window maximized, so the two-column layout shows straight away.
        builder.ConfigureLifecycleEvents(events => events.AddWindows(windows => windows.OnWindowCreated(window =>
        {
            if (window is MauiWinUIWindow { AppWindow.Presenter: Microsoft.UI.Windowing.OverlappedPresenter presenter })
                presenter.Maximize();
        })));
        // Scroll bars: Windows draws them in its own colours (a white line in dark mode, invisible on the white cards).
        // Brushes in the scroll viewer's own resources win over Windows' theme, so they show grey, and teal under the pointer.
        // The hand cursor on every button (Windows), not only where the XAML asks for it.
        Behaviors.HandCursor.ForAllButtons();
        Microsoft.Maui.Handlers.ScrollViewHandler.Mapper.AppendToMapping("TvScrollBarColors", (handler, _) =>
        {
            var grey = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0xFF, 0x8A, 0x90, 0xA8));
            var teal = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0xFF, 0x20, 0x95, 0xAE));
            var clear = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
            var resources = handler.PlatformView.Resources;
            foreach (var key in new[] { "ScrollBarPanningThumbBackground", "ScrollBarThumbBackground", "ScrollBarThumbFill" })
                resources[key] = grey;
            resources["ScrollBarThumbFillPointerOver"] = teal;
            resources["ScrollBarThumbFillPressed"] = teal;
            resources["ScrollBarPanningThumbBackgroundColor"] = grey.Color;
            resources["ScrollBarThumbBackgroundColor"] = grey.Color;
            foreach (var key in new[] { "ScrollBarBackground", "ScrollBarBackgroundPointerOver", "ScrollBarTrackFill", "ScrollBarTrackFillPointerOver" })
                resources[key] = clear;
        });
#endif
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<ITokenStore, SecureTokenStore>();
        // The auth client is separate to avoid recursing through the bearer handler during restore.
        builder.Services.AddSingleton<IAuthApi>(_ => new AuthApi(new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            // The deployed API runs on Azure's free tier, which sleeps when idle; the first request after a nap can take
            // well over 20 seconds while it starts again, so sign-in allows 60 like the trips client.
            BaseAddress = ApiSettings.BaseAddress, Timeout = TimeSpan.FromSeconds(60)
        }));
        // Demo mode: a sample traveller already signed in, and no account calls (ApiSettings.UseDemo).
        if (ApiSettings.UseDemo) builder.Services.AddSingleton<ISessionService, DemoSessionService>();
        else builder.Services.AddSingleton<ISessionService, SessionService>();
        // Generating an itinerary can take the API up to 45 seconds (Gemini, one retry, Google Places), so allow 60.
        builder.Services.AddSingleton(services => new HttpClient(new BearerTokenHandler(
            services.GetRequiredService<ISessionService>(), ApiSettings.BaseAddress)
        {
            InnerHandler = new HttpClientHandler { AllowAutoRedirect = false }
        }) { BaseAddress = ApiSettings.BaseAddress, Timeout = TimeSpan.FromSeconds(60) });
        // Trips go through the authenticated client above, so BearerTokenHandler adds the token.
        // Set TRAVELPLANNER_FAKE_TRIPS=1 (or ApiSettings.UseFakeTripsByDefault) to use sample trips without the API.
        builder.Services.AddSingleton<ITripsApi>(services => ApiSettings.UseFakeTrips
            ? new FakeTripsApi(services.GetRequiredService<TimeProvider>(), delay: TimeSpan.FromMilliseconds(400))
            {
                // Feels like the real thing; set TRAVELPLANNER_FAKE_FAIL_GENERATIONS=1 to see the error and Retry.
                GenerationDelay = TimeSpan.FromSeconds(3),
                FailNextGenerations = ApiSettings.FakeFailedGenerations
            }
            : new TripsApi(services.GetRequiredService<HttpClient>()));
        // Settings: the signed-in user's own account, through the authenticated client.
        builder.Services.AddSingleton<IAccountApi>(services => ApiSettings.UseDemo
            ? new DemoAccountApi() : new AccountApi(services.GetRequiredService<HttpClient>()));
        builder.Services.AddSingleton<INavigationService, ShellNavigationService>();
        builder.Services.AddSingleton<IDialogService, ShellDialogService>();
        builder.Services.AddSingleton<IUrlLauncher, MauiUrlLauncher>();
        builder.Services.AddSingleton<IShareService, MauiShareService>();
        builder.Services.AddTransient<LoginViewModel>();
        builder.Services.AddTransient<RegisterViewModel>();
        builder.Services.AddTransient<ConfirmEmailViewModel>();
        builder.Services.AddTransient<ForgotPasswordViewModel>();
        builder.Services.AddTransient<MyTripsViewModel>();
        builder.Services.AddTransient<NewTripViewModel>();
        builder.Services.AddTransient<TripViewModel>();
        builder.Services.AddTransient<EditTripViewModel>();
        // Forecasts for the Trip page's days, from Open-Meteo (no key). Short timeout: the page doesn't wait for them.
        builder.Services.AddSingleton<IWeatherService>(services => new OpenMeteoWeatherService(
            new HttpClient { Timeout = TimeSpan.FromSeconds(10) }, services.GetRequiredService<TimeProvider>()));
        // "Next stop" reminders: scheduled on phones, shown while the app runs on Windows.
        builder.Services.AddSingleton<IReminderScheduler, MauiReminderScheduler>();
        // Prices in the traveller's own currency too (no key; cached, see OpenExchangeRates).
        builder.Services.AddSingleton<IAppPreferences, MauiPreferences>();
        builder.Services.AddSingleton<IAppearanceService, MauiAppearanceService>();
        builder.Services.AddSingleton<ICurrencyRates>(services => new OpenExchangeRates(
            new HttpClient { Timeout = TimeSpan.FromSeconds(8) }, services.GetRequiredService<TimeProvider>()));
        // "Where to?" suggestions as you type, from Open-Meteo's place search (no key).
        builder.Services.AddSingleton<IDestinationSearch>(new OpenMeteoDestinationSearch(new HttpClient { Timeout = TimeSpan.FromSeconds(6) }));
        // "Where are you staying?" suggestions as you type: hotels from the API (which asks Google), through the signed-in client.
        // The destination photos on My Trips' cards: from the API (Wikipedia), kept on the device.
        builder.Services.AddSingleton<IDestinationPhotos>(services => new ApiDestinationPhotos(services.GetRequiredService<HttpClient>(),
            services.GetRequiredService<IAppPreferences>(), services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton<IStaySearch>(services => new ApiStaySearch(services.GetRequiredService<HttpClient>()));
        builder.Services.AddSingleton(new TripMapAddress(new Uri(ApiSettings.BaseAddress, "trip-map")));
        builder.Services.AddSingleton(new TripInviteAddress(new Uri(ApiSettings.BaseAddress, "join/")));
        builder.Services.AddTransient<TripMapViewModel>();
        builder.Services.AddTransient<TripVersionsViewModel>();
        builder.Services.AddTransient<SettingsViewModel>();
        builder.Services.AddTransient<LoginPage>();
        builder.Services.AddTransient<RegisterPage>();
        builder.Services.AddTransient<ConfirmEmailPage>();
        builder.Services.AddTransient<ForgotPasswordPage>();
        builder.Services.AddTransient<MyTripsPage>();
        builder.Services.AddTransient<NewTripPage>();
        builder.Services.AddTransient<TripPage>();
        builder.Services.AddTransient<EditTripPage>();
        builder.Services.AddTransient<TripMapPage>();
        builder.Services.AddTransient<TripVersionsPage>();
        builder.Services.AddTransient<SettingsPage>();
        builder.Services.AddTransient<AppShell>();
#if DEBUG
        builder.Logging.AddDebug();
#endif
        return builder.Build();
    }
}
