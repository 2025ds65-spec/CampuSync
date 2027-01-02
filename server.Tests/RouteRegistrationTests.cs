using CampusSync.Api;
using CampusSync.Api.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace CampusSync.Api.Tests;

public sealed class RouteRegistrationTests
{
    [Fact]
    public void MappedApiEndpoints_HaveNoDuplicateMethodAndPattern()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddSingleton(NpgsqlDataSource.Create("Host=127.0.0.1;Database=unused;Username=unused;Password=unused"));
        builder.Services.AddSingleton(new EmailQueue(enabled: false));
        builder.Services.AddSingleton<ComplaintCategoryModelService>();
        builder.Services.AddSingleton<PythonEmailSender>();
        var app = builder.Build();

        app.MapAuthEndpoints();
        app.MapPostEndpoints();
        app.MapMediaUploadEndpoints();
        app.MapEventEndpoints();
        app.MapSocietyEndpoints();
        app.MapComplaintGuidanceEndpoints();
        app.MapCommentModerationEndpoints();
        app.MapAdminEndpoints();
        app.MapMetadataEndpoints();
        app.MapAuthorityAdminEndpoints();

        var routeEndpoints = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(dataSource => dataSource.Endpoints)
            .OfType<RouteEndpoint>()
            .ToArray();

        Assert.NotEmpty(routeEndpoints);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var duplicates = new List<string>();
        foreach (var endpoint in routeEndpoints)
        {
            var pattern = endpoint.RoutePattern.RawText ?? "";
            var methods = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods
                ?? ["ANY"];
            foreach (var method in methods)
            {
                var key = $"{method} {pattern}";
                if (!seen.Add(key))
                    duplicates.Add(key);
            }
        }

        Assert.True(
            duplicates.Count == 0,
            $"Duplicate API routes registered: {string.Join(", ", duplicates)}");

        var complaintCategoryGetEndpoints = routeEndpoints
            .Where(endpoint =>
                string.Equals(
                    endpoint.RoutePattern.RawText,
                    "/api/v1/complaint-categories",
                    StringComparison.OrdinalIgnoreCase) &&
                (endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods
                    .Contains("GET", StringComparer.OrdinalIgnoreCase) ?? false))
            .ToArray();

        Assert.Single(complaintCategoryGetEndpoints);
    }
}
