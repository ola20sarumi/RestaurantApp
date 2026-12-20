using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.Options;

namespace backend.AI;

// The AI features, by the name of their config switch (AI:Features:<name>). Add a feature here when it is built, and
// put [AiFeature(AiFeatures.<Name>)] on its endpoints.
public static class AiFeatures
{
    public const string OrderingAssistant = "OrderingAssistant";

    // Listed by GET /api/ai/features, so the frontend can hide what's switched off.
    public static readonly IReadOnlyList<string> All = [OrderingAssistant];
}

// Answers "is this AI feature on?": AI is configured (AI:Endpoint and AI:Model) and the feature's switch is true.
public class AiFeatureSwitch(IOptionsMonitor<AiOptions> options)
{
    public bool IsEnabled(string feature)
    {
        var current = options.CurrentValue;
        return current.IsConfigured && current.Features.TryGetValue(feature, out var enabled) && enabled;
    }
}

// Put on an AI feature's controller or action. When the feature is switched off (or AI isn't configured), the request
// is answered with 503 problem details before the action runs, so the model is never called. When the model fails
// while the feature is on, AiUnavailableExceptionFilter answers with the same kind of 503.
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class AiFeatureAttribute(string feature) : Attribute, IAsyncActionFilter
{
    public string Feature { get; } = feature;

    public Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var features = context.HttpContext.RequestServices.GetRequiredService<AiFeatureSwitch>();
        if (features.IsEnabled(Feature))
        {
            return next();
        }

        context.Result = AiUnavailableExceptionFilter.Unavailable(context.HttpContext);
        return Task.CompletedTask;
    }
}

// Turns AiUnavailableException (the model timed out, failed, or isn't configured) into 503 problem details, the same
// way online payment answers when Paystack is off. Registered for every controller in AddAi's MVC setup. If a streamed
// response has already started, the status can no longer change; a streaming endpoint must handle that itself.
public sealed class AiUnavailableExceptionFilter : IExceptionFilter
{
    // Shown to customers (describeApiError() in the frontend displays `detail`), so it says what still works.
    public const string Detail = "This feature isn't available right now. You can still browse the menu and order as usual.";

    public void OnException(ExceptionContext context)
    {
        if (context.Exception is AiUnavailableException)
        {
            context.Result = Unavailable(context.HttpContext);
            context.ExceptionHandled = true;
        }
    }

    internal static ObjectResult Unavailable(HttpContext httpContext)
    {
        var problem = httpContext.RequestServices.GetRequiredService<ProblemDetailsFactory>()
            .CreateProblemDetails(httpContext, StatusCodes.Status503ServiceUnavailable, detail: Detail);
        return new ObjectResult(problem) { StatusCode = StatusCodes.Status503ServiceUnavailable };
    }
}
