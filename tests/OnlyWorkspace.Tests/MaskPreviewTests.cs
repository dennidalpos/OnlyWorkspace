using OnlyWorkspace.Core.Interfaces;
using OnlyWorkspace.Core.Models;
using OnlyWorkspace.Core.Privacy;
using OnlyWorkspace.Infrastructure.Llm;
using OnlyWorkspace.Infrastructure.Security;

namespace OnlyWorkspace.Tests;

/// <summary>#249: attachment text going to an Extended profile is shown masked first; declining sends nothing.</summary>
public sealed class MaskPreviewTests
{
    private const string WithAttachment = "Riassumi.\n\n[Allegato: contratto.txt]\nContatto anna.rossi@esempio.test, cliente Zeta Consulting, rif. Alfa Beta. Totale 1.250,00 euro.";
    private const string NoAttachment = "Scrivi a anna.rossi@esempio.test, grazie.";

    private static string Scratch() => Path.Combine(Environment.GetEnvironmentVariable("ONLYWORKSPACE_TEST_ARTIFACTS") ?? Path.GetTempPath(), "ow-preview-" + Guid.NewGuid().ToString("N"));

    private static LlmProfileConfig Profile(ExposureLevel level) => new()
    {
        Id = "preview",
        Type = "qwen",
        Model = "synthetic",
        External = true,
        Exposure = level,
        ServiceRegion = ServiceRegion.Eu
    };

