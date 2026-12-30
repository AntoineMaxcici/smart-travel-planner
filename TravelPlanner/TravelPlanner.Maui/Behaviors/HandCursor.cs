#if WINDOWS
using System.Reflection;
using Microsoft.UI.Input;
#endif

namespace TravelPlanner.Maui.Behaviors;

/// <summary>
/// Attached property that shows the "hand" (link) mouse cursor while hovering a clickable view.
/// MAUI has no cursor API, so on Windows this sets the native element's ProtectedCursor.
/// On other platforms it does nothing (touch devices have no hover cursor).
/// Usage in XAML: behaviors:HandCursor.IsEnabled="True"
/// </summary>
public static class HandCursor
{
    public static readonly BindableProperty IsEnabledProperty = BindableProperty.CreateAttached(
        "IsEnabled", typeof(bool), typeof(HandCursor), false, propertyChanged: OnIsEnabledChanged);

    public static bool GetIsEnabled(BindableObject view) => (bool)view.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(BindableObject view, bool value) => view.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(BindableObject bindable, object oldValue, object newValue)
    {
        if (bindable is not VisualElement element)
        {
            return;
        }

        // The native control is created later (and can be recreated), so re-apply whenever the handler changes.
        element.HandlerChanged -= OnHandlerChanged;
        if ((bool)newValue)
        {
            element.HandlerChanged += OnHandlerChanged;
        }

        Apply(element);
    }

    private static void OnHandlerChanged(object? sender, EventArgs e)
    {
        if (sender is VisualElement element)
        {
            Apply(element);
        }
    }

    /// <summary>
    /// Every Button and ImageButton in the app shows the hand cursor, whether or not its XAML sets IsEnabled
    /// (called once from MauiProgram). Tapped cards and other views still set the attached property.
    /// </summary>
    public static void ForAllButtons()
    {
#if WINDOWS
        static void Hand(Microsoft.UI.Xaml.UIElement view)
        {
            if (ProtectedCursorProperty is not null)
                ProtectedCursorProperty.SetValue(view, InputSystemCursor.Create(InputSystemCursorShape.Hand));
        }
        Microsoft.Maui.Handlers.ButtonHandler.Mapper.AppendToMapping("HandCursor", (handler, _) => Hand(handler.PlatformView));
        Microsoft.Maui.Handlers.ImageButtonHandler.Mapper.AppendToMapping("HandCursor", (handler, _) => Hand(handler.PlatformView));
#endif
    }

    private static void Apply(VisualElement element)
    {
#if WINDOWS
        if (element.Handler?.PlatformView is Microsoft.UI.Xaml.UIElement platformView && ProtectedCursorProperty is not null)
        {
            var cursor = GetIsEnabled(element) ? InputSystemCursor.Create(InputSystemCursorShape.Hand) : null;
            ProtectedCursorProperty.SetValue(platformView, cursor);
        }
#endif
    }

#if WINDOWS
    // UIElement.ProtectedCursor is protected, so it can only be reached from outside via reflection.
    private static readonly PropertyInfo? ProtectedCursorProperty = typeof(Microsoft.UI.Xaml.UIElement)
        .GetProperty("ProtectedCursor", BindingFlags.Instance | BindingFlags.NonPublic);
#endif
}
