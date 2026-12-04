using System.Runtime.Serialization;
using PolyType;
using NbKey = Nerdbank.MessagePack.KeyAttribute;
using MessagePack;

namespace Samples.RpcBenchmark;

[DataContract, GenerateShape, MessagePackObject]
public sealed partial class HelloReply
{
    [DataMember(Order = 0), Key(0), NbKey(0)] public Hello Response { get; set; } = null!;
}
