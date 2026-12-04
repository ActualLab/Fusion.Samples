using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Runtime.Serialization;
using Microsoft.EntityFrameworkCore;
using ActualLab.Fusion.Authentication;

namespace Samples.Blazor.Abstractions;

// Entity
[Index(nameof(UserId))]
[Index(nameof(CreatedAt))]
[DataContract, MessagePack.MessagePackObject]
public partial class ChatMessage
{
    [Key, DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    [DataMember(Order = 0), MessagePack.Key(0)] public long Id { get; set; }
    [DataMember(Order = 1), MessagePack.Key(1)] public string UserId { get; set; } = "";
    [DataMember(Order = 2), MessagePack.Key(2)] public DateTime CreatedAt { get; set; }
    [Required, MaxLength(4000)]
    [DataMember(Order = 3), MessagePack.Key(3)] public string Text { get; set; } = "";
}

[DataContract, MessagePack.MessagePackObject]
public partial record ChatMessageList
{
    // Must be sorted by ChatMessage.Id
    [DataMember(Order = 0), MessagePack.Key(0)] public ImmutableArray<ChatMessage> Messages { get; init; } = ImmutableArray<ChatMessage>.Empty;
    [DataMember(Order = 1), MessagePack.Key(1)] public ImmutableDictionary<string, User> Users { get; init; } = ImmutableDictionary<string, User>.Empty;
}

public interface IChatService : IComputeService
{
    // Commands
    [CommandHandler]
    Task<ChatMessage> Post(Chat_Post command, CancellationToken cancellationToken = default);

    // Queries
    [ComputeMethod]
    Task<ChatMessageList> GetChatTail(int length, CancellationToken cancellationToken = default);
    [ComputeMethod]
    Task<long> GetUserCount(CancellationToken cancellationToken = default);
    [ComputeMethod]
    Task<long> GetActiveUserCount(CancellationToken cancellationToken = default);
}

[DataContract, MessagePack.MessagePackObject]
// ReSharper disable once InconsistentNaming
public partial record Chat_Post(
    [property: DataMember(Order = 0), MessagePack.Key(0)] string Text,
    [property: DataMember(Order = 1), MessagePack.Key(1)] Session Session
    ) : ISessionCommand<ChatMessage>;
