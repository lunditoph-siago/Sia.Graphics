using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace Sia.D3D12.Generators;

[DataContract]
internal sealed record Selection(
    [property: DataMember(IsRequired = true)] string[] Enums,
    [property: DataMember(IsRequired = true)] string[] Records,
    [property: DataMember(IsRequired = true)] string[] Exports,
    [property: DataMember(IsRequired = true)] Dictionary<string, string[]> Devices,
    [property: DataMember(IsRequired = true)] Dictionary<string, string[]> Commands,
    [property: DataMember(IsRequired = true)] Dictionary<string, string[]> Queue,
    [property: DataMember(IsRequired = true)] Dictionary<string, string[]> Dxgi)
{
    internal IEnumerable<(string File, Dictionary<string, string[]> Interfaces)> Groups()
    {
        yield return ("Devices.g.cs", Devices);
        yield return ("Commands.g.cs", Commands);
        yield return ("Queue.g.cs", Queue);
        yield return ("Dxgi.g.cs", Dxgi);
    }

    internal static Selection Parse(string text)
    {
        var serializer = new DataContractJsonSerializer(typeof(Selection),
            new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true });
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(text));
        var selection = (Selection?)serializer.ReadObject(stream)
            ?? throw new InvalidDataException("Expected a D3D12 binding selection.");
        var names = selection.Enums.Concat(selection.Records).Concat(selection.Exports)
            .Concat(selection.Groups().SelectMany(group => group.Interfaces.Keys));
        var seen = new HashSet<string>();
        foreach (var name in names) {
            if (string.IsNullOrEmpty(name) || !seen.Add(name))
                throw new InvalidDataException($"Missing or repeated D3D12 symbol '{name}'.");
        }
        return selection;
    }
}
