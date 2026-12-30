using TravelPlanner.Core.Services;

namespace TravelPlanner.Core.Tests;

public sealed class TravelEstimateTests
{
    [Fact]
    public void ShortLegsAreWalked()
    {
        // Notre-Dame to Sainte-Chapelle, about 500 m.
        var leg = TravelEstimate.Estimate(48.8530, 2.3499, 48.8554, 2.3450);
        Assert.Equal(TravelMode.Walk, leg.Mode);
        Assert.InRange(leg.Minutes, 5, 12);
        Assert.StartsWith($"{leg.Minutes} min walk", leg.Label);
    }

    [Fact]
    public void LongerLegsUsePublicTransportAndVeryLongOnesATaxi()
    {
        // Louvre to La Défense, about 7 km.
        var city = TravelEstimate.Estimate(48.8606, 2.3376, 48.8924, 2.2360);
        Assert.Equal(TravelMode.PublicTransport, city.Mode);
        Assert.InRange(city.Minutes, 20, 45);
        // Paris to Versailles is fine by train; Paris to Reims (130 km) is not one city leg.
        Assert.Equal(TravelMode.Taxi, TravelEstimate.Estimate(48.8566, 2.3522, 49.2583, 4.0317).Mode);
    }
}
