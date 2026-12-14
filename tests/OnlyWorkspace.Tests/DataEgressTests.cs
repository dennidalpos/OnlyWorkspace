using System.Text.Json;
using OnlyWorkspace.Core.Models;
using OnlyWorkspace.Core.Privacy;
using OnlyWorkspace.Core.Validation;

namespace OnlyWorkspace.Tests;

public sealed class DataEgressTests
{
    private static LlmProfileConfig Cloud(string id, string url) => new()
    {
        Id = id,
        DisplayName = id,
        Type = "qwen",
        BaseUrl = url,
        Model = "m",
        External = true,
        SecretRef = $"profile_{id}_token"
    };

    private static LlmProfileConfig Ollama(bool web) => new()
    {
        Id = "local",
        DisplayName = "local",
        Type = "ollama",
        BaseUrl = "http://127.0.0.1:11434",
        Model = "m",
        WebSearchEnabled = web
    };

    private static DataEgressConsent Accept(WorkspaceConfig config, DateTime? nowUtc = null) =>
        DataEgress.Accept(config, @"PC\admin", "PC", nowUtc ?? DateTime.UtcNow, TestEgress.ResolveSecret, TestEgress.ConfirmedRegions(config));

    private static WorkspaceConfig Config(params LlmProfileConfig[] profiles) => new() { DefaultProfile = profiles[0].Id, Profiles = profiles.ToList() };

    [Fact]
    public void LocalProfiles_NeedNoNotice_EvenWithWebSearchEnabled_BecauseNoMaskedSearchExists()
    {
        var config = Config(Ollama(web: false));
        Assert.Empty(DataEgress.Hosts(config));
        Assert.True(DataEgress.AllowsModel(config, config.Profiles[0], TestEgress.ResolveSecret));
        Assert.True(DataEgress.AllowsWeb(config, config.Profiles[0], TestEgress.ResolveSecret));

        config.Profiles[0].WebSearchEnabled = true;
        // The only search that leaves the PC is the masked one at Esteso: ollama.com is never contacted.
        Assert.Empty(DataEgress.Hosts(config));
        Assert.True(DataEgress.AllowsModel(config, config.Profiles[0], TestEgress.ResolveSecret));
        Assert.True(DataEgress.AllowsWeb(config, config.Profiles[0], TestEgress.ResolveSecret));
    }

    [Fact]
    public void Acceptance_CoversTheServersOfThatMoment_AndANewServerIsBlocked()
    {
        var qwen = Cloud("qwen", "https://dashscope-intl.aliyuncs.com/compatible-mode/v1");
        var config = Config(qwen);
        Assert.False(DataEgress.AllowsModel(config, qwen, TestEgress.ResolveSecret));
        Assert.Equal(new[] { "dashscope-intl.aliyuncs.com" }, DataEgress.Missing(config, TestEgress.ResolveSecret));

        var consent = Accept(config, new DateTime(2026, 10, 20, 9, 0, 0, DateTimeKind.Utc));
        Assert.Equal(DataEgressNotice.Version, consent.NoticeVersion);
        Assert.True(DataEgress.AllowsModel(config, qwen, TestEgress.ResolveSecret));
        Assert.Empty(DataEgress.Missing(config, TestEgress.ResolveSecret));

        var other = Cloud("other", "https://api.other.example/v1");
        config.Profiles.Add(other);
        Assert.False(DataEgress.AllowsModel(config, other, TestEgress.ResolveSecret));
        Assert.True(DataEgress.AllowsModel(config, qwen, TestEgress.ResolveSecret));
        Assert.Equal(new[] { "api.other.example" }, DataEgress.Missing(config, TestEgress.ResolveSecret));
    }

    [Fact]
    public void ChangedNotice_AndRevocation_BlockAgain_AndHistoryKeepsBoth()
    {
        var qwen = Cloud("qwen", "https://cloud.example/v1");
        var config = Config(qwen);
        Accept(config);
        config.DataEgress.Consent!.NoticeHash = "older text";
        Assert.False(DataEgress.AllowsModel(config, qwen, TestEgress.ResolveSecret));

        Accept(config);
        DataEgress.Revoke(config, "u", "pc", DateTime.UtcNow);
        Assert.Null(config.DataEgress.Consent);
        Assert.False(DataEgress.AllowsModel(config, qwen, TestEgress.ResolveSecret));
        Assert.Equal(new[] { DataEgressEvent.Accepted, DataEgressEvent.Accepted, DataEgressEvent.Accepted, DataEgressEvent.Revoked }, config.DataEgress.History.Select(e => e.Action));
        Assert.Equal("Autorizzazione tecnica", config.DataEgress.History.Last().Responsible);
    }

