namespace ETS2.Navigator.Routing;

public sealed record RouteRequest(
    MapPoint Start,
    MapPoint Destination,
    double MaximumSnapDistanceMeters = 250);
