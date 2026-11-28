using Sillfall.Core.Effects.Snow;
using Sillfall.Core.Simulation;
using Sillfall.Core.SnowPlay;
using Sillfall.Core.Surfaces;

namespace Sillfall.Core.Visitors;

/// <summary>
/// Who comes as a snow guest and with which task (ADR-0020). Date is injected so tests stay deterministic;
/// Nordwin only when that date is in December.
/// </summary>
public sealed class SnowGuestPlanner
{
    /// <summary>How often the snow-load check runs, seconds.</summary>
    public const float CheckInterval = 30f;

    /// <summary>Cooldown after a snow guest left, seconds.</summary>
    public const float Cooldown = 240f;

    public const float FloorHeightDip = 15f;

    public const float FloorShare = 0.5f;

    public const float WindowWidthDip = 300f;

    public const float WindowHeightDip = 12f;

    public const float WideSiteDip = 280f;

    private Pcg32 _random;
    private double _nextCheck;
    private double _cooldownUntil;

    public SnowGuestPlanner(ulong seed = 1)
    {
        _random = new Pcg32(seed);
        _nextCheck = CheckInterval;
    }

    public bool SnowGuestsEnabled { get; set; } = true;

    public VisitorFrequency Frequency { get; set; } = VisitorFrequency.Sometimes;

    /// <summary>Local calendar date, injected by the host.</summary>
    public DateOnly Today { get; set; } = new(2026, 6, 1);

    public bool IsDecember => Today.Month == 12;

    public double NextCheck => _nextCheck;

    public void NotifyGuestLeft(double now) => _cooldownUntil = now + Cooldown;

    public void ResetCooldown() => _cooldownUntil = 0;

    /// <summary>
    /// Whether a snow guest is due. When true, <see cref="Choose"/> names who and with which task.
    /// </summary>
    public bool IsDue(double now, ISnowWorld? world, float pixelScale, int sculptures, int visitors, VisitorFrequency frequency)
    {
        Frequency = frequency;
        if (!SnowGuestsEnabled || frequency == VisitorFrequency.Never || now < _nextCheck)
        {
            return false;
        }

        _nextCheck = now + CheckInterval;
        if (now < _cooldownUntil || visitors >= VisitorScheduler.MaxAtOnce(frequency) || world is null)
        {
            return false;
        }

        if (!HasSnowLoad(world, pixelScale))
        {
            return false;
        }

        float factor = frequency switch
        {
            VisitorFrequency.Rarely => 0.4f,
            VisitorFrequency.Often => 2f,
            _ => 1f,
        };

        return _random.NextFloat() < 0.15f * factor;
    }

    public (VisitorKind Kind, VisitorTask Task) Choose(ISnowWorld world, float pixelScale, int sculptures, IReadOnlyList<VisitorKind>? collected)
    {
        bool room = sculptures < SnowPlayConstants.MaxSculptures;
        bool snowmanSite = room && HasWindowSite(world, pixelScale);
        bool wideSite = room && HasWideSite(world, pixelScale);
        Span<(VisitorKind Kind, VisitorTask Task, float Weight)> options = stackalloc (VisitorKind, VisitorTask, float)[6];
        int n = 0;
        options[n++] = (VisitorKind.Frostl, VisitorTask.Steal, 0.45f);
        if (snowmanSite)
        {
            options[n++] = (VisitorKind.Tuck, VisitorTask.BuildSnowman, 0.35f);
        }

        if (wideSite)
        {
            options[n++] = (VisitorKind.Brockel, _random.NextFloat() < 0.3f ? VisitorTask.BuildCastle : VisitorTask.BuildIgloo, 0.15f);
        }

        if (IsDecember && room)
        {
            options[n++] = (VisitorKind.Nordwin, _random.NextFloat() < 0.25f ? VisitorTask.BuildSleigh : VisitorTask.BuildSnowSanta, 0.20f);
        }

        float total = 0f;
        for (int i = 0; i < n; i++)
        {
            total += options[i].Weight;
        }

        float pick = _random.NextFloat() * total;
        (VisitorKind kind, VisitorTask task, _) = options[0];
        for (int i = 0; i < n; i++)
        {
            pick -= options[i].Weight;
            if (pick < 0f)
            {
                kind = options[i].Kind;
                task = options[i].Task;
                break;
            }
        }

        if (task is not VisitorTask.None and not VisitorTask.Steal && _random.NextFloat() < 0.05f)
        {
            task = VisitorTask.BuildEffigy;
            if (kind is not (VisitorKind.Tuck or VisitorKind.Brockel or VisitorKind.Nordwin))
            {
                kind = VisitorKind.Tuck;
            }
        }

        _ = collected;
        _ = pixelScale;
        return (kind, task);
    }

    public static bool HasSnowLoad(ISnowWorld world, float scale)
    {
        float floorH = FloorHeightDip * scale;
        float windowW = WindowWidthDip * scale;
        float windowH = WindowHeightDip * scale;
        bool found = false;
        world.ForEachField((key, field) =>
        {
            if (found || field.IsBare)
            {
                return;
            }

            if (key.Edge == SurfaceEdge.Floor && field.Count > 0)
            {
                int tall = 0;
                ReadOnlySpan<float> h = field.Heights;
                for (int i = 0; i < h.Length; i++)
                {
                    if (h[i] >= floorH)
                    {
                        tall++;
                    }
                }

                found = tall >= field.Count * FloorShare;
            }
            else if (key.Edge == SurfaceEdge.Top && field.Width >= windowW && field.Volume >= field.Width * windowH)
            {
                found = true;
            }
        });

        return found;
    }

    public static bool HasWindowSite(ISnowWorld world, float scale)
    {
        float need = SnowPlayConstants.SnowmanVolume * scale * scale;
        bool found = false;
        world.ForEachField((key, field) =>
        {
            if (!found && key.Edge == SurfaceEdge.Top && field.Volume >= need && field.Width >= 80f * scale)
            {
                found = true;
            }
        });

        return found;
    }

    public static bool HasWideSite(ISnowWorld world, float scale)
    {
        float wide = WideSiteDip * scale;
        float need = SnowPlayConstants.IglooVolume * scale * scale;
        bool found = false;
        world.ForEachField((key, field) =>
        {
            if (!found && key.Edge == SurfaceEdge.Floor && field.Width >= wide && field.Volume >= need)
            {
                found = true;
            }
        });

        return found;
    }
}
