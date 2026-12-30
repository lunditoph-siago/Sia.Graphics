using System.Globalization;

namespace Sia.Shader.Layout;

public readonly record struct CapabilityValue
{
    public CapabilityValueKind Kind { get; }
    public bool IsKnown { get; }
    public ulong Number { get; }
    public string? Text { get; }

    private CapabilityValue(
        CapabilityValueKind kind,
        ulong number = 0,
        string? text = null,
        bool isKnown = true)
    {
        Kind = kind;
        IsKnown = isKnown;
        Number = number;
        Text = text;
    }

    public static CapabilityValue Boolean(bool value) => new(CapabilityValueKind.Boolean, value ? 1ul : 0ul);
    public static CapabilityValue UInt32(uint value) => new(CapabilityValueKind.UInt32, value);
    public static CapabilityValue UInt64(ulong value) => new(CapabilityValueKind.UInt64, value);

    public static CapabilityValue String(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new(CapabilityValueKind.String, text: value);
    }

    public static CapabilityValue Unknown(CapabilityValueKind kind)
    {
        if (!Enum.IsDefined(kind)) {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }
        return new(kind, isKnown: false);
    }

    public bool IsInteger => Kind is CapabilityValueKind.UInt32 or CapabilityValueKind.UInt64;

    public override string ToString() => !IsKnown ? $"Unknown({Kind})" : Kind switch {
        CapabilityValueKind.Boolean => Number != 0 ? "true" : "false",
        CapabilityValueKind.UInt32 or CapabilityValueKind.UInt64 => Number.ToString(CultureInfo.InvariantCulture),
        _ => Text ?? ""
    };
}
