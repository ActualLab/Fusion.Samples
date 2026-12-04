using System.Runtime.Serialization;
using MessagePack;

namespace Samples.Benchmark;

[DataContract, MessagePackObject]
public sealed partial record TestItem : IHasId<long>
{
    [System.ComponentModel.DataAnnotations.Key]
    [DataMember(Order = 0), Key(0)] public long Id { get; init; }
    [DataMember(Order = 1), Key(1)] public long Version { get; init; }
    [DataMember(Order = 2), Key(2)] public DateTime CreatedAt { get; init; }
    [DataMember(Order = 3), Key(3)] public DateTime ModifiedAt { get; init; }
    [DataMember(Order = 4), Key(4)] public string Name { get; init; } = "";
}
