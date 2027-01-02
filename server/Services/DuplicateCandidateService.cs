using System.Text.RegularExpressions;

namespace CampusSync.Api.Services;

public sealed record DuplicateCandidate(Guid Id, string Title, string Category, string Status,
    double Similarity, IReadOnlyList<string> MatchedTerms);

/// <summary>TF-IDF cosine ranker matching the ML package's word unigram/bigram baseline.</summary>
public static partial class DuplicateCandidateService
{
    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "about", "after", "again", "also", "an", "and", "are", "as", "at", "because",
        "been", "before", "being", "by", "could", "for", "from", "has", "have", "in",
        "into", "is", "it", "issue", "issues", "near", "of", "on", "our", "problem",
        "problems", "the", "their", "there", "this", "through", "to", "unable", "was",
        "were", "with", "would", "your"
    };

    private sealed record Document(Guid Id, string Title, string Category, string Status,
        Dictionary<string, int> Terms);

    public static IReadOnlyList<DuplicateCandidate> Rank(
        string query,
        IEnumerable<(Guid Id, string Title, string Category, string Status, string Body)> source,
        int topK = 3,
        double minimumScore = 0.14)
    {
        if (string.IsNullOrWhiteSpace(query) || topK <= 0)
            return Array.Empty<DuplicateCandidate>();
        var queryTerms = ExtractTerms(query);
        if (queryTerms.Count == 0) return Array.Empty<DuplicateCandidate>();
        var sourceDocuments = source
            .Select(item => new Document(item.Id, item.Title, item.Category, item.Status,
                ExtractTerms($"{item.Title} {item.Body}")))
            .ToArray();
        var documents = sourceDocuments
            .Where(item => item.Terms.Count > 0)
            .ToArray();
        if (documents.Length == 0) return Array.Empty<DuplicateCandidate>();

        var documentFrequency = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var term in queryTerms.Keys.Concat(documents.SelectMany(item => item.Terms.Keys)).Distinct())
        {
            var count = (queryTerms.ContainsKey(term) ? 1 : 0) +
                        documents.Count(document => document.Terms.ContainsKey(term));
            documentFrequency[term] = count;
        }

        // Match duplicates.py: N = 1 (query) + total candidate docs in corpus.
        var documentCount = sourceDocuments.Length + 1;
        Dictionary<string, double> Vectorize(Dictionary<string, int> terms)
        {
            var vector = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var (term, count) in terms)
            {
                var idf = Math.Log((1.0 + documentCount) / (1.0 + documentFrequency[term])) + 1.0;
                vector[term] = (1.0 + Math.Log(count)) * idf;
            }
            var norm = Math.Sqrt(vector.Values.Sum(value => value * value));
            if (norm > 0)
                foreach (var term in vector.Keys.ToArray()) vector[term] /= norm;
            return vector;
        }

        var queryVector = Vectorize(queryTerms);
        return documents
            .Select(document =>
            {
                var documentVector = Vectorize(document.Terms);
                var shared = queryVector.Keys
                    .Where(documentVector.ContainsKey)
                    .Select(term => (Term: term, Contribution: queryVector[term] * documentVector[term]))
                    .OrderByDescending(item => item.Contribution)
                    .ThenBy(item => item.Term, StringComparer.Ordinal)
                    .ToArray();
                var rawScore = shared.Sum(item => item.Contribution);
                return (RawScore: rawScore, Candidate: new DuplicateCandidate(
                    document.Id,
                    document.Title,
                    document.Category,
                    document.Status,
                    Math.Round(rawScore, 4),
                    shared.Take(4).Select(item => item.Term).ToArray()));
            })
            .Where(item => item.RawScore >= minimumScore)
            .OrderByDescending(item => item.RawScore)
            .ThenBy(item => item.Candidate.Id)
            .Take(topK)
            .Select(item => item.Candidate)
            .ToArray();
    }

    private static Dictionary<string, int> ExtractTerms(string value)
    {
        var normalized = value.Replace("wi-fi", "wifi", StringComparison.OrdinalIgnoreCase)
            .ToLowerInvariant();
        var tokens = TokenRegex().Matches(normalized)
            .Select(match => match.Value)
            .Where(token => token.Length >= 3 && !StopWords.Contains(token))
            .ToArray();
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var token in tokens) result[token] = result.GetValueOrDefault(token) + 1;
        for (var index = 0; index + 1 < tokens.Length; index++)
        {
            var bigram = $"{tokens[index]} {tokens[index + 1]}";
            result[bigram] = result.GetValueOrDefault(bigram) + 1;
        }
        return result;
    }

    [GeneratedRegex("[a-z0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex TokenRegex();
}
