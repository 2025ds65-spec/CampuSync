using System.Text.RegularExpressions;

namespace CampusSync.Api.Services;

internal sealed record ComplaintRecommendation(
    string Category,
    double CategoryConfidence,
    string CategoryReason,
    string CategorySource,
    string? CategoryModelVersion,
    IReadOnlyList<string> CategoryEvidence,
    string Priority,
    string PriorityReason);

internal static partial class ComplaintRecommendationService
{
    private static readonly IReadOnlyDictionary<string, string[]> CategoryTerms =
        new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["Academics"] = ["academic", "course", "teacher", "instructor", "class", "lecture",
                "attendance", "syllabus", "assignment", "grade", "grading", "quiz"],
            ["Administration"] = ["admin", "office", "registrar", "staff", "document",
                "transcript", "certificate", "process", "application"],
            ["Campus Facilities"] = ["facility", "building", "classroom", "elevator", "maintenance",
                "chair", "desk", "washroom", "laboratory", "lighting", "water"],
            ["Fees & Finance"] = ["fee", "fees", "payment", "invoice", "refund", "scholarship",
                "fine", "challan", "tuition"],
            ["Food & Dining"] = ["food", "cafeteria", "canteen", "dining", "meal"],
            ["Health & Wellbeing"] = ["health", "clinic", "medical", "doctor", "mental",
                "counseling", "wellbeing"],
            ["Hostel & Accommodation"] = ["hostel", "dorm", "roommate", "residence",
                "accommodation"],
            ["IT & Wi-Fi"] = ["wifi", "internet", "eduroam", "network", "computer", "portal",
                "login", "printer", "connectivity"],
            ["Library"] = ["library", "book", "librarian", "reading"],
            ["Safety & Security"] = ["safety", "security", "guard", "theft", "harassment",
                "bullying", "unsafe", "fire", "injury", "assault", "danger", "dangerous",
                "electric", "hazard"],
            ["Transport & Parking"] = ["transport", "bus", "parking", "shuttle", "driver", "route"],
            ["Examinations"] = ["exam", "examination", "result", "paper", "midterm", "final",
                "invigilator"]
        };

    private static readonly string[] HighPriorityTerms =
        ["urgent", "danger", "dangerous", "fire", "injury", "injured", "unsafe", "assault",
         "harassment", "exposed", "electric shock", "gas leak", "emergency"];

    private static readonly string[] MediumPriorityTerms =
        ["repeated", "frequent", "multiple", "several", "blocked", "unavailable", "outage",
         "days", "week", "many students", "affecting"];

    private static readonly HashSet<string> StopWords =
        ["about", "after", "again", "also", "an", "and", "are", "as", "at", "because", "been",
         "before", "being", "by", "could", "for", "from", "has", "have", "in", "into", "is",
         "it", "issue", "issues", "near", "of", "on", "our", "problem", "problems", "the",
         "their", "there", "this", "through", "to", "unable", "was", "were", "with", "would",
         "your"];

    public static ComplaintRecommendation Recommend(
        string title,
        string body,
        CategoryModelPrediction? modelPrediction = null)
    {
        var text = $"{title} {body}".ToLowerInvariant();
        var tokens = Tokenize(text);
        var scores = CategoryTerms
            .Select(category => new
            {
                Category = category.Key,
                Score = category.Value.Sum(term =>
                    term.Contains(' ')
                        ? (text.Contains(term, StringComparison.Ordinal) ? 2 : 0)
                        : tokens.Contains(term) ? 1 : 0)
            })
            .Where(item => item.Score > 0)
            .OrderByDescending(item => item.Score)
            .ThenBy(item => item.Category, StringComparer.Ordinal)
            .ToArray();

        var keywordCategory = scores.Length == 0 ? "Other" : scores[0].Category;
        var keywordConfidence = scores.Length == 0
            ? 0
            : Math.Round(scores[0].Score / (double)scores.Sum(item => item.Score), 2);
        var keywordReason = scores.Length == 0
            ? "No category-specific terms were found; review the category manually."
            : $"Matched terms associated with {keywordCategory}; check the suggestion before submitting.";

        var useModel = modelPrediction is { BelowThreshold: false };
        var category = useModel ? modelPrediction!.Category : keywordCategory;
        var confidence = useModel ? modelPrediction!.Confidence : keywordConfidence;
        var categorySource = useModel ? "tfidf-logistic-regression" : "keyword-fallback";
        var categoryReason = useModel
            ? $"The text model suggested {category} ({confidence:P0} confidence). Review or change it before submitting."
            : modelPrediction is { BelowThreshold: true }
                ? $"The text model was uncertain, so the existing keyword suggestion is shown. {keywordReason}"
                : keywordReason;
        var categoryEvidence = useModel ? modelPrediction!.Evidence : Array.Empty<string>();

        var priority = HighPriorityTerms.Any(term => text.Contains(term, StringComparison.Ordinal))
            ? "high"
            : MediumPriorityTerms.Any(term => text.Contains(term, StringComparison.Ordinal))
                ? "medium"
                : "low";
        var priorityReason = priority switch
        {
            "high" => "Safety or urgent language was detected.",
            "medium" => "The description indicates repeated, widespread, or unavailable service.",
            _ => "No explicit urgency or widespread-impact terms were detected."
        };
        return new ComplaintRecommendation(
            category,
            confidence,
            categoryReason,
            categorySource,
            useModel ? modelPrediction!.ModelVersion : null,
            categoryEvidence,
            priority,
            priorityReason);
    }

    public static double Similarity(string left, string right)
    {
        var leftTokens = Tokenize(left);
        var rightTokens = Tokenize(right);
        if (leftTokens.Count == 0 || rightTokens.Count == 0) return 0;
        var common = leftTokens.Intersect(rightTokens).Count();
        var union = leftTokens.Union(rightTokens).Count();
        return Math.Round(common / (double)union, 2);
    }

    private static HashSet<string> Tokenize(string value) =>
        TokenRegex().Matches(value.Replace("wi-fi", "wifi", StringComparison.OrdinalIgnoreCase)
                .ToLowerInvariant())
            .Select(match => match.Value)
            .Where(token => token.Length >= 3 && !StopWords.Contains(token))
            .ToHashSet(StringComparer.Ordinal);

    [GeneratedRegex("[a-z0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex TokenRegex();
}
