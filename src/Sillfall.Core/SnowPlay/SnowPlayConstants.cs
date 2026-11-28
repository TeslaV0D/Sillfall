namespace Sillfall.Core.SnowPlay;

/// <summary>
/// Tuning values for snow play, in device-independent pixels (ADR-0020). Multiply with
/// <c>context.PixelScale</c> (or <c>CursorScale</c> for cursor radii) before use. All are estimates.
/// </summary>
public static class SnowPlayConstants
{
    /// <summary>Gravity for balls, sculpture parts, sacks, props and visitors, DIP/s² (estimate).</summary>
    public const float RigidGravity = 1400f;

    /// <summary>Linear air drag on thrown balls, 1/s (estimate).</summary>
    public const float BallAirDrag = 0.3f;

    /// <summary>Vertical bounce factor on landing (estimate).</summary>
    public const float BallRestitution = 0.15f;

    /// <summary>Rolling resistance as a share of g (estimate).</summary>
    public const float RollingResistance = 0.08f;

    /// <summary>Impact speed (normal) above which a ball bursts, DIP/s (estimate). Packed balls × 1.5.</summary>
    public const float BallBreakSpeed = 900f;

    /// <summary>Below this radius a ball turns into a clump, DIP (estimate).</summary>
    public const float MinBallRadius = 4f;

    /// <summary>Rolling stops growing here, DIP (estimate).</summary>
    public const float MaxBallRadius = 34f;

    /// <summary>Cap for the user's flick, DIP/s (estimate).</summary>
    public const float MaxThrowSpeed = 2500f;

    /// <summary>How deep a rolling ball bites into the pile, as a share of its radius (estimate).</summary>
    public const float PickupDepthShare = 0.6f;

    /// <summary>Share of bitten snow that sticks; the rest is pushed beside the track (estimate).</summary>
    public const float Stickiness = 0.85f;

    /// <summary>Upper ball sits this share of its radius into the lower one (estimate).</summary>
    public const float StackEmbedShare = 0.15f;

    /// <summary>Upper / lower radius above which the stack is unstable (estimate).</summary>
    public const float StackMaxRatio = 1.05f;

    /// <summary>A sculpture slides when window acceleration exceeds this many g (same as snow piles).</summary>
    public const float StaticFrictionG = 2.5f;

    /// <summary>Kinetic friction while a sculpture slides, in g (same as snow piles).</summary>
    public const float KineticFrictionG = 1.2f;

    /// <summary>Sculptures melt at this share of the field melt rate (compact snow, estimate).</summary>
    public const float SculptureMeltShare = 0.35f;

    /// <summary>Snow v2 jerk threshold that also breaks a stack, DIP/s (estimate).</summary>
    public const float JerkThreshold = 2500f;

    /// <summary>|wind.X| above which small balls creep on flat surfaces, DIP/s (estimate).</summary>
    public const float SpindriftWind = 110f;

    /// <summary>Wind acceleration coefficient so a 6 DIP ball creeps and a 30 DIP ball does not (estimate).</summary>
    public const float WindPush = 18f;

    /// <summary>Horizontal snap distance onto a lower ball, as a share of the lower radius (estimate).</summary>
    public const float StackSnapShare = 0.5f;

    /// <summary>Initial sideways speed when an unstable stack rolls off, DIP/s (estimate).</summary>
    public const float UnstableRollSpeed = 60f;

    /// <summary>Visitor launch threshold when hit by a ball, DIP/s (estimate).</summary>
    public const float VisitorLaunchDelta = 120f;

    /// <summary>Ball-ball restitution (estimate).</summary>
    public const float BallBallRestitution = 0.1f;

    /// <summary>Prop bounce restitution (estimate).</summary>
    public const float PropRestitution = 0.3f;

    /// <summary>How long a prop lies before it starts to fade, seconds (estimate).</summary>
    public const float PropLife = 6f;

    /// <summary>Prop fade duration, seconds (estimate).</summary>
    public const float PropFade = 0.5f;

    /// <summary>Most sculptures at once (user + guests).</summary>
    public const int MaxSculptures = 6;

    /// <summary>Most loose balls the user may have. Starting a further one crumbles the oldest.</summary>
    public const int MaxUserBalls = 12;

    /// <summary>Ball pool (user balls plus parts of broken sculptures).</summary>
    public const int MaxBalls = 32;

