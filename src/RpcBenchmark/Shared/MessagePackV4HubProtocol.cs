// Adapted from Microsoft.AspNetCore.SignalR.Protocols.MessagePack (dotnet/aspnetcore v11.0.0, MIT license):
// the same "messagepack" hub protocol, ported to MessagePack for C# v4. The original package is built on
// MessagePack v2, which can't run in a process that loads MessagePack v4.

using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.ExceptionServices;
using MessagePack;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Protocol;

namespace Samples.RpcBenchmark;

public sealed class MessagePackV4HubProtocol(MessagePackSerializerOptions? options = null) : IHubProtocol
{
    private const int ErrorResult = 1;
    private const int VoidResult = 2;
    private const int NonVoidResult = 3;
    private const int MaxLengthPrefixSize = 5;

    private readonly MessagePackSerializerOptions _options = options ?? MessagePackByteSerializer.DefaultOptions;

    public string Name => "messagepack";
    public int Version => 2;
    public TransferFormat TransferFormat => TransferFormat.Binary;

    public bool IsVersionSupported(int version)
        => version <= Version;

    public bool TryParseMessage(
        ref ReadOnlySequence<byte> input, IInvocationBinder binder, [NotNullWhen(true)] out HubMessage? message)
    {
        if (!TryParseLengthPrefixed(ref input, out var payload)) {
            message = null;
            return false;
        }

        var reader = new MessagePackReader(payload);
        try {
            message = ParseMessage(ref reader, binder);
        }
        finally {
            reader.Dispose();
        }
        return message != null;
    }

    public void WriteMessage(HubMessage message, IBufferWriter<byte> output)
    {
        var bytes = GetMessageBytes(message);
        output.Write(bytes.Span);
    }

    public ReadOnlyMemory<byte> GetMessageBytes(HubMessage message)
    {
        var writer = new MessagePackWriter();
        try {
            WriteMessageCore(message, ref writer);
            var length = checked((int)writer.BytesWritten);
            Span<byte> prefix = stackalloc byte[MaxLengthPrefixSize];
            var prefixLength = WriteLengthPrefix(length, prefix);
            var result = new byte[prefixLength + length];
            prefix[..prefixLength].CopyTo(result);
            writer.WriteTo(result.AsSpan(prefixLength));
            return result;
        }
        finally {
            writer.Dispose();
        }
    }

    // Parsing

    private HubMessage? ParseMessage(ref MessagePackReader reader, IInvocationBinder binder)
    {
        var itemCount = reader.ReadArrayHeader();
        var messageType = ReadInt32(ref reader, "messageType");
        return messageType switch {
            HubProtocolConstants.InvocationMessageType => CreateInvocationMessage(ref reader, binder, itemCount),
            HubProtocolConstants.StreamInvocationMessageType => CreateStreamInvocationMessage(ref reader, binder, itemCount),
            HubProtocolConstants.StreamItemMessageType => CreateStreamItemMessage(ref reader, binder),
            HubProtocolConstants.CompletionMessageType => CreateCompletionMessage(ref reader, binder),
            HubProtocolConstants.CancelInvocationMessageType => CreateCancelInvocationMessage(ref reader),
            HubProtocolConstants.PingMessageType => PingMessage.Instance,
            HubProtocolConstants.CloseMessageType => CreateCloseMessage(ref reader, itemCount),
            HubProtocolConstants.AckMessageType => new AckMessage(ReadInt64(ref reader, "sequenceId")),
            HubProtocolConstants.SequenceMessageType => new SequenceMessage(ReadInt64(ref reader, "sequenceId")),
            _ => null, // Future protocol changes can add message types, old clients ignore them
        };
    }

    private HubMessage CreateInvocationMessage(ref MessagePackReader reader, IInvocationBinder binder, int itemCount)
    {
        var headers = ReadHeaders(ref reader);
        var invocationId = ReadString(ref reader, "invocationId");
        // An empty invocation ID stands for null, i.e. a non-blocking invocation
        if (string.IsNullOrEmpty(invocationId))
            invocationId = null;
        var target = ReadString(ref reader, "target");
        ThrowIfNullOrEmpty(target, "target for Invocation message");

        object?[] arguments;
        try {
            arguments = BindArguments(ref reader, binder.GetParameterTypes(target));
        }
        catch (Exception e) {
            return new InvocationBindingFailureMessage(invocationId, target, ExceptionDispatchInfo.Capture(e));
        }

        var streams = itemCount > 5 ? ReadStreamIds(ref reader) : null;
        return ApplyHeaders(headers, new InvocationMessage(invocationId, target, arguments, streams));
    }

