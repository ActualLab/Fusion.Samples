using System.Runtime.Serialization;
using ActualLab.Fusion.Authentication;
using MessagePack;

namespace Samples.Blazor.Abstractions;

[DataContract, MessagePackObject]
public partial record ComposedValue
{
    [DataMember(Order = 0), Key(0)] public string Parameter { get; init; } = "";
    [DataMember(Order = 1), Key(1)] public double Uptime { get; init; }
    [DataMember(Order = 2), Key(2)] public double? Sum { get; init; }
    [DataMember(Order = 3), Key(3)] public string LastChatMessage { get; init; } = "";
    [DataMember(Order = 4), Key(4)] public User? User { get; init; }
    [DataMember(Order = 5), Key(5)] public long ActiveUserCount { get; init; }
}

public interface IComposerService : IComputeService
{
    [ComputeMethod]
    Task<ComposedValue> GetComposedValue(
        Session session, string parameter,
        CancellationToken cancellationToken = default);
}

public interface ILocalComposerService : IComposerService { }
