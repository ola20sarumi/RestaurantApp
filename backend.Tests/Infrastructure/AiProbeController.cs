using backend.AI;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;

namespace backend.Tests.Infrastructure;

// A stand-in AI feature that exists only in the tests (ApiFactory adds this assembly's controllers), so the switch and
// the 503 fallback can be tested before a real AI feature exists. "ai-probe/on" is switched on in ApiFactory's config,
// "ai-probe/off" is not.
[ApiController]
[Route("api/test/ai-probe")]
public class AiProbeController(IChatClient chat) : ControllerBase
{
    public const string OnFeature = "TestProbe";
    public const string OffFeature = "TestProbeOff";

    [HttpPost("on")]
    [AiFeature(OnFeature)]
    public async Task<string> On(CancellationToken cancellationToken) =>
        (await chat.GetResponseAsync("Hello", cancellationToken: cancellationToken)).Text;

    [HttpPost("off")]
    [AiFeature(OffFeature)]
    public async Task<string> Off(CancellationToken cancellationToken) =>
        (await chat.GetResponseAsync("Hello", cancellationToken: cancellationToken)).Text;
}
