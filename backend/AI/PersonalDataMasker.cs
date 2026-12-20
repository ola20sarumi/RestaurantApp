using System.Text.RegularExpressions;

namespace backend.AI;

// Replaces phone numbers and email addresses in text with placeholders, so what customers type into an AI feature
// doesn't carry their contact details to the model (privacy rule, docs/ai-threat-model.md). Names and street
// addresses can't be detected reliably this way; the features don't ask for them and never log message text.
public static partial class PersonalDataMasker
{
    public const string PhonePlaceholder = "[phone number removed]";
    public const string EmailPlaceholder = "[email removed]";

    // 10 to 15 digits, optionally starting with + or (, with at most two separators (space, dash, dot, brackets)
    // between digits: 08031234567, +234 803 123 4567, (0803) 123-4567. Not inside a word, so the digits in a
    // 32-character order reference stay. Prices written with commas (1,500,000) and short numbers (2 x 3500) don't match.
    [GeneratedRegex(@"(?<![\w+(])[+(]?\d(?:[\s\-.()]{0,2}\d){9,14}(?![\w])")]
    private static partial Regex Phone();

    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9\-]+(?:\.[A-Za-z0-9\-]+)*\.[A-Za-z]{2,}")]
    private static partial Regex Email();

    public static string Mask(string text) =>
        // Emails first: an email can contain a long run of digits that would otherwise look like a phone number.
        Phone().Replace(Email().Replace(text, EmailPlaceholder), PhonePlaceholder);
}