    private sealed class Recorder : ILlmClient
    {
        public int Calls; public string Sent = ""; public string Json = "{\"findings\":[]}";
        public LlmTokenUsage? LastTokenUsage => null; public LlmCompletion? LastCompletion => null;
        public Task<LlmHealthResult> CheckHealthAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ModelInfo?> GetModelInfoAsync(string model, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<string> CompleteStructuredAsync(IEnumerable<ChatMessage> messages, string schema, CancellationToken cancellationToken = default)
        { Calls++; Sent = string.Join("\n", messages.Select(m => m.Content)); return Task.FromResult(Json); }
        public async IAsyncEnumerable<string> StreamChatAsync(IEnumerable<ChatMessage> messages, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        { Calls++; Sent = string.Join("\n", messages.Select(m => m.Content)); await Task.CompletedTask; yield return Sent; }
    }

    /// <summary>#69: the caller marks attachment text; the marker in the text decides nothing.</summary>
    private static async Task<string> Run(LlmRequestDispatcher dispatcher, string text, bool attachmentText = true)
    {
        var sb = new System.Text.StringBuilder();
        await foreach (var chunk in dispatcher.StreamChatAsync(ChatMessage.WithAttachmentText(new[] { ChatMessage.User(text) }, attachmentText))) sb.Append(chunk);
        return sb.ToString();
    }

    [Fact]
    public async Task Preview_ShowsMaskedAttachmentText_AndNothingIsSentBeforeConfirmation()
    {
        var client = new Recorder(); MaskPreview? shown = null; int callsAtPreview = -1;
        using var dispatcher = new LlmRequestDispatcher(client, Profile(ExposureLevel.Extended), audit: new PseudonymizationAuditStore(Scratch()),
            preview: (p, _) => { shown = p; callsAtPreview = client.Calls; return Task.FromResult(new MaskPreviewDecision { Confirmed = true }); });
        string answer = await Run(dispatcher, WithAttachment);
        Assert.NotNull(shown); Assert.Equal(0, callsAtPreview); Assert.Equal(1, client.Calls);
        Assert.Contains("[Allegato: [ALLEGATO_1].txt]", shown!.Texts.Single()); // #64: the marker's file name is masked too
        Assert.DoesNotContain("anna.rossi@esempio.test", shown.Texts.Single());
        Assert.Contains(shown.Masks, m => m.Category == "EMAIL" && m.Original == "anna.rossi@esempio.test");
        Assert.DoesNotContain("anna.rossi@esempio.test", client.Sent);
        Assert.Contains("anna.rossi@esempio.test", answer); // restored on the PC only
    }

    [Fact]
    public async Task Cancel_SendsNothing_AndIsAStopNotAFailure()
    {
        var client = new Recorder(); var store = new PseudonymizationAuditStore(Scratch());
        var status = new ModelServiceStatus();
        using var dispatcher = new LlmRequestDispatcher(client, Profile(ExposureLevel.Extended), status: status, audit: store,
            preview: (_, _) => Task.FromResult(MaskPreviewDecision.Cancel()));
        await Assert.ThrowsAsync<MaskPreviewCancelledException>(() => Run(dispatcher, WithAttachment));
        Assert.Equal(0, client.Calls);
        Assert.Equal("cancelled", Assert.Single(store.Read()).Outcome);
    }

    [Fact]
    public async Task ManualEdits_AreRespectedInTheSentBody_AndAuditCountsOnlyTheNumber()
    {
        var client = new Recorder(); var store = new PseudonymizationAuditStore(Scratch());
        using var dispatcher = new LlmRequestDispatcher(client, Profile(ExposureLevel.Extended), audit: store,
            preview: (p, _) => Task.FromResult(new MaskPreviewDecision
            {
                Confirmed = true,
                Unmask = new[] { p.Masks.Single(m => m.Category == "IMPORTO").Placeholder },
                AddValues = new[] { "Zeta Consulting", "Alfa Beta" }
            }));
        string answer = await Run(dispatcher, WithAttachment);
        Assert.Contains("1.250,00 euro", client.Sent);          // unmasked by the user
        Assert.DoesNotContain("Zeta Consulting", client.Sent);  // added by the user
        Assert.DoesNotContain("Alfa Beta", client.Sent);
        Assert.DoesNotContain("anna.rossi@esempio.test", client.Sent);
        Assert.Contains("[MANUALE_1]", client.Sent); Assert.Contains("[MANUALE_2]", client.Sent);
        Assert.Contains("Zeta Consulting", answer); Assert.Contains("Alfa Beta", answer);
        var record = Assert.Single(store.Read());
        Assert.Equal(3, record.Counts[Pseudonymizer.ManualEditsKey]); // 1 unmask + 2 added values found in the text
        string json = System.Text.Json.JsonSerializer.Serialize(record);
        Assert.DoesNotContain("Zeta", json); Assert.DoesNotContain("1.250", json);
    }

    [Theory]
    [InlineData(ExposureLevel.Standard, WithAttachment, true)]
    [InlineData(ExposureLevel.Extended, NoAttachment, false)]
    [InlineData(ExposureLevel.Extended, WithAttachment, false)] // #69: a body that quotes the marker is not attachment text
    public async Task NoPreview_AtStandard_OrWithoutAttachments(ExposureLevel level, string text, bool attachmentText)
    {
        var client = new Recorder(); int asked = 0;
        using var dispatcher = new LlmRequestDispatcher(client, Profile(level), audit: new PseudonymizationAuditStore(Scratch()),
            preview: (_, _) => { asked++; return Task.FromResult(MaskPreviewDecision.Cancel()); });
        await Run(dispatcher, text, attachmentText);
        Assert.Equal(0, asked); Assert.Equal(1, client.Calls);
    }

    [Fact]
    public void ManualEdits_NeverCutExistingPlaceholders_AndRestoreRoundTrips()
    {
        var mask = new Pseudonymizer();
        var masked = mask.Mask(new[] { ChatMessage.User("[Allegato: a.txt]\nMail x.y@esempio.test e PERSONA nel testo.") });
        // A value found only inside a placeholder is not in the text: since #52 that blocks instead of being ignored.
        Assert.Throws<DataEgressBlockedException>(() => mask.ApplyManualEdits(masked, null, new[] { "EMAIL" }));
        var edited = mask.ApplyManualEdits(masked, null, new[] { "PERSONA" });
        Assert.Contains("[EMAIL_1]", edited[0].Content);
        Assert.Contains("[MANUALE_1]", edited[0].Content);
        Assert.Equal("[Allegato: a.txt]\nMail x.y@esempio.test e PERSONA nel testo.", mask.Restore(edited[0].Content));
        Assert.True(mask.Produced(edited[0]));
    }

    [Fact]
    public async Task MarkedText_WithoutTheMarker_StillShowsThePreview()
    {
        // #69: archive copies and security sources write their own headers; the flag alone opens the preview.
        var client = new Recorder(); MaskPreview? shown = null;
        using var dispatcher = new LlmRequestDispatcher(client, Profile(ExposureLevel.Extended), audit: new PseudonymizationAuditStore(Scratch()),
            preview: (p, _) => { shown = p; return Task.FromResult(MaskPreviewDecision.Cancel()); });
        await Assert.ThrowsAsync<MaskPreviewCancelledException>(() => Run(dispatcher, "Riassumi.\n\n--- Allegato: a.txt ---\nScrivi a anna.rossi@esempio.test."));
        Assert.Equal(0, client.Calls);
        Assert.StartsWith("--- Allegato: [ALLEGATO_1] ---", shown!.Texts.Single());
    }

    [Fact]
    public async Task MarkedText_WithoutAPreviewHook_IsBlocked()
    {
        var client = new Recorder();
        using var dispatcher = new LlmRequestDispatcher(client, Profile(ExposureLevel.Extended), audit: new PseudonymizationAuditStore(Scratch()));
        await Assert.ThrowsAsync<DataEgressBlockedException>(() => Run(dispatcher, WithAttachment));
        Assert.Equal(0, client.Calls);
        await Run(dispatcher, NoAttachment, attachmentText: false);
        Assert.Equal(1, client.Calls);
    }

    [Fact]
    public async Task SecurityCheck_WithAnAttachmentSource_ShowsThePreviewFromTheAttachment()
    {
        var client = new Recorder(); MaskPreview? shown = null; var profile = Profile(ExposureLevel.Extended);
        var sources = new List<OnlyWorkspace.Core.Security.SecuritySource>
        {
            new("email", "Email", "Testo della mail senza allegati citati."),
            OnlyWorkspace.Core.Security.SecuritySource.Attachment(1, "contratto.txt", "Paga a anna.rossi@esempio.test entro oggi.")
        };
        var review = await OnlyWorkspace.Core.Security.SecurityContentAnalysis.ReviewAsync(profile, _ => Task.FromResult<IReadOnlyList<OnlyWorkspace.Core.Security.SecuritySource>>(sources),
            string.Empty, () => new LlmRequestDispatcher(client, profile, audit: new PseudonymizationAuditStore(Scratch()),
                preview: (p, _) => { shown = p; return Task.FromResult(new MaskPreviewDecision { Confirmed = true }); }), default);
        Assert.True(review.Completed);
        string text = shown!.Texts.Single();
        Assert.StartsWith("<fonte id=\"attachment:1\"", text);
        Assert.DoesNotContain("Testo della mail", text);
        Assert.DoesNotContain("anna.rossi@esempio.test", text);
        Assert.DoesNotContain("anna.rossi@esempio.test", client.Sent);
    }

    [Fact]
    public async Task SecurityCheck_WithoutAttachments_HasNoPreview()
    {
        var client = new Recorder(); int asked = 0; var profile = Profile(ExposureLevel.Extended);
        var sources = new[] { new OnlyWorkspace.Core.Security.SecuritySource("email", "Email", "Testo [Allegato: finto] scritto nella mail.") };
        var review = await OnlyWorkspace.Core.Security.SecurityContentAnalysis.ReviewAsync(profile, _ => Task.FromResult<IReadOnlyList<OnlyWorkspace.Core.Security.SecuritySource>>(sources),
            string.Empty, () => new LlmRequestDispatcher(client, profile, audit: new PseudonymizationAuditStore(Scratch()),
                preview: (_, _) => { asked++; return Task.FromResult(MaskPreviewDecision.Cancel()); }), default);
        Assert.True(review.Completed); Assert.Equal(0, asked); Assert.Equal(1, client.Calls);
    }

    [Fact]
    public void BuildPreview_ShowsOnlyTheAttachmentParts_OrTheWholeMarkedTextWhenNoneHasAStart()
    {
        var mask = new Pseudonymizer();
        var messages = mask.Mask(new[]
        {
            ChatMessage.User("Domanda precedente senza allegati."),
            ChatMessage.User("Corpo della mail.\n[Allegato: a.txt]\nTesto A."),
            ChatMessage.User("Corpo.\n--- Allegato: b.txt ---\nTesto B.")
        });
        var preview = mask.BuildPreview(messages, new[] { 0, 1, 2, 7 });
        Assert.Equal(new[] { "[Allegato: [ALLEGATO_1]]\nTesto A.", "--- Allegato: [ALLEGATO_2] ---\nTesto B." }, preview.Texts);
        Assert.Equal(new[] { "Domanda precedente senza allegati." }, mask.BuildPreview(messages, new[] { 0 }).Texts);
        Assert.Empty(mask.BuildPreview(messages, Array.Empty<int>()).Texts);
    }

    [Fact]
    public void WithAttachmentText_MarksUserMessagesOnly_AndOnlyWhenAsked()
    {
        var messages = new[] { ChatMessage.System("Istruzioni."), ChatMessage.User("Testo.") };
        Assert.All(ChatMessage.WithAttachmentText(messages, false), m => Assert.False(m.CarriesAttachmentText));
        var marked = ChatMessage.WithAttachmentText(messages, true);
        Assert.False(marked[0].CarriesAttachmentText); Assert.True(marked[1].CarriesAttachmentText);
        Assert.Equal("Testo.", marked[1].Content);
        Assert.Equal(new[] { 1 }, Pseudonymizer.AttachmentMessages(marked));
    }

    [Fact]
    public void EvidencePack_CarriesAttachmentText_WhenAnyEmailDoes()
    {
        var plain = new OnlyWorkspace.Core.Agents.MailEvidence { Text = "Corpo [Allegato: finto]." };
        Assert.False(OnlyWorkspace.Core.Agents.MailEvidencePack.Chronological(new[] { plain }).CarriesAttachmentText);
        var withFile = new OnlyWorkspace.Core.Agents.MailEvidence { Text = "Corpo.", AttachmentText = true };
        Assert.True(OnlyWorkspace.Core.Agents.MailEvidencePack.Chronological(new[] { plain, withFile }).CarriesAttachmentText);
    }
}