    private HubMessage CreateStreamInvocationMessage(ref MessagePackReader reader, IInvocationBinder binder, int itemCount)
    {
        var headers = ReadHeaders(ref reader);
        var invocationId = ReadString(ref reader, "invocationId");
        ThrowIfNullOrEmpty(invocationId, "invocation ID for StreamInvocation message");
        var target = ReadString(ref reader, "target");
        ThrowIfNullOrEmpty(target, "target for StreamInvocation message");

        object?[] arguments;
        try {
            arguments = BindArguments(ref reader, binder.GetParameterTypes(target));
        }
        catch (Exception e) {
            return new InvocationBindingFailureMessage(invocationId, target, ExceptionDispatchInfo.Capture(e));
        }

        var streams = itemCount > 5 ? ReadStreamIds(ref reader) : null;
        return ApplyHeaders(headers, new StreamInvocationMessage(invocationId, target, arguments, streams));
    }

    private HubMessage CreateStreamItemMessage(ref MessagePackReader reader, IInvocationBinder binder)
    {
        var headers = ReadHeaders(ref reader);
        var invocationId = ReadString(ref reader, "invocationId");
        ThrowIfNullOrEmpty(invocationId, "invocation ID for StreamItem message");

        object? value;
        try {
            value = DeserializeObject(ref reader, binder.GetStreamItemType(invocationId), "item");
        }
        catch (Exception e) {
            return new StreamBindingFailureMessage(invocationId, ExceptionDispatchInfo.Capture(e));
        }
        return ApplyHeaders(headers, new StreamItemMessage(invocationId, value));
    }

    private CompletionMessage CreateCompletionMessage(ref MessagePackReader reader, IInvocationBinder binder)
    {
        var headers = ReadHeaders(ref reader);
        var invocationId = ReadString(ref reader, "invocationId");
        ThrowIfNullOrEmpty(invocationId, "invocation ID for Completion message");
        var resultKind = ReadInt32(ref reader, "resultKind");

        string? error = null;
        object? result = null;
        var hasResult = false;
        switch (resultKind) {
        case ErrorResult:
            error = ReadString(ref reader, "error");
            break;
        case NonVoidResult:
            hasResult = true;
            var itemType = TryGetReturnType(binder, invocationId);
            if (itemType is null)
                reader.Skip();
            else if (itemType == typeof(RawResult))
                result = new RawResult(new ReadOnlySequence<byte>(reader.ReadRaw()));
            else {
                try {
                    result = DeserializeObject(ref reader, itemType, "argument");
                }
                catch (Exception e) {
                    error = $"Error trying to deserialize result to {itemType.Name}. {e.Message}";
                    hasResult = false;
                }
            }
            break;
        case VoidResult:
            break;
        default:
            throw new InvalidDataException("Invalid invocation result kind.");
        }
        return ApplyHeaders(headers, new CompletionMessage(invocationId, error, result, hasResult));
    }

    private static CancelInvocationMessage CreateCancelInvocationMessage(ref MessagePackReader reader)
    {
        var headers = ReadHeaders(ref reader);
        var invocationId = ReadString(ref reader, "invocationId");
        ThrowIfNullOrEmpty(invocationId, "invocation ID for CancelInvocation message");
        return ApplyHeaders(headers, new CancelInvocationMessage(invocationId));
    }

    private static CloseMessage CreateCloseMessage(ref MessagePackReader reader, int itemCount)
    {
        var error = ReadString(ref reader, "error");
        var allowReconnect = itemCount > 2 && ReadBoolean(ref reader, "allowReconnect");
        // An empty string is still an error
        return error == null && !allowReconnect ? CloseMessage.Empty : new CloseMessage(error, allowReconnect);
    }

    private object?[] BindArguments(ref MessagePackReader reader, IReadOnlyList<Type> parameterTypes)
    {
        var argumentCount = ReadArrayLength(ref reader, "arguments");
        if (parameterTypes.Count != argumentCount)
            throw new InvalidDataException(
                $"Invocation provides {argumentCount} argument(s) but target expects {parameterTypes.Count}.");

        try {
            var arguments = new object?[argumentCount];
            for (var i = 0; i < argumentCount; i++)
                arguments[i] = DeserializeObject(ref reader, parameterTypes[i], "argument");
            return arguments;
        }
        catch (Exception e) {
            throw new InvalidDataException(
                "Error binding arguments. Make sure that the types of the provided values match the types of the hub method being invoked.", e);
        }
    }

    private object? DeserializeObject(ref MessagePackReader reader, Type type, string field)
    {
        try {
            return reader.Deserialize(type, _options);
        }
        catch (Exception e) {
            throw new InvalidDataException($"Deserializing object of the `{type.Name}` type for '{field}' failed.", e);
        }
    }

