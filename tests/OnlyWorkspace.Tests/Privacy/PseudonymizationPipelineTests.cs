using System.Text.Json;
using OnlyWorkspace.Core.Archive;
using OnlyWorkspace.Core.Interfaces;
using OnlyWorkspace.Core.Models;
using OnlyWorkspace.Core.Privacy;
using OnlyWorkspace.Infrastructure.Archive;
using OnlyWorkspace.Infrastructure.Llm;
using OnlyWorkspace.Infrastructure.Security;

namespace OnlyWorkspace.Tests;

public sealed class PseudonymizationPipelineTests
{
    private static string Scratch() => Path.Combine(Environment.GetEnvironmentVariable("ONLYWORKSPACE_TEST_ARTIFACTS") ?? Path.GetTempPath(), "ow-privacy-" + Guid.NewGuid().ToString("N"));
    private static LlmProfileConfig Cloud() => new() { Type = "qwen", Model = "synthetic", Exposure = ExposureLevel.Standard };

    [Theory]
    [InlineData("IT60X0542811101000000123456", "IBAN")]
    [InlineData("RSSMRA80A01H501U", "CF")]
    [InlineData("IT01234567890", "PIVA")]
    [InlineData("anna@example.invalid", "EMAIL")]
    [InlineData("+39 333 1234567", "TEL")]
    [InlineData("Pratica AB-2026/19", "PRATICA")]
    [InlineData("targa AB123CD", "TARGA")]
    [InlineData("Carta d'identità n. CA12345AB", "DOCUMENTO")]
    [InlineData("foglio 12, particella 345, sub 6", "CATASTO")]
    [InlineData("atto notarile n. 1234/567", "ATTO")]
    [InlineData("età 45", "ETA")]
    [InlineData("Mario ha 52 anni", "ETA")]
    [InlineData("Edilsud S.r.l.", "AZIENDA")]
    [InlineData("Tecnoservice SpA", "AZIENDA")]
    [InlineData("Pellegrini Forniture S.n.c.", "AZIENDA")]
    [InlineData("Banca Popolare del Lago", "AZIENDA")]
    [InlineData("Studio Associato Conti & Galli", "AZIENDA")]
    [InlineData("Fondazione Il Girasole", "AZIENDA")]
    public void CategoriesAreVersionedAndRoundTrip(string input, string category)
    {
        var mask = new Pseudonymizer();
        string outgoing = Assert.Single(mask.Mask(new[] { ChatMessage.User(input) })).Content;
        Assert.Contains("[" + category + "_1]", outgoing);
        Assert.Equal(input, mask.Restore(outgoing));
        Assert.Equal(1, mask.Audit.Counts[category]); Assert.Equal("10", mask.Audit.Revisions["catalog"]);
        string audit = JsonSerializer.Serialize(mask.Audit); Assert.DoesNotContain(input, audit);
    }

    [Theory]
    [InlineData("Il gruppo di lavoro si riunisce domani.")]
    [InlineData("La banca ha chiuso lo sportello.")]
    [InlineData("Prenota il Centro Spa per venerdì.")]
    [InlineData("Il Gruppo ha approvato il piano.")]
    [InlineData("La Fondazione ringrazia tutti.")]
    public void OrganizationRulesLeaveOrdinaryTextAlone(string input)
    {
        var mask = new Pseudonymizer();
        string outgoing = Assert.Single(mask.Mask(new[] { ChatMessage.User(input) })).Content;
        Assert.Equal(input, outgoing);
    }

    [Theory]
    [InlineData("Via Roma 12", "Sede in {0}, ufficio 3.")]
    [InlineData("via Dante Alighieri 5/B, 20121 Milano (MI)", "Spedire a {0}.")]
    [InlineData("Piazza della Repubblica n. 7", "{0}")]
    [InlineData("Corso Vittorio Emanuele II 101", "Indirizzo: {0} grazie")]
    [InlineData("Viale dei Mille, 22 - 00100 Roma", "{0}, piano 2")]
    public void PostalAddressesAreMaskedAndRestored(string address, string template)
    {
        string input = string.Format(template, address);
        var mask = new Pseudonymizer();
        string outgoing = Assert.Single(mask.Mask(new[] { ChatMessage.User(input) })).Content;
        Assert.Contains("[INDIRIZZO_1]", outgoing);
        Assert.DoesNotContain("Roma 12", outgoing); Assert.DoesNotContain("Alighieri", outgoing); Assert.DoesNotContain("Repubblica", outgoing);
        Assert.DoesNotContain("Emanuele", outgoing); Assert.DoesNotContain("Mille", outgoing);
        Assert.Equal(input, mask.Restore(outgoing));
        Assert.Equal(1, mask.Audit.Counts["INDIRIZZO"]);
        Assert.DoesNotContain(address, JsonSerializer.Serialize(mask.Audit));
    }

