namespace backend.AI;

// Bound from the "AI" config section. The API talks to the model through the OpenAI-compatible Chat Completions API,
// which Ollama serves at http://localhost:11434/v1, so switching between a local model and a hosted provider is a
// configuration change, not a code change. Without an Endpoint and a Model, AI is switched off: every call throws
// AiUnavailableException and the rest of the app works as before.
//
// Never commit a provider API key: in development use `dotnet user-secrets set "AI:ApiKey" "..."`, elsewhere AI__ApiKey.
// Ollama needs no key. See docs/ai-threat-model.md before building anything on top of this.
public class AiOptions
{
    public const string SectionName = "AI";

    // Base URL of the OpenAI-compatible API, including the version segment, e.g. "http://localhost:11434/v1".
    public string Endpoint { get; set; } = string.Empty;

    // Model name as the provider knows it, e.g. "llama3.2:3b" for Ollama.
    public string Model { get; set; } = string.Empty;

    // The model's digest (for Ollama, the ID `ollama list` shows), so logs and eval results record exactly which
    // weights answered: a tag such as "llama3.2:3b" can point to different weights over time. Optional.
    public string ModelDigest { get; set; } = string.Empty;

    public string ApiKey { get; set; } = string.Empty;

    // How long one model call may take before it fails; customers are waiting on it.
    public int TimeoutSeconds { get; set; } = 60;

    // One switch per AI feature (names in AiFeatures), e.g. "AI:Features:OrderingAssistant": true. A feature is on only
    // when AI is configured AND its switch is true; a missing switch means off. Switches are re-read when configuration
    // changes, so a feature can be turned off without a restart (Endpoint and Model need one).
    public Dictionary<string, bool> Features { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public bool IsConfigured =>
        Uri.TryCreate(Endpoint, UriKind.Absolute, out _) && !string.IsNullOrWhiteSpace(Model);
}
