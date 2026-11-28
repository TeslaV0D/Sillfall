using Sillfall.Core.Surfaces;

namespace Sillfall.Core.SnowPlay;

/// <summary>What a snow-mode hit test found under the pointer.</summary>
public enum SnowHitKind : byte
{
    Nothing = 0,
    Ball = 1,
    Sculpture = 2,
    Pile = 3,
}

/// <summary>Result of <see cref="SnowPlayController.HitTest"/>.</summary>
public readonly record struct SnowHit(SnowHitKind Kind, int Id, int PartIndex, SurfaceKey Surface, float LocalX)
{
    public static SnowHit Nothing { get; } = new(SnowHitKind.Nothing, 0, 0, default, 0f);

    public static SnowHit ForBall(int id) => new(SnowHitKind.Ball, id, 0, default, 0f);

    public static SnowHit ForSculpture(int id, int partIndex) => new(SnowHitKind.Sculpture, id, partIndex, default, 0f);

    public static SnowHit ForPile(SurfaceKey surface, float localX) => new(SnowHitKind.Pile, 0, 0, surface, localX);
}
