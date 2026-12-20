using backend.AI;
using Microsoft.AspNetCore.Mvc;

namespace backend.Controllers;

[ApiController]
[Route("api/ai")]
public class AiController(AiFeatureSwitch features) : ControllerBase
{
    // GET /api/ai/features: which AI features are on, e.g. { "orderingAssistant": false }, so the frontend shows only
    // those. Anonymous: it reveals nothing but on/off (not the model, endpoint or key).
    [HttpGet("features")]
    public Dictionary<string, bool> GetFeatures() =>
        AiFeatures.All.ToDictionary(f => char.ToLowerInvariant(f[0]) + f[1..], features.IsEnabled);
}
