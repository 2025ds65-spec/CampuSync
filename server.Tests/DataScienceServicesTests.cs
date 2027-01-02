using CampusSync.Api.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CampusSync.Api.Tests;

public sealed class DataScienceServicesTests
{
    private static string ModelArtifactPath =>
        Path.Combine(AppContext.BaseDirectory, "ml", "category_model.json");

    [Fact]
    public void CategoryModel_LoadsVerifiedArtifactAndPredicts()
    {
        var service = ComplaintCategoryModelService.LoadFromPath(
            ModelArtifactPath,
            NullLogger<ComplaintCategoryModelService>.Instance);

        var prediction = service.Predict(
            "Eduroam keeps disconnecting in lab",
            "Laptops lose wireless authentication on the third floor.");

        Assert.NotNull(prediction);
        Assert.Equal("tfidf-logreg-v1", prediction.ModelVersion);
        Assert.Equal("IT & Wi-Fi", prediction.Category);
        Assert.InRange(prediction.Confidence, 0.0, 1.0);
        Assert.NotEmpty(prediction.Evidence);
    }

    [Fact]
    public void CategoryModel_ReturnsNullForMissingOrInvalidArtifacts()
    {
        var missing = ComplaintCategoryModelService.LoadFromPath(
            Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.json"),
            NullLogger<ComplaintCategoryModelService>.Instance);
        Assert.Null(missing.Predict("Eduroam outage", "Cannot connect to campus Wi-Fi today."));

        var tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(tempFile, """
                {
                  "schemaVersion": 1,
                  "isSyntheticTrainingData": false,
                  "modelVersion": "unsafe-v1",
                  "classes": ["Other"],
                  "vocabulary": ["wifi"],
                  "idf": [1.0],
                  "coef": [[0.5]],
                  "intercept": [0.0],
                  "sublinearTf": true,
                  "confidenceThreshold": 0.2
                }
                """);
            var rejected = ComplaintCategoryModelService.LoadFromPath(
                tempFile,
                NullLogger<ComplaintCategoryModelService>.Instance);
            Assert.Null(rejected.Predict("Wifi down", "Network disconnected in hostel."));
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void RecommendationService_UsesModelAboveThresholdAndFallsBackBelowThreshold()
    {
        var confident = new CategoryModelPrediction(
            "Library", 0.42, 0.11, "tfidf-logreg-v1", ["reading", "library"], false);
        var usedModel = ComplaintRecommendationService.Recommend(
            "Noise on quiet floor", "Loud calls inside reading zone.", confident);
        Assert.Equal("Library", usedModel.Category);
        Assert.Equal("tfidf-logistic-regression", usedModel.CategorySource);
        Assert.Equal("tfidf-logreg-v1", usedModel.CategoryModelVersion);
        Assert.Equal(["reading", "library"], usedModel.CategoryEvidence);

        var uncertain = new CategoryModelPrediction(
            "Other", 0.09, 0.11, "tfidf-logreg-v1", ["wifi"], true);
        var fallback = ComplaintRecommendationService.Recommend(
            "Eduroam outage", "Wi-Fi connectivity failed in lab.", uncertain);
        Assert.Equal("IT & Wi-Fi", fallback.Category);
        Assert.Equal("keyword-fallback", fallback.CategorySource);
        Assert.Null(fallback.CategoryModelVersion);
        Assert.Empty(fallback.CategoryEvidence);
        Assert.Contains("uncertain", fallback.CategoryReason, StringComparison.OrdinalIgnoreCase);

        var noModel = ComplaintRecommendationService.Recommend(
            "Bus delayed", "Morning shuttle on route 4 arrived late.", null);
        Assert.Equal("Transport & Parking", noModel.Category);
        Assert.Equal("keyword-fallback", noModel.CategorySource);
    }

    [Fact]
    public void DuplicateCandidateService_RanksMatchesAndHandlesEdgeCases()
    {
        var id1 = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var id2 = Guid.Parse("00000000-0000-0000-0000-000000000002");
        var id3 = Guid.Parse("00000000-0000-0000-0000-000000000003");
        var corpus = new[]
        {
            (id1, "Eduroam keeps disconnecting in CS third floor", "IT & Wi-Fi", "posted",
                "Students lose eduroam wireless authentication every few minutes."),
            (id2, "Stale bread sandwiches at north canteen", "Food & Dining", "posted",
                "Breakfast sandwiches sold at the north kiosk tasted dry."),
            (id3, "to be", "Other", "posted", "at in on")
        };

        var ranked = DuplicateCandidateService.Rank(
            "Eduroam wireless keeps dropping third floor lab",
            corpus,
            topK: 3,
            minimumScore: 0.14);

        Assert.Single(ranked);
        Assert.Equal(id1, ranked[0].Id);
        Assert.True(ranked[0].Similarity >= 0.14);
        Assert.NotEmpty(ranked[0].MatchedTerms);

        Assert.Empty(DuplicateCandidateService.Rank("   ", corpus));
        Assert.Empty(DuplicateCandidateService.Rank("eduroam wifi", corpus, topK: 0));
    }
}
