using Microsoft.Extensions.AI;

namespace backend.AI;

// Registered as the IChatClient when AI isn't configured (no AI:Endpoint or AI:Model), so code that depends on
// IChatClient still starts, and every call fails the same way an unreachable model does.
public sealed class UnconfiguredChatClient : IChatClient
{
    private const string Message = "AI is not configured (set AI:Endpoint and AI:Model).";

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new AiUnavailableException(Message);

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new AiUnavailableException(Message);

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose()
    {
    }
}
