using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Primitives;

/// <summary>
/// Immutable axis-aligned rectangular boundaries of a battle sector.
/// </summary>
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

    public double Width => MaxX - MinX;

    public double Height => MaxY - MinY;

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

        return DomainResult.Success(new SectorBounds(minX, maxX, minY, maxY));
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

        return center.X - radius >= MinX
            && center.X + radius <= MaxX
            && center.Y - radius >= MinY
            && center.Y + radius <= MaxY;
    }
}
