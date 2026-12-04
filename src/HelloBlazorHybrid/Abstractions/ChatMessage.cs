using System.Runtime.Serialization;
using MessagePack;

namespace Samples.HelloBlazorHybrid.Abstractions;

[DataContract, MessagePackObject]
public partial record ChatMessage(
    [property: DataMember(Order = 0), Key(0)] DateTime Time,
    [property: DataMember(Order = 1), Key(1)] string Name,
    [property: DataMember(Order = 2), Key(2)] string Text
);