    /// <summary>Most loose props (carrot, coal, twigs, hat, sack).</summary>
    public const int MaxProps = 24;

    /// <summary>Snow mode turns itself off after this long without pointer input, seconds.</summary>
    public const float SnowModeIdleTimeout = 60f;

    /// <summary>Frost-frame fade when leaving snow mode, seconds.</summary>
    public const float SnowModeLeaveFade = 0.3f;

    /// <summary>Frost frame thickness, DIP (estimate).</summary>
    public const float FrostFrameDip = 12f;

    /// <summary>Frost frame alpha (estimate).</summary>
    public const float FrostFrameAlpha = 0.35f;

    /// <summary>Hit slack above the pile top for grabbing snow, DIP (estimate).</summary>
    public const float PileHitSlack = 8f;

    /// <summary>Minimum pile height to start a seed ball, DIP (estimate).</summary>
    public const float PileHitMinHeight = 3f;

    /// <summary>Seed ball radius when grabbing a pile, DIP (estimate).</summary>
    public const float SeedRadius = 5f;

    /// <summary>Cursor spring frequency while dragging, 1/s (estimate).</summary>
    public const float DragSpringOmega = 18f;

    /// <summary>How high the cursor may be above the pile while still rolling, plus radius, DIP (estimate).</summary>
    public const float RollCursorSlack = 24f;

    /// <summary>Place vs throw threshold on release, DIP/s (estimate).</summary>
    public const float ThrowSpeedThreshold = 300f;

    /// <summary>Smoothed cursor velocity time constant, seconds (same as the snow brush).</summary>
    public const float CursorVelocityTau = 0.07f;

    /// <summary>Cap thickness on a sculpture, DIP (estimate).</summary>
    public const float CapMaxDip = 6f;

    /// <summary>Volume of one Frostl scoop, DIP² (estimate).</summary>
    public const float FrostlScoop = 70f;

    /// <summary>Frostl scoop radius, DIP (estimate).</summary>
    public const float FrostlScoopRadius = 8f;

    /// <summary>Frostl sack capacity, DIP² (estimate).</summary>
    public const float FrostlSackCapacity = 4000f;

    /// <summary>Block volume Bröckel carries, DIP² (estimate).</summary>
    public const float BuildBlockVolume = 220f;

    /// <summary>Snowman volume needed, DIP² (estimate).</summary>
    public const float SnowmanVolume = 3200f;

    /// <summary>Mini snowman volume needed, DIP² (estimate).</summary>
    public const float MiniSnowmanVolume = 1200f;

    /// <summary>Igloo volume needed, DIP² (estimate).</summary>
    public const float IglooVolume = 4500f;

    /// <summary>Castle volume needed, DIP² (estimate).</summary>
    public const float CastleVolume = 5000f;

    /// <summary>Snow Santa volume needed, DIP² (estimate).</summary>
    public const float SnowSantaVolume = 4000f;

    /// <summary>Sleigh volume needed, DIP² (estimate).</summary>
    public const float SleighVolume = 3000f;

    /// <summary>Effigy volume needed, DIP² (estimate).</summary>
    public const float EffigyVolume = 2500f;

    /// <summary>Field melt rate without rain, 1/s (matches <c>SnowEffect</c>).</summary>
    public const float FieldMeltRate = 0.08f;

    /// <summary>Field melt linear term, DIP/s (matches <c>SnowEffect</c>).</summary>
    public const float FieldMeltLinear = 0.15f;

    /// <summary>Extra melt per unit of rain intensity (matches <c>SnowEffect</c>).</summary>
    public const float RainMeltRate = 0.3f;

    /// <summary>Snow density for 2D mass (only ratios matter).</summary>
    public const float SnowDensity = 1f;

    /// <summary>Visitor mass is this many times a snow disc of radius 0.5·height.</summary>
    public const float VisitorMassFactor = 4f;

    public static float VolumeNeeded(SculptureKind kind) => kind switch
    {
        SculptureKind.Snowman => SnowmanVolume,
        SculptureKind.MiniSnowman => MiniSnowmanVolume,
        SculptureKind.Igloo => IglooVolume,
        SculptureKind.Castle => CastleVolume,
        SculptureKind.SnowSanta => SnowSantaVolume,
        SculptureKind.Sleigh => SleighVolume,
        SculptureKind.Effigy => EffigyVolume,
        _ => MiniSnowmanVolume,
    };
}
