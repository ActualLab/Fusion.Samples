using System.Runtime.Serialization;
using PolyType;
using NbKey = Nerdbank.MessagePack.KeyAttribute;
using MessagePack;

namespace Samples.RpcBenchmark;

[DataContract, GenerateShape, MessagePackObject]
public sealed partial class HelloRequest
{
    [DataMember(Order = 0), Key(0), NbKey(0)] public Hello Request { get; set; } = null!;
}
