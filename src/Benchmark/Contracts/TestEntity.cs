using System.ComponentModel.DataAnnotations;
using System.Runtime.Serialization;

namespace Samples.Benchmark;

[DataContract, MessagePack.MessagePackObject]
public sealed partial record TestItem : IHasId<long>
{
    [Key]
    [DataMember(Order = 0), MessagePack.Key(0)] public long Id { get; init; }
    [DataMember(Order = 1), MessagePack.Key(1)] public long Version { get; init; }
    [DataMember(Order = 2), MessagePack.Key(2)] public DateTime CreatedAt { get; init; }
    [DataMember(Order = 3), MessagePack.Key(3)] public DateTime ModifiedAt { get; init; }
    [DataMember(Order = 4), MessagePack.Key(4)] public string Name { get; init; } = "";
}
