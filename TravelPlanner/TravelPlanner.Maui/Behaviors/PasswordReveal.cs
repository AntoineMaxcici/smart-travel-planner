namespace TravelPlanner.Maui.Behaviors;

/// <summary>
/// Shows or hides the characters of a password Entry and updates the eye button that controls it.
/// </summary>
public static class PasswordReveal
{
    private const string ShowIcon = "eye_open.png";
    private const string HideIcon = "eye_closed.png";

    public static void Toggle(Entry entry, ImageButton button)
    {
        entry.IsPassword = !entry.IsPassword;
        var hidden = entry.IsPassword;

        // Eye = "click to show"; crossed-out eye = "click to hide".
        button.Source = hidden ? ShowIcon : HideIcon;
        SemanticProperties.SetDescription(button, hidden ? "Show password" : "Hide password");
        ToolTipProperties.SetText(button, hidden ? "Show password" : "Hide password");
    }
}
