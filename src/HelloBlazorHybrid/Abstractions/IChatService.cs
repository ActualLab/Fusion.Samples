using System.Runtime.Serialization;
using MessagePack;

namespace Samples.HelloBlazorHybrid.Abstractions;

public interface IChatService : IComputeService
{
    [CommandHandler]
    Task PostMessage(Chat_Post command, CancellationToken cancellationToken = default);

    [ComputeMethod]
    Task<int> GetMessageCount();
    [ComputeMethod]
    Task<ChatMessage[]> GetMessages(int count, CancellationToken cancellationToken = default);
    [ComputeMethod]
    Task<Unit> PseudoGetAnyTail();
}

[DataContract, MessagePackObject]
// ReSharper disable once InconsistentNaming
public partial record Chat_Post(
    [property: DataMember(Order = 0), Key(0)] string Name,
    [property: DataMember(Order = 1), Key(1)] string Text
    ) : ICommand<Unit>;
