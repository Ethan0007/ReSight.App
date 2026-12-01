using System.Text.Json;
using OrdersApi;
using Xunit;

namespace Orders.Unit;

public class PreviewTests
{
    [Theory]
    [InlineData("US", "sample-password")]
    [InlineData("Northern Europe", null)]
    public void PreviewContainsOnlyTheRequestedRegion(string region, string? password)
    {
        var preview = new PreviewInput(region, password).ToPreview();
        var json = JsonSerializer.SerializeToElement(preview, JsonSerializerOptions.Web);
        var property = Assert.Single(json.EnumerateObject());
        Assert.Equal("region", property.Name);
        Assert.Equal(region, property.Value.GetString());
    }
}
