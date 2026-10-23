using CryptoManager.Net.Bots.Dca;

namespace CryptoManager.Net.Bots.Parameters;

public enum ParameterKind
{
    Decimal,
    Integer,
    Enum,
    Boolean
}

/// <summary>
/// Metadata of one configurable field - the ONE source of input limits (ARCHITEKTUR §4.3). The UI takes bounds, step
/// and ⓘ text from here, validation rule V01 checks ranges against it, and the stage-3 optimizer takes its search
/// space from it.
/// </summary>
/// <param name="Path">Dotted camelCase JSON path in <see cref="DcaBotConfig"/>'s canonical JSON.</param>
/// <param name="DisplayName">German UI label (Bitsgap wording where one exists).</param>
/// <param name="Unit">Display unit ("%", "USDT", "x", "s", "min") or null.</param>
/// <param name="Min">Inclusive lower bound (numeric kinds only).</param>
/// <param name="Max">Inclusive upper bound (numeric kinds only).</param>
/// <param name="Step">Input step (numeric kinds only).</param>
/// <param name="DefaultValue">decimal for numeric kinds, the enum value, or bool. For <see cref="IsOptional"/> fields
/// this is the value to suggest when the user switches the field on - the config default itself is null.</param>
/// <param name="Optimizable">Whether the stage-3 optimizer may vary this field.</param>
/// <param name="InfoText">One German sentence for the ⓘ tooltip.</param>
public sealed record ParameterDescriptor(
    string Path,
    string DisplayName,
    ParameterKind Kind,
    string? Unit,
    decimal? Min,
    decimal? Max,
    decimal? Step,
    object? DefaultValue,
    FieldClass FieldClass,
    bool Optimizable,
    string InfoText)
{
    /// <summary>Null in the default configuration (switched off, or only used in another mode, e.g. trailing TP
    /// parameters in regular mode).</summary>
    public bool IsOptional { get; init; }

    /// <summary>The enum type for <see cref="ParameterKind.Enum"/>.</summary>
    public Type? EnumType { get; init; }

    public IReadOnlyList<string> EnumValues => EnumType == null ? [] : Enum.GetNames(EnumType);

    public bool IsNumeric => Kind is ParameterKind.Decimal or ParameterKind.Integer;
}
