using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace backend.AI;

// Wraps every model call. It logs what's needed to watch the AI features (model, duration, token counts, finish
// reason, names of the tools the model called) and NEVER the text: no prompts, replies or tool arguments, because
// customers may type personal details (privacy rule in docs/ai-threat-model.md). Microsoft.Extensions.AI's own
// LoggingChatClient logs full messages at Trace level, so it is deliberately not used.
//
// It also turns every failure (timeout, provider error, network error) into AiUnavailableException, so callers
// handle one exception type. A cancellation requested by the caller (e.g. the customer closed the page) still
// surfaces as OperationCanceledException.
public sealed class SafeLoggingChatClient(IChatClient innerClient, ILogger<SafeLoggingChatClient> logger, AiOptions options)
    : DelegatingChatClient(innerClient)
{
    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? chatOptions = null, CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var response = await base.GetResponseAsync(messages, chatOptions, cancellationToken);
            var toolCalls = response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Select(c => c.Name);
            LogSuccess(stopwatch.Elapsed, streamed: false, response.Usage, response.FinishReason, toolCalls);
            return response;
        }
        catch (Exception exception) when (!IsCallerCancellation(exception, cancellationToken))
        {
            throw Fail(stopwatch.Elapsed, streamed: false, exception);
        }
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? chatOptions = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();
        UsageDetails? usage = null;
        ChatFinishReason? finishReason = null;
        var toolCalls = new List<string>();

        // C# can't `yield` inside a try block that has a catch, so the enumerator is driven by hand.
        IAsyncEnumerator<ChatResponseUpdate>? updates = null;
        try
        {
            updates = base.GetStreamingResponseAsync(messages, chatOptions, cancellationToken).GetAsyncEnumerator(cancellationToken);
            while (true)
            {
                ChatResponseUpdate update;
                try
                {
                    if (!await updates.MoveNextAsync())
                    {
                        break;
                    }
                    update = updates.Current;
                }
                catch (Exception exception) when (!IsCallerCancellation(exception, cancellationToken))
                {
                    throw Fail(stopwatch.Elapsed, streamed: true, exception);
                }

                finishReason = update.FinishReason ?? finishReason;
                foreach (var content in update.Contents)
                {
                    if (content is UsageContent usageContent)
                    {
                        usage = usageContent.Details;
                    }
                    else if (content is FunctionCallContent call)
                    {
                        toolCalls.Add(call.Name);
                    }
                }
                yield return update;
            }
        }
        finally
        {
            if (updates is not null)
            {
                await updates.DisposeAsync();
            }
        }

        LogSuccess(stopwatch.Elapsed, streamed: true, usage, finishReason, toolCalls);
    }

    private static bool IsCallerCancellation(Exception exception, CancellationToken cancellationToken) =>
        exception is OperationCanceledException && cancellationToken.IsCancellationRequested;

    private void LogSuccess(TimeSpan elapsed, bool streamed, UsageDetails? usage, ChatFinishReason? finishReason,
        IEnumerable<string> toolCalls) =>
        logger.LogInformation(
            "AI call succeeded: model {Model} (digest {ModelDigest}), streamed {Streamed}, {ElapsedMs} ms, " +
            "tokens in {InputTokens} out {OutputTokens}, finish reason {FinishReason}, tool calls [{ToolCalls}]",
            options.Model, DigestOrNone(), streamed, (long)elapsed.TotalMilliseconds,
            usage?.InputTokenCount, usage?.OutputTokenCount, finishReason?.Value, string.Join(", ", toolCalls));

    private AiUnavailableException Fail(TimeSpan elapsed, bool streamed, Exception exception)
    {
        var reason = exception is OperationCanceledException or TimeoutException
            ? $"no answer within {options.TimeoutSeconds} s"
            : exception.GetType().Name;
        // Only the exception type is logged, not its message: provider error messages can quote the request.
        logger.LogWarning(
            "AI call failed: model {Model} (digest {ModelDigest}), streamed {Streamed}, {ElapsedMs} ms, reason {Reason}",
            options.Model, DigestOrNone(), streamed, (long)elapsed.TotalMilliseconds, reason);
        return new AiUnavailableException($"The AI model is unavailable ({reason}).", exception);
    }

    private string DigestOrNone() => options.ModelDigest is { Length: > 0 } digest ? digest : "not set";
}