    [Theory]
    [InlineData("Ti scrivo via mail 2 volte")]
    [InlineData("Ho passato la via Crucis")]
    [InlineData("Il corso di italiano dura 12 ore")]
    [InlineData("La strada è chiusa dal 5 giugno")]
    public void OrdinaryWordsLikeStreetNamesAreLeftAlone(string input)
    {
        var mask = new Pseudonymizer();
        string outgoing = Assert.Single(mask.Mask(new[] { ChatMessage.User(input) })).Content;
        Assert.Equal(input, outgoing);
        Assert.False(mask.Audit.Counts.ContainsKey("INDIRIZZO"));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void OptionalAmountsAndDatesPreserveExactOriginals(bool amounts, bool dates)
    {
        const string text = "Totale 1.250,00 EUR entro 05/11/2026; codice 20261105, [M1].";
        var mask = new Pseudonymizer(maskAmounts: amounts, maskDates: dates);
        string outgoing = mask.Mask(new[] { ChatMessage.User(text) })[0].Content;
        Assert.Equal(amounts, outgoing.Contains("[IMPORTO_1]")); Assert.Equal(dates, outgoing.Contains("[DATA_1]"));
        Assert.Contains("20261105", outgoing); Assert.Contains("[M1]", outgoing); Assert.Equal(text, mask.Restore(outgoing));
    }

    [Theory]
    [InlineData("1234,56 euro")]
    [InlineData("EURO -1.234,56")]
    [InlineData("1,234.56\u00A0Euro")]
    [InlineData("euro\u202F+42")]
    [InlineData("EUR1234,56")]
    public void NamedEuroAndExistingCurrencyFormsPreserveExactOriginals(string amount)
    {
        var mask = new Pseudonymizer(maskAmounts: true);
        string input = $"Totale ({amount}).";
        string outgoing = Assert.Single(mask.Mask(new[] { ChatMessage.User(input) })).Content;
        Assert.Equal("Totale ([IMPORTO_1]).", outgoing);
        Assert.Equal(input, mask.Restore(outgoing));
    }

    // Outlook renders table cells separated by tabs: a quantity must not join the currency of the next cell (catalog 5).
    [Theory]
    [InlineData("AC-100\tCavo\t20\tEUR 3,50\tEUR 70,00", "AC-100\tCavo\t20\t[IMPORTO_1]\t[IMPORTO_2]")]
    [InlineData("AC-100\tCavo\t20\t€ 3,50\t€ 70,00", "AC-100\tCavo\t20\t[IMPORTO_1]\t[IMPORTO_2]")]
    [InlineData("AC-100\tCavo\t20\teuro 3,50\teuro 70,00", "AC-100\tCavo\t20\t[IMPORTO_1]\t[IMPORTO_2]")]
    [InlineData("AC-100\tCavo\t20\t3,50 EUR\t70,00 EUR", "AC-100\tCavo\t20\t[IMPORTO_1]\t[IMPORTO_2]")]
    [InlineData("Codice\tImporto\tValuta\nA1\t1.250,00\tEUR", "Codice\tImporto\tValuta\nA1\t[IMPORTO_1]")]
    [InlineData("Totale 20 EUR e 3,50 EUR", "Totale [IMPORTO_1] e [IMPORTO_2]")]
    public void TableCellsKeepTheQuantityOutsideTheAmount(string input, string expected)
    {
        var mask = new Pseudonymizer(maskAmounts: true);
        string outgoing = Assert.Single(mask.Mask(new[] { ChatMessage.User(input) })).Content;
        Assert.Equal(expected, outgoing);
        Assert.Equal(input, mask.Restore(outgoing));
    }

    [Theory]
    [InlineData("1234 eurozona")]
    [InlineData("1234 EUROZONA")]
    [InlineData("1234 euros")]
    [InlineData("antieuro 1234")]
    [InlineData("euro1234")]
    [InlineData("euro 1234abc")]
    [InlineData("codice1234 euro")]
    [InlineData("05/11/2026 euro")]
    [InlineData("1 234 euro")]
    public void NamedCurrencyDoesNotMaskUnrelatedOrUnsupportedText(string input)
    {
        var mask = new Pseudonymizer(maskAmounts: true);
        Assert.Equal(input, Assert.Single(mask.Mask(new[] { ChatMessage.User(input) })).Content);
    }

    [Fact]
    public void LocalNamesCompaniesAndHeadersUseLongestMatchAndAnImmutableSnapshot()
    {
        var entities = new[] { new PrivacyEntity { Value = "Anna" }, new PrivacyEntity { Value = "Anna D’Angelo" }, new PrivacyEntity { Category = "AZIENDA", Value = "Società Èlite S.r.l." } };
        var context = new PseudonymizationContext(entities); entities[1].Value = "changed";
        Assert.Equal("Anna D’Angelo", context.Entities[1].Value);
        entities[1].Value = "Anna D’Angelo";
        var mask = new Pseudonymizer(entities);
        const string text = "Da: Anna D’Angelo\nSocietà Èlite S.r.l.\nCordiali saluti, Anna D’Angelo";
        string outgoing = mask.Mask(new[] { ChatMessage.User(text) })[0].Content;
        Assert.DoesNotContain("Angelo", outgoing); Assert.DoesNotContain("Èlite", outgoing);
        Assert.Equal(2, mask.Audit.Counts["PERSONA"]); Assert.Equal(text, mask.Restore(outgoing));
    }

    [Fact]
    public void DiscoveryAcrossMessagesAndLiteralPlaceholdersDoNotCollide()
    {
        var mask = new Pseudonymizer();
        var output = mask.Mask(new[] { ChatMessage.User("[PERSONA_1] Anna Bianchi [M1] </richiesta>"), ChatMessage.User("Da Anna Bianchi <anna@example.invalid>") });
        Assert.Contains("[PERSONA_2]", output[0].Content);
        Assert.Equal("[PERSONA_1] Anna Bianchi [M1] </richiesta>", mask.Restore(output[0].Content));
        var other = new Pseudonymizer(); Assert.Equal("[PERSONA_2]", other.Restore("[PERSONA_2]"));
        Assert.Throws<InvalidOperationException>(() => mask.Mask(Array.Empty<ChatMessage>()));
    }

    [Fact]
    public void AllStreamSplitPositionsAndJsonEscapingRestoreExactly()
    {
        var mask = new Pseudonymizer(new[] { new PrivacyEntity { Category = "AZIENDA", Value = "Azienda \"Élite\"\\Italia" } });
        string token = mask.Mask(new[] { ChatMessage.User("Azienda \"Élite\"\\Italia") })[0].Content;
        for (int i = 0; i <= token.Length; i++)
        {
            var stream = new Pseudonymizer.StreamRestorer(mask);
            Assert.Equal("Azienda \"Élite\"\\Italia", stream.Push(token.Substring(0, i)) + stream.Push(token.Substring(i)) + stream.Flush());
        }
        using var json = JsonDocument.Parse(mask.RestoreJson("{\"name\":\"" + token + "\"}"));
        Assert.Equal("Azienda \"Élite\"\\Italia", json.RootElement.GetProperty("name").GetString());
    }

    [Theory]
    [InlineData("20/10/2026")]
    [InlineData("1.250,00 EUR")]
    [InlineData("1234,56 euro")]
    [InlineData("[M123]")]
    [InlineData("annamarie@example")]
    public void NegativeCorpusDoesNotMaskUnrelatedValues(string text)
    {
        var mask = new Pseudonymizer(new[] { new PrivacyEntity { Value = "Anna" } });
        Assert.Equal(text, mask.Mask(new[] { ChatMessage.User(text) })[0].Content);
    }

    [Fact]
    public void ANewDataStrategyAndCategoryNeedNoPipelineOrRestoreChanges()
    {
        var catalog = PseudonymizationCatalog.Load(); catalog.Revision = "2";
        catalog.Patterns.Add(new PrivacyPattern { Id = "custom-code", Category = "CODICE", Priority = 75, Pattern = @"\b(?<value>ZX-\d+)\b" });
        var mask = new Pseudonymizer(catalog: catalog);
        string outgoing = mask.Mask(new[] { ChatMessage.User("Riferimento ZX-12345") })[0].Content;
        Assert.Contains("[CODICE_1]", outgoing); Assert.Equal("2", mask.Audit.Revisions["custom-code"]);
        var stream = new Pseudonymizer.StreamRestorer(mask);
        Assert.Equal("ZX-12345", stream.Push("[COD") + stream.Push("ICE_1]") + stream.Flush());
        var store = new PseudonymizationAuditStore(Scratch()); store.Write(mask.Audit);
        Assert.Equal(1, Assert.Single(store.Read()).Counts["CODICE"]);
    }

    [Fact]
    public void InvalidCatalogFailureTimeoutAndCancellationCannotReturnPartialInput()
    {
        var invalid = PseudonymizationCatalog.Load(); invalid.Patterns[0].Pattern = "(";
        Assert.ThrowsAny<Exception>(() => new Pseudonymizer(catalog: invalid));
        Assert.Throws<DataEgressBlockedException>(() => new Pseudonymizer(strategies: new[] { new BrokenStrategy() }).Mask(new[] { ChatMessage.User("secret") }));
        Assert.Throws<DataEgressBlockedException>(() => new Pseudonymizer(budget: TimeSpan.FromTicks(1)).Mask(new[] { ChatMessage.User("secret") }));
        using var ct = new CancellationTokenSource(); ct.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => new Pseudonymizer().Mask(new[] { ChatMessage.User("secret") }, ct.Token));
    }
    private sealed class BrokenStrategy : IPseudonymizationStrategy
    {
        public string Id => "broken"; public string Revision => "1"; public int Priority => 100;
        public IEnumerable<PseudonymMatch> Detect(string text, PseudonymizationContext context) => throw new InvalidOperationException("sensitive exception detail");
    }