    private static Dictionary<string, string>? ReadHeaders(ref MessagePackReader reader)
    {
        var headerCount = ReadMapLength(ref reader, "headers");
        if (headerCount == 0)
            return null;

        var headers = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < headerCount; i++) {
            var key = ReadString(ref reader, $"headers[{i}].Key");
            ThrowIfNullOrEmpty(key, "key in header");
            var value = ReadString(ref reader, $"headers[{i}].Value");
            ThrowIfNullOrEmpty(value, "value in header");
            headers.Add(key, value);
        }
        return headers;
    }

    private static string[]? ReadStreamIds(ref MessagePackReader reader)
    {
        var count = ReadArrayLength(ref reader, "streamIds");
        if (count == 0)
            return null;

        var streams = new string[count];
        for (var i = 0; i < count; i++) {
            var id = reader.ReadString();
            ThrowIfNullOrEmpty(id, "value in streamIds received");
            streams[i] = id;
        }
        return streams;
    }

    // Writing

    private void WriteMessageCore(HubMessage message, ref MessagePackWriter writer)
    {
        switch (message) {
        case InvocationMessage m:
            writer.WriteArrayHeader(6);
            writer.WriteInt32(HubProtocolConstants.InvocationMessageType);
            WriteHeaders(m.Headers, ref writer);
            if (string.IsNullOrEmpty(m.InvocationId))
                writer.WriteNil();
            else
                writer.WriteString(m.InvocationId);
            writer.WriteString(m.Target);
            WriteArguments(m.Arguments, ref writer);
            WriteStreamIds(m.StreamIds, ref writer);
            break;
        case StreamInvocationMessage m:
            writer.WriteArrayHeader(6);
            writer.WriteInt32(HubProtocolConstants.StreamInvocationMessageType);
            WriteHeaders(m.Headers, ref writer);
            writer.WriteString(m.InvocationId);
            writer.WriteString(m.Target);
            WriteArguments(m.Arguments, ref writer);
            WriteStreamIds(m.StreamIds, ref writer);
            break;
        case StreamItemMessage m:
            writer.WriteArrayHeader(4);
            writer.WriteInt32(HubProtocolConstants.StreamItemMessageType);
            WriteHeaders(m.Headers, ref writer);
            writer.WriteString(m.InvocationId);
            WriteArgument(m.Item, ref writer);
            break;
        case CompletionMessage m:
            var resultKind = m.Error != null ? ErrorResult : m.HasResult ? NonVoidResult : VoidResult;
            writer.WriteArrayHeader(resultKind != VoidResult ? 5 : 4);
            writer.WriteInt32(HubProtocolConstants.CompletionMessageType);
            WriteHeaders(m.Headers, ref writer);
            writer.WriteString(m.InvocationId);
            writer.WriteInt32(resultKind);
            if (resultKind == ErrorResult)
                writer.WriteString(m.Error);
            else if (resultKind == NonVoidResult)
                WriteArgument(m.Result, ref writer);
            break;
        case CancelInvocationMessage m:
            writer.WriteArrayHeader(3);
            writer.WriteInt32(HubProtocolConstants.CancelInvocationMessageType);
            WriteHeaders(m.Headers, ref writer);
            writer.WriteString(m.InvocationId);
            break;
        case PingMessage:
            writer.WriteArrayHeader(1);
            writer.WriteInt32(HubProtocolConstants.PingMessageType);
            break;
        case CloseMessage m:
            writer.WriteArrayHeader(3);
            writer.WriteInt32(HubProtocolConstants.CloseMessageType);
            if (string.IsNullOrEmpty(m.Error))
                writer.WriteNil();
            else
                writer.WriteString(m.Error);
            writer.WriteBoolean(m.AllowReconnect);
            break;
        case AckMessage m:
            writer.WriteArrayHeader(2);
            writer.WriteInt32(HubProtocolConstants.AckMessageType);
            writer.WriteInt64(m.SequenceId);
            break;
        case SequenceMessage m:
            writer.WriteArrayHeader(2);
            writer.WriteInt32(HubProtocolConstants.SequenceMessageType);
            writer.WriteInt64(m.SequenceId);
            break;
        default:
            throw new InvalidDataException($"Unexpected message type: {message.GetType().Name}");
        }
    }

    private void WriteArguments(object?[]? arguments, ref MessagePackWriter writer)
    {
        if (arguments is null) {
            writer.WriteArrayHeader(0);
            return;
        }

        writer.WriteArrayHeader(arguments.Length);
        foreach (var argument in arguments)
            WriteArgument(argument, ref writer);
    }

    private void WriteArgument(object? argument, ref MessagePackWriter writer)
    {
        if (argument == null)
            writer.WriteNil();
        else if (argument is RawResult rawResult)
            writer.WriteRaw(rawResult.RawSerializedData);
        else
            writer.Serialize(argument.GetType(), argument, _options);
    }

    private static void WriteStreamIds(string[]? streamIds, ref MessagePackWriter writer)
    {
        if (streamIds == null) {
            writer.WriteArrayHeader(0);
            return;
        }

        writer.WriteArrayHeader(streamIds.Length);
        foreach (var streamId in streamIds)
            writer.WriteString(streamId);
    }

    private static void WriteHeaders(IDictionary<string, string>? headers, ref MessagePackWriter writer)
    {
        if (headers == null) {
            writer.WriteMapHeader(0);
            return;
        }

        writer.WriteMapHeader(headers.Count);
        foreach (var (key, value) in headers) {
            writer.WriteString(key);
            writer.WriteString(value);
        }
    }

    // Length prefix: a 7-bit varint of at most 5 bytes, as in SignalR's BinaryMessageFormatter

    private static int WriteLengthPrefix(int length, Span<byte> output)
    {
        var size = 0;
        do {
            var current = (byte)(length & 0x7f);
            length >>= 7;
            if (length > 0)
                current |= 0x80;
            output[size++] = current;
        } while (length > 0);
        return size;
    }

    private static bool TryParseLengthPrefixed(ref ReadOnlySequence<byte> buffer, out ReadOnlySequence<byte> payload)
    {
        payload = default;
        if (buffer.IsEmpty)
            return false;

        Span<byte> prefix = stackalloc byte[MaxLengthPrefixSize];
        var prefixBytes = buffer.Length >= MaxLengthPrefixSize ? prefix : prefix[..(int)buffer.Length];
        buffer.Slice(0, prefixBytes.Length).CopyTo(prefixBytes);

        var length = 0L;
        var numBytes = 0;
        byte current;
        do {
            if (numBytes >= prefixBytes.Length) {
                if (numBytes == MaxLengthPrefixSize)
                    throw new FormatException("Messages over 2GB in size are not supported.");
                return false; // The prefix is incomplete
            }
            current = prefixBytes[numBytes];
            length |= (long)(current & 0x7f) << (numBytes * 7);
            numBytes++;
        } while ((current & 0x80) != 0);

        if (length > int.MaxValue)
            throw new FormatException("Messages over 2GB in size are not supported.");
        if (buffer.Length < numBytes + length)
            return false;

        payload = buffer.Slice(numBytes, (int)length);
        buffer = buffer.Slice(numBytes + length);
        return true;
    }

    // Helpers

    private static Type? TryGetReturnType(IInvocationBinder binder, string invocationId)
    {
        try {
            return binder.GetReturnType(invocationId);
        }
        catch (Exception) {
            // A binder that can't tell the return type makes the result skipped, as in the original protocol
            return null;
        }
    }

    private static T ApplyHeaders<T>(IDictionary<string, string>? source, T destination)
        where T : HubInvocationMessage
    {
        if (source is { Count: > 0 })
            destination.Headers = source;
        return destination;
    }

    private static void ThrowIfNullOrEmpty([NotNull] string? target, string message)
    {
        if (string.IsNullOrEmpty(target))
            throw new InvalidDataException($"Null or empty {message}.");
    }

    private static bool ReadBoolean(ref MessagePackReader reader, string field)
    {
        try {
            return reader.ReadBoolean();
        }
        catch (Exception e) {
            throw new InvalidDataException($"Reading '{field}' as Boolean failed.", e);
        }
    }

    private static int ReadInt32(ref MessagePackReader reader, string field)
    {
        try {
            return reader.ReadInt32();
        }
        catch (Exception e) {
            throw new InvalidDataException($"Reading '{field}' as Int32 failed.", e);
        }
    }

    private static long ReadInt64(ref MessagePackReader reader, string field)
    {
        try {
            return reader.ReadInt64();
        }
        catch (Exception e) {
            throw new InvalidDataException($"Reading '{field}' as Int64 failed.", e);
        }
    }

    private static string? ReadString(ref MessagePackReader reader, string field)
    {
        try {
            return reader.ReadString();
        }
        catch (Exception e) {
            throw new InvalidDataException($"Reading '{field}' as String failed.", e);
        }
    }

    private static int ReadMapLength(ref MessagePackReader reader, string field)
    {
        try {
            return reader.ReadMapHeader();
        }
        catch (Exception e) {
            throw new InvalidDataException($"Reading map length for '{field}' failed.", e);
        }
    }

    private static int ReadArrayLength(ref MessagePackReader reader, string field)
    {
        try {
            return reader.ReadArrayHeader();
        }
        catch (Exception e) {
            throw new InvalidDataException($"Reading array length for '{field}' failed.", e);
        }
    }
}
