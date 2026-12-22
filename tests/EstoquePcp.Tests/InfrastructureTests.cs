using EstoquePcp.Api.Domain;
using EstoquePcp.Api.Infrastructure;
using Microsoft.Extensions.Primitives;

namespace EstoquePcp.Tests;

public class InfrastructureTests
{
    private static readonly Dictionary<string, string> Columns = new(StringComparer.OrdinalIgnoreCase)
    {
        ["name"] = "name",
        ["unitCost"] = "unit_cost"
    };

    [Theory]
    [InlineData(null, "name ASC, id ASC")]
    [InlineData("", "name ASC, id ASC")]
    [InlineData("-name", "name DESC, id DESC")]
    [InlineData("unitcost", "unit_cost ASC, id ASC")]
    [InlineData(" -unitCost ", "unit_cost DESC, id DESC")]
    public void Sort_spec_maps_allowed_fields_to_columns(string? sort, string expected)
    {
        Assert.Equal(expected, SortSpec.ToOrderBy(sort, "name", Columns, "id"));
    }

    [Theory]
    [InlineData("name; DROP TABLE products")]
    [InlineData("quantity")]
    [InlineData("--name")]
    public void Sort_spec_rejects_anything_outside_the_whitelist(string sort)
    {
        var error = Assert.Throws<RequestValidationException>(() => SortSpec.ToOrderBy(sort, "name", Columns, "id"));
        Assert.Contains("sort", error.Errors.Keys);
    }

    [Theory]
    [InlineData("\"3\"", 3)]
    [InlineData("W/\"7\"", 7)]
    [InlineData("12", 12)]
    public void If_match_header_is_parsed_into_a_version(string header, int expected)
    {
        Assert.Equal(expected, ETags.ParseVersion(new StringValues(header)));
    }

    [Fact]
    public void Missing_if_match_means_no_concurrency_check_and_garbage_is_rejected()
    {
        Assert.Null(ETags.ParseVersion(StringValues.Empty));
        Assert.Throws<RequestValidationException>(() => ETags.ParseVersion(new StringValues("\"v1\"")));
        Assert.Throws<RequestValidationException>(() => ETags.ParseVersion(new StringValues("\"0\"")));
    }

    [Theory]
    [InlineData("\"4\"", true)]
    [InlineData("\"3\", \"4\"", true)]
    [InlineData("W/\"4\"", true)]
    [InlineData("*", true)]
    [InlineData("\"5\"", false)]
    [InlineData("", false)]
    public void If_none_match_compares_against_the_current_etag(string header, bool expected)
    {
        Assert.Equal(expected, ETags.Matches(new StringValues(header), ETags.For(4)));
    }

    [Theory]
    [InlineData("order-sync-42", "order-sync-42")]
    [InlineData("  abc.DEF_123  ", "abc.DEF_123")]
    [InlineData("", null)]
    [InlineData("has space", null)]
    [InlineData("line\nbreak", null)]
    [InlineData("<script>", null)]
    public void Correlation_id_only_accepts_safe_values(string header, string? expected)
    {
        Assert.Equal(expected, CorrelationIdMiddleware.Sanitize(new StringValues(header)));
    }

    [Fact]
    public void Correlation_id_longer_than_64_characters_is_rejected()
    {
        Assert.Null(CorrelationIdMiddleware.Sanitize(new StringValues(new string('a', 65))));
        Assert.NotNull(CorrelationIdMiddleware.Sanitize(new StringValues(new string('a', 64))));
    }
}
