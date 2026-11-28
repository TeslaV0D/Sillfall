namespace Sillfall.Core.SnowPlay;

/// <summary>What a finished (or partial) snow figure is. Shapes scale with volume; they never pop (ADR-0020).</summary>
public enum SculptureKind : byte
{
    /// <summary>Three discs, radius ratio 1 : 0.75 : 0.55. Built by Tuck or the user.</summary>
    Snowman = 0,

    /// <summary>Two discs. Built by the user.</summary>
    MiniSnowman = 1,

    /// <summary>Rounded rectangle from merged side-by-side balls. Built by the user.</summary>
    Wall = 2,

    /// <summary>Half-disc dome with a door cut-out. Built by Bröckel.</summary>
    Igloo = 3,

    /// <summary>Base block plus two towers with crenellations. Built by Bröckel.</summary>
    Castle = 4,

    /// <summary>Body ball, head ball, beard cone, hat. Built by Nordwin in December.</summary>
    SnowSanta = 5,

    /// <summary>Low runner shape with a curled front. Built by Nordwin in December.</summary>
    Sleigh = 6,

    /// <summary>Snow-material copy of a visitor. Easter egg, 5 % of build tasks.</summary>
    Effigy = 7,
}
