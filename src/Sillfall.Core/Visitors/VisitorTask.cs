namespace Sillfall.Core.Visitors;

/// <summary>What a snow guest is doing on this visit (ADR-0020). Normal visits stay <see cref="None"/>.</summary>
public enum VisitorTask : byte
{
    None = 0,
    Steal = 1,
    BuildSnowman = 2,
    BuildIgloo = 3,
    BuildCastle = 4,
    BuildSnowSanta = 5,
    BuildSleigh = 6,
    BuildEffigy = 7,
}
