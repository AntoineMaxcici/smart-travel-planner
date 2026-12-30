using TravelPlanner.Core.ViewModels;

namespace TravelPlanner.Maui.Views;

public partial class MyTripsPage : ContentPage
{
    private readonly MyTripsViewModel viewModel;
    private bool introPlayed;

    private bool? twoColumns;

    public MyTripsPage(MyTripsViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = this.viewModel = viewModel;
        SizeChanged += (_, _) => ApplyColumns(Width);
    }

    /// <summary>The narrowest window that shows the trip cards in two columns.</summary>
    public const double TwoColumnWidth = 900;

    // Phones and narrow windows: one card per row. Wide windows: two, with the header as wide as the grid.
    private void ApplyColumns(double width)
    {
        if (width <= 0) return;
        var wide = width >= TwoColumnWidth;
        if (wide == twoColumns) return;
        twoColumns = wide;
        TripList.ItemsLayout = wide
            ? new GridItemsLayout(2, ItemsLayoutOrientation.Vertical) { VerticalItemSpacing = 18, HorizontalItemSpacing = 0 }
            : new LinearItemsLayout(ItemsLayoutOrientation.Vertical) { ItemSpacing = 18 };
        ListHeader.MaximumWidthRequest = wide ? 1560 : 760;
        FilterBar.MaximumWidthRequest = wide ? 1560 : 760;
    }

    // Reloads every time the page appears, so a trip created on the New Trip page shows up on return.
    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (viewModel.LoadCommand.CanExecute(null)) viewModel.LoadCommand.Execute(null);
        if (introPlayed) return;
        introPlayed = true;
        Hero.Opacity = 0;
        Hero.TranslationY = -24;
        NewTripButton.Scale = 0;
        await Task.WhenAll(Hero.FadeTo(1, 450, Easing.CubicOut), Hero.TranslateTo(0, 0, 450, Easing.CubicOut));
        await NewTripButton.ScaleTo(1, 380, Easing.SpringOut);
    }

    // The template's tour-card hover: the card lifts 10px and its photo zooms to 105%.
    private void OnCardPointerEntered(object? sender, PointerEventArgs e) => AnimateCard(sender, hovered: true);
    private void OnCardPointerExited(object? sender, PointerEventArgs e) => AnimateCard(sender, hovered: false);

    private static void AnimateCard(object? sender, bool hovered)
    {
        if (sender is not VisualElement card) return;
        // Only stop the previous lift; cancelling everything would also freeze the entrance fade.
        card.AbortAnimation("TranslateTo");
        _ = card.TranslateTo(0, hovered ? -10 : 0, 300, Easing.CubicOut);
        if (card is not Element element) return;
        // The stock photo and the destination photo over it zoom together.
        foreach (var name in new[] { "CardPhoto", "CardDestinationPhoto" })
        {
            if (element.FindByName<Image>(name) is not { } photo) continue;
            photo.AbortAnimation("ScaleTo");
            _ = photo.ScaleTo(hovered ? 1.05 : 1, 450, Easing.CubicOut);
        }
    }

    // Cards rise and fade in as they are first shown.
    private async void OnCardLoaded(object? sender, EventArgs e)
    {
        if (sender is not VisualElement card) return;
        card.Opacity = 0;
        card.TranslationY = 28;
        await Task.WhenAll(card.FadeTo(1, 420, Easing.CubicOut), card.TranslateTo(0, 0, 420, Easing.CubicOut));
    }
}
