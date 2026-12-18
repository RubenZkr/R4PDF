using R4PDF.Parsing;

namespace R4PDF.Tests;

public class DataBinderTests
{
    [Fact]
    public void Bind_SimplePlaceholders_ResolvesValues()
    {
        var template = """{"text": "${name}", "value": "${age}"}""";
        var data = """{"name": "John", "age": 30}""";

        var result = DataBinder.Bind(template, data);

        Assert.Contains("John", result);
        Assert.Contains("30", result);
    }

    [Fact]
    public void Bind_NestedPaths_ResolvesValues()
    {
        var template = """{"text": "${person.name}", "city": "${person.address.city}"}""";
        var data = """{"person": {"name": "Jane", "address": {"city": "NYC"}}}""";

        var result = DataBinder.Bind(template, data);

        Assert.Contains("Jane", result);
        Assert.Contains("NYC", result);
    }

    [Fact]
    public void Bind_MissingKey_LeavesPlaceholderAsIs()
    {
        var template = """{"text": "${missing}"}""";
        var data = """{"name": "John"}""";

        var result = DataBinder.Bind(template, data);

        Assert.Contains("${missing}", result);
    }

    [Fact]
    public void Bind_NullData_ReturnsTemplateUnchanged()
    {
        var template = """{"text": "${name}"}""";
        var result = DataBinder.Bind(template, null);

        Assert.Equal(template, result);
    }

    [Fact]
    public void Bind_BooleanValue_ResolvesCorrectly()
    {
        var template = """{"active": "${isActive}"}""";
        var data = """{"isActive": true}""";

        var result = DataBinder.Bind(template, data);

        Assert.Contains("true", result);
    }

    [Theory]
    [InlineData("Bakkerij \"De Korenaar\"", "Bakkerij \"De Korenaar\"")]
    [InlineData("C:\\Dossiers\\2026", "C:\\Dossiers\\2026")]
    [InlineData("Regel 1\nRegel 2", "Regel 1\nRegel 2")]
    [InlineData("Café € 12,50 <b>", "Café € 12,50 <b>")]
    public void Bind_TextWithQuotesBackslashesOrNewlines_StaysValidJsonAndKeepsTheText(string dataValue, string expected)
    {
        var template = """{"pages": [{"body": {"elements": [{"type": "text", "text": "Klant: ${customer.name}"}]}}]}""";
        var data = System.Text.Json.JsonSerializer.Serialize(new { customer = new { name = dataValue } });

        var parsed = TemplateParser.Parse(DataBinder.Bind(template, data));

        var text = Assert.IsType<R4PDF.Models.Elements.TextElement>(Assert.Single(parsed.Pages[0].Body.Elements));
        Assert.Equal("Klant: " + expected, text.Text);
    }

    [Fact]
    public void Bind_DataCannotAddElementsToTheTemplate()
    {
        var template = """{"pages": [{"body": {"elements": [{"type": "text", "text": "${name}"}]}}]}""";
        var injection = "\"}, {\"type\": \"text\", \"text\": \"extra";
        var data = System.Text.Json.JsonSerializer.Serialize(new { name = injection });

        var parsed = TemplateParser.Parse(DataBinder.Bind(template, data));

        var text = Assert.IsType<R4PDF.Models.Elements.TextElement>(Assert.Single(parsed.Pages[0].Body.Elements));
        Assert.Equal(injection, text.Text);
    }

    [Fact]
    public void Bind_NumberOutsideAString_StaysANumber()
    {
        var template = """{"size": ${size}, "label": "${label}"}""";
        var data = """{"size": 12.5, "label": "A"}""";

        Assert.Equal("""{"size": 12.5, "label": "A"}""", DataBinder.Bind(template, data));
    }
}
