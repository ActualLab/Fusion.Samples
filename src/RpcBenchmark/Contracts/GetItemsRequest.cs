using System.Runtime.Serialization;
using PolyType;
using NbKey = Nerdbank.MessagePack.KeyAttribute;
using MessagePack;

namespace Samples.RpcBenchmark;

[DataContract, GenerateShape, MessagePackObject]
public sealed partial class GetItemsRequest
{
    [DataMember(Order = 0), Key(0), NbKey(0)] public int DataSize { get; set; }
    [DataMember(Order = 1), Key(1), NbKey(1)] public int DelayEvery { get; set; } = 1;
    [DataMember(Order = 2), Key(2), NbKey(2)] public int Count { get; set; }
}
