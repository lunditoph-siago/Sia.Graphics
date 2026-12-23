using System.Globalization;

namespace Sia.Shader.Layout;

public readonly record struct CapabilityValue
{
    public CapabilityValueKind Kind { get; }
    public bool IsKnown { get; }
    public ulong Number { get; }
    public string? Text { get; }

    private CapabilityValue(CapabilityValueKind kind, bool isKnown, ulong number, string? text)
    {
        Kind = kind;
        IsKnown = isKnown;
        Number = number;
        Text = text;
    }

    public static CapabilityValue Boolean(bool value) => new(CapabilityValueKind.Boolean, true, value ? 1ul : 0ul, null);
    public static CapabilityValue UInt32(uint value) => new(CapabilityValueKind.UInt32, true, value, null);
    public static CapabilityValue UInt64(ulong value) => new(CapabilityValueKind.UInt64, true, value, null);
    public static CapabilityValue String(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new(CapabilityValueKind.String, true, 0, value);
    }

    public static CapabilityValue Unknown(CapabilityValueKind kind)
    {
        if (!Enum.IsDefined(kind)) {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }
        return new(kind, false, 0, null);
    }

    public bool IsInteger => Kind is CapabilityValueKind.UInt32 or CapabilityValueKind.UInt64;

    public override string ToString() => !IsKnown ? $"Unknown({Kind})" : Kind switch {
        CapabilityValueKind.Boolean => Number != 0 ? "true" : "false",
        CapabilityValueKind.UInt32 or CapabilityValueKind.UInt64 => Number.ToString(CultureInfo.InvariantCulture),
        _ => Text ?? ""
    };

}
