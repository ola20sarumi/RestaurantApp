using Microsoft.Extensions.AI;

namespace backend.AI;

// The outermost layer of the IChatClient pipeline, so it applies to every AI feature without each one remembering to.
// Before a conversation reaches the model it masks phone numbers and emails in the customer's messages
// (PersonalDataMasker) and drops their AuthorName, which a feature might fill with the customer's name.
// System messages, the assistant's own messages and tool results are written by our code and are left as they are:
// tool results must be safe by construction (AiOrderView, never the Order entity).
public sealed class PrivacyChatClient(IChatClient innerClient) : DelegatingChatClient(innerClient)
{
    public override Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        base.GetResponseAsync(Protect(messages), options, cancellationToken);

    public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        base.GetStreamingResponseAsync(Protect(messages), options, cancellationToken);

    private static List<ChatMessage> Protect(IEnumerable<ChatMessage> messages) =>
        messages.Select(message => message.Role == ChatRole.User ? Protect(message) : message).ToList();

    // A copy, so the caller's conversation history isn't changed.
    private static ChatMessage Protect(ChatMessage message) =>
        new(message.Role, message.Contents
            .Select(content => content is TextContent text ? new TextContent(PersonalDataMasker.Mask(text.Text)) : content)
            .ToList())
        {
            MessageId = message.MessageId,
            CreatedAt = message.CreatedAt,
            AuthorName = null,
        };
}