    [Theory]
    [InlineData("Azienda \"Élite\"")]
    [InlineData("Azienda Italia\\")]
    public void JsonRestorationPreservesTrailingEscapedCharacters(string value)
    {
        var mask = new Pseudonymizer(new[] { new PrivacyEntity { Category = "AZIENDA", Value = value } });
        string token = mask.Mask(new[] { ChatMessage.User(value) })[0].Content;
        using var json = JsonDocument.Parse(mask.RestoreJson("{\"v\":\"" + token + "\"}"));
        Assert.Equal(value, json.RootElement.GetProperty("v").GetString());
    }

    [Fact]
    public async Task PersonalDataInASchemaIsRefusedWithoutChangingTheSchemaContract()
    {
        var client = new Recorder(); using var dispatcher = new LlmRequestDispatcher(client, Cloud(), audit: TestPrivacyAudit.Store);
        await Assert.ThrowsAsync<DataEgressBlockedException>(() => dispatcher.CompleteStructuredAsync(new[] { ChatMessage.User("synthetic") },
            "{\"type\":\"string\",\"enum\":[\"anna@example.invalid\"]}"));
        Assert.Equal(0, client.Calls);
    }

    [Fact]
    public async Task LedgerIsEncryptedConcurrentAndExpiresOnlyItsOwnMetadata()
    {
        string directory = Scratch(); var now = new DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);
        var store = new PseudonymizationAuditStore(directory, () => now);
        await Task.WhenAll(Enumerable.Range(0, 16).Select(i => Task.Run(() => new PseudonymizationAuditStore(directory, () => now).Write(
            new PseudonymizationAudit { Utc = now.AddDays(i == 0 ? -30 : -29), Counts = new() { ["EMAIL"] = i }, Revisions = new() { ["email"] = "1" } }))));
        Assert.Equal(15, store.Read().Count);
        File.WriteAllText(Path.Combine(directory, "unrelated.backup"), "preserve");
        Assert.DoesNotContain("RequestId", System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Directory.GetFiles(directory, "*.audit")[0])));
        now = now.AddDays(31); Assert.Empty(store.Read()); Assert.True(File.Exists(Path.Combine(directory, "unrelated.backup")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnwritableLedgerAndFailedSourcePreventBothTransports(bool structured)
    {
        string path = Scratch(); File.WriteAllText(path, "not a directory");
        var client = new Recorder(); var store = new PseudonymizationAuditStore(path);
        using var dispatcher = new LlmRequestDispatcher(client, Cloud(), audit: store);
        await Assert.ThrowsAsync<DataEgressBlockedException>(() => Send(dispatcher, structured)); Assert.Equal(0, client.Calls);
        using var badSource = new LlmRequestDispatcher(client, Cloud(), entities: _ => throw new IOException("source unavailable"), audit: TestPrivacyAudit.Store);
        await Assert.ThrowsAsync<DataEgressBlockedException>(() => Send(badSource, structured)); Assert.Equal(0, client.Calls);
    }

    [Fact]
    public async Task DispatcherUsesOneSnapshotPerRequestAndRecordsCountsWithoutValues()
    {
        var store = new PseudonymizationAuditStore(Scratch()); var client = new Recorder(); int reads = 0;
        using var dispatcher = new LlmRequestDispatcher(client, Cloud(), entities: _ =>
        { reads++; return Task.FromResult<IReadOnlyList<PrivacyEntity>>(new[] { new PrivacyEntity { Value = "Anna Bianchi" } }); }, audit: store);
        await Send(dispatcher, true); Assert.Equal(1, reads); Assert.DoesNotContain("Anna Bianchi", client.Sent);
        var record = Assert.Single(store.Read()); Assert.Equal("completed", record.Outcome); Assert.Empty(record.Counts);
    }

    private static async Task Send(LlmRequestDispatcher client, bool structured)
    {
        var messages = CloudRequestGuard.Probe(structured);
        if (structured) await client.CompleteStructuredAsync(messages, CloudRequestGuard.ProbeSchema); else await foreach (var _ in client.StreamChatAsync(messages)) { }
    }
    private sealed class Recorder : ILlmClient
    {
        public int Calls; public string Sent = "";
        public LlmTokenUsage? LastTokenUsage => null; public LlmCompletion? LastCompletion => null;
        public Task<LlmHealthResult> CheckHealthAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ModelInfo?> GetModelInfoAsync(string model, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<string> CompleteStructuredAsync(IEnumerable<ChatMessage> messages, string schema, CancellationToken cancellationToken = default)
        { Calls++; Sent = string.Join("\n", messages.Select(m => m.Content)); return Task.FromResult("{}"); }
        public async IAsyncEnumerable<string> StreamChatAsync(IEnumerable<ChatMessage> messages, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        { Calls++; Sent = string.Join("\n", messages.Select(m => m.Content)); await Task.CompletedTask; yield return "ok"; }
    }

    [Fact]
    public void NewOptionsDefaultOffRoundTripAndChangeTheConversationPolicy()
    {
        var profile = JsonSerializer.Deserialize<LlmProfileConfig>("{}")!;
        Assert.False(profile.PseudonymizeAmounts); Assert.False(profile.PseudonymizeDates);
        string before = ConversationPolicy.Key(profile); profile.PseudonymizeAmounts = true;
        Assert.NotEqual(before, ConversationPolicy.Key(profile)); before = ConversationPolicy.Key(profile); profile.PseudonymizeDates = true;
        Assert.NotEqual(before, ConversationPolicy.Key(profile));
        var restored = JsonSerializer.Deserialize<LlmProfileConfig>(JsonSerializer.Serialize(profile))!;
        Assert.True(restored.PseudonymizeAmounts); Assert.True(restored.PseudonymizeDates);
    }

    [Fact]
    public void ArchiveIdentityKeysetPagesHaveNoTwoHundredLimitAndRespectStoreScope()
    {
        using var db = ArchiveDb.Open(Scratch(), "synthetic");
        var folder = db.GetOrAddFolder("allowed", "inbox", "Synthetic");
        db.AddHeaders(folder, Enumerable.Range(0, 251).Select(i => new ArchiveHeader { EntryId = "e" + i, SenderAddress = "p" + i + "@example.invalid", SenderName = "Persona " + i, ReceivedUtc = DateTime.UtcNow }).ToArray(), true, true);
        var forbidden = db.GetOrAddFolder("forbidden", "other", "Other");
        db.AddHeaders(forbidden, new[] { new ArchiveHeader { EntryId = "secret", SenderAddress = "excluded@example.invalid", SenderName = "Excluded Person", ReceivedUtc = DateTime.UtcNow } }, true, true);
        long cursor = 0; var collected = new List<PrivacyEntity>();
        while (true)
        {
            var page = db.GetPrivacyEntities(cursor, StoreScope.Only(new[] { "allowed" }), 43); if (page.Count == 0) break;
            Assert.All(page, p => Assert.True(p.Id > cursor)); collected.AddRange(page); cursor = page.Max(p => p.Id);
        }
        Assert.Equal(251, collected.Count); Assert.DoesNotContain(collected, e => e.Value == "Excluded Person");
        Assert.Empty(db.GetPrivacyEntities(0, StoreScope.None(), 500)); Assert.Equal(252, db.GetPrivacyEntities(0, StoreScope.All(), 500).Count);
    }

    [Fact]
    public void ReportIncludesMetadataWithoutOriginalValues()
    {
        var mask = new Pseudonymizer(); mask.Mask(new[] { ChatMessage.User("anna@example.invalid") });
        string report = DataEgressReport.RenderHtml(new WorkspaceConfig(), new DataEgressWorkstation(), new[] { mask.Audit });
        Assert.Contains(mask.Audit.RequestId, report); Assert.Contains("EMAIL: 1", report); Assert.DoesNotContain("anna@example.invalid", report);
    }

    [Fact]
    public async Task ContactCollectionReadsPastTwoHundredAndHonorsCancellationAndFailure()
    {
        int reads = 0, pauses = 0;
        var entities = await PrivacyEntitySnapshot.ReadAsync(251, i =>
        { reads++; return new[] { new PrivacyEntity { Value = "Contatto " + i } }; },
            _ => { pauses++; return Task.CompletedTask; }, default);
        Assert.Equal(251, reads); Assert.Equal(251, pauses); Assert.Equal("Contatto 251", entities.Last().Value);
        using var ct = new CancellationTokenSource(); reads = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PrivacyEntitySnapshot.ReadAsync(251, i =>
        { reads++; ct.Cancel(); return new[] { new PrivacyEntity { Value = "only local" } }; }, _ => Task.CompletedTask, ct.Token));
        Assert.Equal(1, reads);
        await Assert.ThrowsAsync<IOException>(() => PrivacyEntitySnapshot.ReadAsync(251, i =>
            i == 201 ? throw new IOException("synthetic source failure") : new[] { new PrivacyEntity { Value = "local" } }, _ => Task.CompletedTask, default));
    }

    [Fact]
    public async Task VersionSixteenTransportsIdentityPagesThroughTheRealLocalEngine()
    {
        string directory = Scratch();
        using (var seed = ArchiveDb.Open(directory, "p"))
        {
            var folder = seed.GetOrAddFolder("allowed", "inbox", "Synthetic");
            seed.AddHeaders(folder, new[] { new ArchiveHeader { EntryId = "e", SenderAddress = "person@example.invalid", SenderName = "Persona Sintetica", ReceivedUtc = DateTime.UtcNow } }, true, true);
        }
        using var engine = new ArchiveEngine(directory); await engine.Ready;
        var client = new ArchiveClient("p", directory); await client.OpenAsync();
        Assert.Equal(16, ArchivePipe.Version);
        Assert.Equal("Persona Sintetica", Assert.Single(await client.GetPrivacyEntitiesAsync(0, StoreScope.Only(new[] { "allowed" }))).Value);
        Assert.Empty(await client.GetPrivacyEntitiesAsync(0, StoreScope.None()));
    }

    [Theory]
    [InlineData(ExposureLevel.Standard)]
    [InlineData(ExposureLevel.Extended)]
    public async Task RealLoopbackHttpReceivesOnlyMaskedTextAndLedgerRefusalSendsNoBytes(ExposureLevel exposure)
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); listener.Start();
        try
        {
            var profile = new LlmProfileConfig
            {
                Type = "openai",
                Model = "synthetic",
                External = true,
                Exposure = exposure,
                AllowAttachmentUpload = true,
                BaseUrl = "http://127.0.0.1:" + ((System.Net.IPEndPoint)listener.LocalEndpoint).Port + "/v1",
                PseudonymizeAmounts = true,
                PseudonymizeDates = true
            };
            using var transport = new OpenAIClient(profile);
            string blocked = Scratch(); File.WriteAllText(blocked, "not a directory");
            using (var refused = new LlmRequestDispatcher(new OpenAIClient(profile), profile, audit: new PseudonymizationAuditStore(blocked)))
                await Assert.ThrowsAsync<DataEgressBlockedException>(() => refused.CompleteStructuredAsync(CloudRequestGuard.Probe(true), CloudRequestGuard.ProbeSchema));
            Assert.False(listener.Pending());
            var capture = Task.Run(async () =>
            {
                using var socket = await listener.AcceptTcpClientAsync(); using var stream = socket.GetStream();
                var header = new System.Text.StringBuilder(); var one = new byte[1];
                while (!header.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
                { Assert.True(header.Length < 65536); Assert.Equal(1, await stream.ReadAsync(one, 0, 1)); header.Append((char)one[0]); }
                int length = int.Parse(header.ToString().Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries)
                    .Single(l => l.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)).Substring(15).Trim(), System.Globalization.CultureInfo.InvariantCulture);
                var bytes = new byte[length];
                for (int offset = 0; offset < length;)
                { int n = await stream.ReadAsync(bytes, offset, length - offset); Assert.True(n > 0); offset += n; }
                byte[] response = System.Text.Encoding.UTF8.GetBytes("{\"choices\":[{\"message\":{\"content\":\"{\\\"name\\\":\\\"[PERSONA_1]\\\"}\"},\"finish_reason\":\"stop\"}]}");
                byte[] headers = System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: " + response.Length + "\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(headers, 0, headers.Length); await stream.WriteAsync(response, 0, response.Length);
                return System.Text.Encoding.UTF8.GetString(bytes);
            });
            using var dispatch = new LlmRequestDispatcher(transport, profile, entities: _ =>
                Task.FromResult<IReadOnlyList<PrivacyEntity>>(new[] { new PrivacyEntity { Value = "Anna Bianchi" } }), audit: TestPrivacyAudit.Store);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            string answer = await dispatch.CompleteStructuredAsync(CloudRequestGuard.Probe(true), CloudRequestGuard.ProbeSchema, deadline.Token);
            Assert.Contains("[PERSONA_1]", answer);
            Assert.Same(capture, await Task.WhenAny(capture, Task.Delay(10000)));
            string sent = await capture;
            foreach (var original in new[] { "Anna Bianchi", "anna@example.invalid", "1.250,00 EUR", "05/11/2026" }) Assert.DoesNotContain(original, sent);
            Assert.Contains("numero della prova", sent);
        }
        finally { listener.Stop(); }
    }

    [Theory]
    [InlineData("FULLNAME", "PERSONA")]
    [InlineData("ORG", "AZIENDA")]
    [InlineData("CITY", "INDIRIZZO")]
    [InlineData("LICENSEPLATE", "TARGA")]
    [InlineData("ID_DOC", "DOCUMENTO")]
    [InlineData("DOCID", "ATTO")]
    [InlineData("AGE", "ETA")]
    public void NerLabelsMapToCatalogCategories(string label, string category) =>
        Assert.Equal(category, PseudonymizationCatalog.Load().CategoryOfNerLabel(label));

    [Theory]
    [InlineData("La targa è stata sostituita.")]
    [InlineData("Codice articolo AB123CD a magazzino.")]
    [InlineData("Il foglio 12 è in archivio.")]
    [InlineData("Il rapporto 2026/11 è in bozza.")]
    [InlineData("Ha 16 GB di memoria.")]
    [InlineData("Garanzia estesa per tutti.")]
    public void NewCategoriesLeaveLookalikesAlone(string input)
    {
        var mask = new Pseudonymizer();
        Assert.Equal(input, mask.Mask(new[] { ChatMessage.User(input) })[0].Content);
    }
}
