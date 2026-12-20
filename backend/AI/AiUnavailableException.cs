namespace backend.AI;

// Thrown by the registered IChatClient whenever the model can't answer: AI isn't configured, the call timed out, the
// provider returned an error or couldn't be reached. Callers catch this one type and fall back (an AI endpoint returns
// 503 problem details) instead of handling each provider's own exceptions. The message never contains prompt text.
public class AiUnavailableException(string message, Exception? innerException = null)
    : Exception(message, innerException);
