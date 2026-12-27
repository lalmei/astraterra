using System.Text.Json;
using Xunit;

namespace AstraTerra.Tests.Data;

public sealed class SextantAssetTests
{
    [Fact]
    public void Item_Uses_Its_Own_Model_And_Declares_Every_Texture_The_Model_Names()
    {
        using var item = JsonDocument.Parse(File.ReadAllText("assets/astraterra/itemtypes/sextant.json"));
        var root = item.RootElement;
        Assert.Equal("item/sextant", root.GetProperty("shape").GetProperty("base").GetString());

        using var shape = JsonDocument.Parse(File.ReadAllText("assets/astraterra/shapes/item/sextant.json"));
        var parts = shape.RootElement.GetProperty("elements").EnumerateArray().ToList();
        foreach (var face in parts.SelectMany(part => part.GetProperty("faces").EnumerateObject()))
        {
            var reference = face.Value.GetProperty("texture").GetString()!;
            Assert.True(root.GetProperty("textures").TryGetProperty(reference[1..], out _), reference);
        }
    }

    [Theory]
    [InlineData("index-mirror")]
    [InlineData("horizon-silvered")]
    [InlineData("horizon-clear")]
    [InlineData("shade-red-glass")]
    [InlineData("shade-green-glass")]
    [InlineData("shade-smoke-glass")]
    [InlineData("objective-0")]
    [InlineData("eyepiece-0")]
    public void Model_Carries_Every_Glass_The_View_Uses(string part)
    {
        using var shape = JsonDocument.Parse(File.ReadAllText("assets/astraterra/shapes/item/sextant.json"));

        Assert.Contains(
            shape.RootElement.GetProperty("elements").EnumerateArray(),
            element => element.GetProperty("name").GetString() == part);
    }
}
