using System.Text.Json;
using System.Text.RegularExpressions;

namespace CampusSync.Api.Services;

public sealed record CategoryModelPrediction(
    string Category,
    double Confidence,
    double ConfidenceThreshold,
    string ModelVersion,
    IReadOnlyList<string> Evidence,
    bool BelowThreshold);

/// <summary>
/// Runtime implementation of the exported scikit-learn TF-IDF + multinomial
/// logistic-regression weights. It avoids a Python process for each request.
/// </summary>
public sealed class ComplaintCategoryModelService
{
    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "about", "after", "again", "also", "an", "and", "are", "as", "at", "because",
        "been", "before", "being", "by", "could", "for", "from", "has", "have", "in",
        "into", "is", "it", "issue", "issues", "near", "of", "on", "our", "problem",
        "problems", "the", "their", "there", "this", "through", "to", "unable", "was",
        "were", "with", "would", "your"
    };

    private static readonly Regex TokenPattern = new("[a-z0-9]+", RegexOptions.CultureInvariant);
    private readonly Model? _model;

    private ComplaintCategoryModelService(Model? model)
    {
        _model = model;
    }

    public ComplaintCategoryModelService(ILogger<ComplaintCategoryModelService> logger)
        : this(TryLoad(
            Path.Combine(AppContext.BaseDirectory, "ml", "category_model.json"),
            logger))
    {
    }

    public static ComplaintCategoryModelService LoadFromPath(
        string path,
        ILogger<ComplaintCategoryModelService> logger) =>
        new(TryLoad(path, logger));

    private static Model? TryLoad(string path, ILogger<ComplaintCategoryModelService> logger)
    {
        try
        {
            var model = Model.Load(path);
            logger.LogInformation("Loaded complaint category model {ModelVersion}.", model.Version);
            return model;
        }
        catch (Exception exception) when (exception is IOException or JsonException or InvalidDataException)
        {
            logger.LogWarning(
                "Complaint category model is unavailable; keyword suggestions will be used. {Reason}",
                exception.Message);
            return null;
        }
    }

    public CategoryModelPrediction? Predict(string title, string body)
    {
        if (_model is null) return null;

        var normalized = $"{title} {body}"
            .Replace("wi-fi", "wifi", StringComparison.OrdinalIgnoreCase)
            .ToLowerInvariant();
        var tokens = TokenPattern.Matches(normalized)
            .Select(match => match.Value)
            .Where(token => token.Length >= 3 && !StopWords.Contains(token))
            .ToArray();
        if (tokens.Length == 0) return null;

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var token in tokens)
            counts[token] = counts.GetValueOrDefault(token) + 1;
        for (var index = 0; index + 1 < tokens.Length; index++)
        {
            var bigram = $"{tokens[index]} {tokens[index + 1]}";
            counts[bigram] = counts.GetValueOrDefault(bigram) + 1;
        }

        var values = new Dictionary<int, double>();
        foreach (var (term, count) in counts)
        {
            if (!_model.TermIndexes.TryGetValue(term, out var termIndex)) continue;
            var termFrequency = _model.SublinearTf ? 1.0 + Math.Log(count) : count;
            values[termIndex] = termFrequency * _model.Idf[termIndex];
        }
        var norm = Math.Sqrt(values.Values.Sum(value => value * value));
        if (norm <= 0) return null;

        foreach (var termIndex in values.Keys.ToArray())
            values[termIndex] /= norm;

        var scores = new double[_model.Classes.Length];
        var contributions = new List<(string Term, double Score)>[_model.Classes.Length];
        for (var classIndex = 0; classIndex < _model.Classes.Length; classIndex++)
        {
            var score = _model.Intercept[classIndex];
            var classContributions = new List<(string Term, double Score)>();
            foreach (var (termIndex, value) in values)
            {
                var contribution = _model.Coefficients[classIndex][termIndex] * value;
                score += contribution;
                if (contribution > 0)
                    classContributions.Add((_model.Vocabulary[termIndex], contribution));
            }
            scores[classIndex] = score;
            contributions[classIndex] = classContributions;
        }

        var max = scores.Max();
        var expScores = scores.Select(score => Math.Exp(score - max)).ToArray();
        var probabilityTotal = expScores.Sum();
        var bestIndex = Array.IndexOf(scores, max);
        var confidence = expScores[bestIndex] / probabilityTotal;
        var evidence = contributions[bestIndex]
            .OrderByDescending(item => item.Score)
            .ThenBy(item => item.Term, StringComparer.Ordinal)
            .Take(5)
            .Select(item => item.Term)
            .ToArray();

        return new CategoryModelPrediction(
            _model.Classes[bestIndex],
            Math.Round(confidence, 4),
            _model.ConfidenceThreshold,
            _model.Version,
            evidence,
            confidence < _model.ConfidenceThreshold);
    }

    private sealed record Model(
        string Version,
        string[] Classes,
        string[] Vocabulary,
        Dictionary<string, int> TermIndexes,
        double[] Idf,
        double[][] Coefficients,
        double[] Intercept,
        bool SublinearTf,
        double ConfidenceThreshold)
    {
        public static Model Load(string path)
        {
            if (!File.Exists(path)) throw new FileNotFoundException("Model artifact not found.", path);
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            if (root.GetProperty("schemaVersion").GetInt32() != 1 ||
                !root.GetProperty("isSyntheticTrainingData").GetBoolean())
                throw new InvalidDataException("Unsupported or unverified model artifact.");

            var classes = root.GetProperty("classes").EnumerateArray()
                .Select(item => item.GetString() ?? "").ToArray();
            var vocabulary = root.GetProperty("vocabulary").EnumerateArray()
                .Select(item => item.GetString() ?? "").ToArray();
            var idf = root.GetProperty("idf").EnumerateArray()
                .Select(item => item.GetDouble()).ToArray();
            var coefficients = root.GetProperty("coef").EnumerateArray()
                .Select(row => row.EnumerateArray().Select(item => item.GetDouble()).ToArray())
                .ToArray();
            var intercept = root.GetProperty("intercept").EnumerateArray()
                .Select(item => item.GetDouble()).ToArray();

            if (classes.Length == 0 || vocabulary.Length == 0 || idf.Length != vocabulary.Length ||
                coefficients.Length != classes.Length || intercept.Length != classes.Length ||
                coefficients.Any(row => row.Length != vocabulary.Length))
                throw new InvalidDataException("Model artifact dimensions are inconsistent.");

            var modelVersion = root.GetProperty("modelVersion").GetString();
            var threshold = root.GetProperty("confidenceThreshold").GetDouble();
            if (string.IsNullOrWhiteSpace(modelVersion))
                throw new InvalidDataException("Model artifact is missing modelVersion.");
            if (!double.IsFinite(threshold) || threshold is < 0 or > 1)
                throw new InvalidDataException("Model confidenceThreshold must be within [0, 1].");
            if (idf.Any(v => !double.IsFinite(v)) ||
                intercept.Any(v => !double.IsFinite(v)) ||
                coefficients.Any(row => row.Any(v => !double.IsFinite(v))))
                throw new InvalidDataException("Model artifact contains non-finite weights.");

            return new Model(
                modelVersion,
                classes,
                vocabulary,
                vocabulary.Select((term, index) => (term, index))
                    .ToDictionary(pair => pair.term, pair => pair.index, StringComparer.Ordinal),
                idf,
                coefficients,
                intercept,
                root.GetProperty("sublinearTf").GetBoolean(),
                threshold);
        }
    }
}
