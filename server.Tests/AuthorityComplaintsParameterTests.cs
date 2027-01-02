using CampusSync.Api;
using Npgsql;
using NpgsqlTypes;
using Xunit;

namespace CampusSync.Api.Tests;

public sealed class AuthorityComplaintsParameterTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void BindAuthorityComplaintsParameters_TypesNullStatusAsText(string? status)
    {
        using var command = new NpgsqlCommand();
        var authorityId = Guid.Parse("11111111-1111-1111-1111-111111111111");

        PostEndpoints.BindAuthorityComplaintsParameters(command, authorityId, "admin", "assigned", status);

        var statusParam = command.Parameters["status"];
        Assert.Equal(NpgsqlDbType.Text, statusParam.NpgsqlDbType);
        Assert.Equal(DBNull.Value, statusParam.Value);
        Assert.Equal("admin", command.Parameters["role"].Value);
        Assert.Equal(authorityId, command.Parameters["authority"].Value);
        Assert.Equal("assigned", command.Parameters["queue"].Value);
    }

    [Fact]
    public void BindAuthorityComplaintsParameters_NormalizesNonEmptyStatusAsText()
    {
        using var command = new NpgsqlCommand();
        var authorityId = Guid.Parse("22222222-2222-2222-2222-222222222222");

        PostEndpoints.BindAuthorityComplaintsParameters(command, authorityId, "authority", "oversight", "  Resolved  ");

        var statusParam = command.Parameters["status"];
        Assert.Equal(NpgsqlDbType.Text, statusParam.NpgsqlDbType);
        Assert.Equal("resolved", statusParam.Value);
    }
}