    [Theory]
    [InlineData("", "PC")]
    [InlineData("utente", "")]
    public void MissingAutomaticIdentityIsRefused(string user, string machine)
    {
        Assert.Throws<ArgumentException>(() => DataEgress.Accept(Config(Cloud("c", "https://cloud.example")), user, machine,
            DateTime.UtcNow, TestEgress.ResolveSecret));
    }

    [Fact]
    public void Consent_SurvivesConfigJson_AndAnIncompleteOneFailsValidation()
    {
        var config = Config(Cloud("qwen", "https://cloud.example/v1"));
        Accept(config);
        var read = JsonSerializer.Deserialize<WorkspaceConfig>(JsonSerializer.Serialize(config, ConfigJson.Write), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        Assert.True(DataEgress.AllowsModel(read, read.Profiles[0], TestEgress.ResolveSecret));
        Assert.Single(read.DataEgress.History);
        Assert.True(ConfigurationValidator.Validate(read).IsValid);

        read.DataEgress.Consent!.WindowsUser = "";
        Assert.Contains(ConfigurationValidator.Validate(read).Errors, e => e.Contains("uscita dei dati"));
    }

    [Theory]
    [InlineData("hosts")]
    [InlineData("providers")]
    public void HandEditedNullLists_FailClosedWithoutThrowing(string list)
    {
        var config = Config(Cloud("qwen", "https://cloud.example/v1"));
        Accept(config);
        var json = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(config, ConfigJson.Write))!;
        var consent = json.AsObject().First(p => p.Key.Equals("dataEgress", StringComparison.OrdinalIgnoreCase)).Value!
            .AsObject().First(p => p.Key.Equals("consent", StringComparison.OrdinalIgnoreCase)).Value!.AsObject();
        consent[consent.First(p => p.Key.Equals(list, StringComparison.OrdinalIgnoreCase)).Key] = null;
        var read = JsonSerializer.Deserialize<WorkspaceConfig>(json.ToJsonString(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        Assert.True(list == "hosts" ? read.DataEgress.Consent!.Hosts == null : read.DataEgress.Consent!.Providers == null);

        var result = ConfigurationValidator.Validate(read, TestEgress.ResolveSecret);
        Assert.Contains(result.Errors, e => e.Contains("uscita dei dati"));
        Assert.False(DataEgress.Covers(read, "cloud.example", ExposureLevel.Minimal));
        Assert.False(DataEgress.AllowsModel(read, read.Profiles[0], TestEgress.ResolveSecret));
    }

    [Fact]
    public void NoticeHash_IsStableAcrossLineEndings()
    {
        Assert.Equal(64, DataEgressNotice.Hash.Length);
        Assert.Equal(DataEgressNotice.Hash, DataEgressNotice.HashOf(DataEgressNotice.Text.Replace("\r\n", "\n")));
    }

    [Fact]
    public void EnglishNotice_IsTheSameVersionWithItsOwnHash()
    {
        Assert.Equal(DataEgressNotice.ItalianText, DataEgressNotice.Text);
        Assert.Equal(DataEgressNotice.ItalianHash, DataEgressNotice.Hash);
        Assert.Equal(DataEgressNotice.ItalianText.Split(new[] { "\r\n\r\n" }, StringSplitOptions.None).Length,
            DataEgressNotice.EnglishText.Split(new[] { "\r\n\r\n" }, StringSplitOptions.None).Length);
        Assert.Equal(DataEgressNotice.EnglishHash, DataEgressNotice.HashOf(DataEgressNotice.EnglishText));
        Assert.NotEqual(DataEgressNotice.ItalianHash, DataEgressNotice.EnglishHash);
        Assert.Contains("not 100% protection", DataEgressNotice.EnglishText);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Acceptance_OfEitherLanguageIsCurrent(bool english)
    {
        var consent = Accept(Config(Cloud("qwen", "https://cloud.example/v1")));
        consent.NoticeHash = english ? DataEgressNotice.EnglishHash : DataEgressNotice.ItalianHash;
        consent.NoticeText = english ? DataEgressNotice.EnglishText : DataEgressNotice.ItalianText;
        Assert.True(DataEgress.Current(consent));
        consent.NoticeHash = DataEgressNotice.HashOf("another text");
        Assert.False(DataEgress.Current(consent));
        consent.NoticeHash = DataEgressNotice.EnglishHash;
        consent.NoticeVersion = DataEgressNotice.Version - 1;
        Assert.False(DataEgress.Current(consent));
    }

    [Fact]
    public void NewAuthorizationUsesAutomaticDestinationWithoutCompanyDeclarations()
    {
        var config = Config(Cloud("qwen", "https://cloud.example/v1"));
        var consent = Accept(config);
        Assert.Equal(DataEgressNotice.Text, consent.NoticeText);
        Assert.Empty(consent.Company); Assert.Empty(consent.LegalBasis);
        var provider = Assert.Single(consent.Providers);
        Assert.Equal("cloud.example", provider.Host);
        Assert.False(provider.ProcessingAgreement); Assert.False(provider.NoTraining);
        Assert.Equal(DataEgressNotice.Hash, config.DataEgress.History[0].NoticeHash);
    }

    [Fact]
    public void Coverage_FollowsTheLevel_AndSoloLocaleNeverSends()
    {
        var qwen = Cloud("qwen", "https://cloud.example/v1");
        var config = Config(qwen);
        Assert.Equal(ExposureLevel.Minimal, qwen.Exposure);
        Accept(config);
        Assert.True(DataEgress.AllowsModel(config, qwen, TestEgress.ResolveSecret));

        qwen.Exposure = ExposureLevel.Standard;
        Assert.False(DataEgress.AllowsModel(config, qwen, TestEgress.ResolveSecret));
        Assert.Equal(new[] { "cloud.example" }, DataEgress.Missing(config, TestEgress.ResolveSecret));
        var providers = TestEgress.Providers(config);
        Assert.Equal(ExposureLevel.Standard, providers[0].Level);
        Accept(config);
        Assert.True(DataEgress.AllowsModel(config, qwen, TestEgress.ResolveSecret));

        qwen.Exposure = ExposureLevel.LocalOnly;
        Assert.False(DataEgress.AllowsModel(config, qwen, TestEgress.ResolveSecret));
        Assert.Empty(DataEgress.Hosts(config));
        Assert.Equal(DataEgress.LocalOnlyMessage, DataEgress.BlockedMessageFor(qwen));
    }

    [Fact]
    public void Levels_LimitAttachmentsWebAndCloudCards()
    {
        var qwen = Cloud("qwen", "https://cloud.example/v1");
        qwen.AllowAttachmentUpload = true;
        qwen.WebSearchEnabled = true;
        qwen.WebSearchActions = new() { WebSearchAction.Chat, WebSearchAction.Security };

        qwen.Exposure = ExposureLevel.Minimal;
        Assert.False(qwen.SendsAttachmentText);
        Assert.False(WebSearchAction.Uses(qwen, WebSearchAction.Security));
        Assert.Empty(DataEgress.WebHosts(qwen));
        Assert.True(ExposurePolicy.Of(qwen).Pseudonymize);

        qwen.Exposure = ExposureLevel.Standard;
        Assert.False(qwen.SendsAttachmentText);
        Assert.False(WebSearchAction.Uses(qwen, WebSearchAction.Security));
        Assert.False(WebSearchAction.Uses(qwen, WebSearchAction.Chat));
        Assert.Empty(DataEgress.WebHosts(qwen));
        Assert.Equal(EvidenceMode.Original, ExposurePolicy.Of(qwen).Evidence);
        Assert.True(ExposurePolicy.Of(qwen).MaskedText);
        qwen.Exposure = ExposureLevel.Minimal;
        Assert.Equal(EvidenceMode.FactsOnly, ExposurePolicy.Of(qwen).Evidence);
        Assert.True(ExposurePolicy.SendsFactsOnly(qwen));

        qwen.Exposure = (ExposureLevel)4;
        Assert.False(qwen.SendsAttachmentText);
        Assert.False(WebSearchAction.Uses(qwen, WebSearchAction.Chat));
        Assert.False(ExposurePolicy.Of(qwen).ModelAllowed);

        var local = Ollama(web: false);
        local.Exposure = ExposureLevel.LocalOnly;
        Assert.Same(ExposurePolicy.Local, ExposurePolicy.Of(local));
        Assert.True(local.SendsAttachmentText);
    }

    [Fact]
    public void ACloudDefault_CanBeSavedWithAnAdvisoryAndBlockedDispatch()
    {
        var qwen = Cloud("qwen", "https://cloud.example/v1");
        var config = Config(qwen, Ollama(false));
        Assert.NotNull(DataEgress.SelectionProblem(config));
        Assert.Contains(ConfigurationValidator.Validate(config).Warnings, w => w.Contains("predefinito"));
        Assert.True(ConfigurationValidator.Validate(config).IsValid);

        config.DefaultProfile = "local";
        Assert.Null(DataEgress.SelectionProblem(config));
        Accept(config);
        Assert.Null(DataEgress.SelectionProblem(config));

        qwen.Exposure = ExposureLevel.Standard;
        Accept(config);
        Assert.Null(DataEgress.SelectionProblem(config));
    }

    [Fact]
    public void AnOlderAcceptance_DoesNotInvalidateTheConfiguration()
    {
        var config = Config(Cloud("qwen", "https://cloud.example/v1"));
        config.DataEgress.Consent = new DataEgressConsent { NoticeVersion = 1, NoticeHash = "v1", Company = "Vecchia Srl", Hosts = new() { "cloud.example" } };
        Assert.True(ConfigurationValidator.Validate(config).IsValid);
        Assert.False(DataEgress.AllowsModel(config, config.Profiles[0], TestEgress.ResolveSecret));
    }
}
