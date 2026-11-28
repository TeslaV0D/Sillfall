using System.Numerics;
using Sillfall.Core.Surfaces;

namespace Sillfall.Core.Effects.Snow;

/// <summary>
/// Narrow API that <see cref="SnowEffect"/> implements so snow play and visitors can lift, deposit and book snow
/// without writing pile heights themselves (ADR-0020). Set once on the other systems by the host.
/// </summary>
public interface ISnowWorld
{
    /// <summary>Existing pile, or <see langword="null"/> if the surface is not horizontal or not exposed.</summary>
    SnowField? FieldOf(SurfaceKey key);

    /// <summary>Display height of the bin under <paramref name="localX"/>, 0 when there is no field.</summary>
    float SurfaceHeightAt(SurfaceKey key, float localX);

    /// <summary>
    /// Lifts snow in the bins covering <paramref name="localX"/> ± <paramref name="radius"/>, up to
    /// <paramref name="maxDepth"/> pixels, and returns the taken volume in square pixels. Does not mark the field bare.
    /// </summary>
    float Take(SurfaceKey key, float localX, float radius, float maxDepth);

    /// <summary>Adds <paramref name="volume"/> spread across bins around <paramref name="localX"/>.</summary>
    void Deposit(SurfaceKey key, float localX, float volume, float spread);

    /// <summary>
    /// Spawns clumps into the snow effect. Returns how many were spawned. When the clump pool is full, the remainder
    /// is deposited on the nearest field below, never into thin air.
    /// </summary>
    int SpawnClumps(Vector2 at, Vector2 velocity, float volume, long homeWindow);

    /// <summary>Occupies bins under a sculpture or ball so relax treats them as a wall.</summary>
    void SetFootprint(SurfaceKey key, int bodyId, float localLeft, float localRight);

    /// <summary>Releases the bins previously occupied by <paramref name="bodyId"/>.</summary>
    void ClearFootprint(SurfaceKey key, int bodyId);

    /// <summary>The mass books. Everyone who moves snow writes here.</summary>
    ref SnowLedger Ledger { get; }

    /// <summary>Walks every live field. Used by the snow-guest planner (wall clock, not the frame loop).</summary>
    void ForEachField(FieldVisitor visit);
}

/// <summary>Called for every live snow field. Must not allocate.</summary>
public delegate void FieldVisitor(SurfaceKey key, SnowField field);
