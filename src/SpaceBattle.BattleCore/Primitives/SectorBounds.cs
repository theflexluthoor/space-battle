using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Primitives;

/// <summary>
/// Immutable axis-aligned rectangular boundaries of a battle sector.
/// </summary>
[JsonConverter(typeof(SectorBoundsJsonConverter))]
public readonly record struct SectorBounds
{
    private SectorBounds(double minX, double maxX, double minY, double maxY)
    {
        MinX = minX;
        MaxX = maxX;
        MinY = minY;
        MaxY = maxY;
    }

    public double MinX { get; }

    public double MaxX { get; }

    public double MinY { get; }

    public double MaxY { get; }

    [JsonIgnore]
    public double Width => MaxX - MinX;

    [JsonIgnore]
    public double Height => MaxY - MinY;

    [JsonIgnore]
    public bool IsInitialized => MaxX > MinX && MaxY > MinY;

    public static DomainResult<SectorBounds> Create(double minX, double maxX, double minY, double maxY)
    {
        if (!double.IsFinite(minX) || !double.IsFinite(maxX) || !double.IsFinite(minY) || !double.IsFinite(maxY))
        {
            return DomainResult.Failure<SectorBounds>(
                "SectorBounds.NonFiniteCoordinates",
                "Sector boundary coordinates must be finite numbers.");
        }

        if (minX >= maxX)
        {
            return DomainResult.Failure<SectorBounds>(
                "SectorBounds.InvalidHorizontalRange",
                "MinX must be strictly less than MaxX.");
        }

        if (minY >= maxY)
        {
            return DomainResult.Failure<SectorBounds>(
                "SectorBounds.InvalidVerticalRange",
                "MinY must be strictly less than MaxY.");
        }

        if (!double.IsFinite(maxX - minX) || !double.IsFinite(maxY - minY))
        {
            return DomainResult.Failure<SectorBounds>(
                "SectorBounds.RangeOverflow",
                "Sector width and height must be finite numbers.");
        }

        return DomainResult.Success(new SectorBounds(
            NormalizeZero(minX),
            NormalizeZero(maxX),
            NormalizeZero(minY),
            NormalizeZero(maxY)));
    }

    public static DomainResult<SectorBounds> CreateFromSize(double width, double height)
    {
        return Create(0.0, width, 0.0, height);
    }

    public bool Contains(Vector2D point)
    {
        return IsInitialized
            && point.X >= MinX
            && point.X <= MaxX
            && point.Y >= MinY
            && point.Y <= MaxY;
    }

    public bool ContainsCircle(Vector2D center, double radius)
    {
        if (!IsInitialized || !double.IsFinite(radius) || radius < 0.0)
        {
            return false;
        }

        return radius <= center.X - MinX
            && radius <= MaxX - center.X
            && radius <= center.Y - MinY
            && radius <= MaxY - center.Y;
    }

    private static double NormalizeZero(double value)
    {
        return value == 0.0 ? 0.0 : value;
    }
}
