using System.Text;
using MeowChan.PluginSdk;

namespace MeowChan.PluginSdk.Tests;

public sealed class BooruAccountDescriptorTests
{
    private static readonly SourceDescription Source = new("booru", "Booru", new("https://booru.test/"),
        SourceCapabilities.PostSearch, [], [new("booru.test", HttpHostPurpose.Metadata)], new("1", []))
    {
        BooruProfile = new([
            new(BooruEndpointKind.Search, "/api.json", [
                new("tags", BooruParameterKind.TagQuery), new("limit", BooruParameterKind.Limit)]),
            new(BooruEndpointKind.Post, "/posts/{post}.json", [])
        ], new(3, ["g"]), [BooruTagCategory.General], [BooruRating.General], 5, 10)
    };

    [Fact]
    public void AccountMetadataIsAdditiveAndGatedToSdk120()
    {
        var current = TestContracts.Plugin() with { Sources = [Source] };
        var legacy = current with { SdkVersion = "1.1.0" };
        Assert.Empty(SdkValidation.ValidateDescription(legacy));
        Assert.DoesNotContain("\"account\"", Encoding.UTF8.GetString(SdkJson.Serialize(legacy)), StringComparison.Ordinal);
        var account = new BooruAccountDescriptor(BooruAccountAccess.Required, BooruAccountScheme.Query,
            [new("key", BooruAccountFieldKind.ApiKey, "API key", true, "api_key",
                new Dictionary<string, string> { ["de"] = "API-Schlüssel" }),
             new("uid", BooruAccountFieldKind.UserId, "User ID", true, "user_id")],
            BooruAccountOperations.Search | BooruAccountOperations.ReadPost, new("https://booru.test/help"));
        SourceDescription configured = Source with { Account = account };
        var description = current with { Sources = [configured] };
        Assert.Empty(SdkValidation.ValidateDescription(description));
        PluginDescription roundtrip = SdkJson.Deserialize<PluginDescription>(SdkJson.Serialize(description))!;
        Assert.Equal("API-Schlüssel", roundtrip.Sources[0].Account!.Fields[0].Translations!["de"]);
        Assert.Contains(SdkValidation.ValidateDescription(legacy with { Sources = [configured] }),
            issue => issue.Code == "incompatible_sdk" && issue.Path.EndsWith(".account", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("tags", "https://booru.test/help", "invalid_parameter")]
    [InlineData("key#fragment", "https://booru.test/help", "invalid_parameter")]
    [InlineData("api_key", "http://booru.test/help", "invalid_uri")]
    [InlineData("api_key", "https://login:secret@booru.test/help", "invalid_uri")]
    public void QueryFieldsCannotShadowEndpointParametersAndHelpRequiresSafeHttps(string query, string help, string expected)
    {
        SourceDescription configured = Source with
        {
            Account = new(BooruAccountAccess.Optional, BooruAccountScheme.Query,
                [new("key", BooruAccountFieldKind.ApiKey, "API key", true, query)],
                BooruAccountOperations.Search, new(help))
        };
        Assert.Contains(SdkValidation.ValidateDescription(TestContracts.Plugin() with { Sources = [configured] }),
            issue => issue.Code == expected);
    }
}
