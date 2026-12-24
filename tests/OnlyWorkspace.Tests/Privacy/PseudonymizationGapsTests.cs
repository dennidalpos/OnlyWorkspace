using OnlyWorkspace.Core.Models;
using OnlyWorkspace.Core.Privacy;

namespace OnlyWorkspace.Tests;

/// <summary>
/// #52 (audit 5/12/2026 on 92c2065): every string proven to leave unmasked, now masked by catalog 10. Synthetic data only.
/// </summary>
public sealed class PseudonymizationGapsTests
{
    private const string Nbsp = " ", Narrow = " ", Figure = " ";

    private static string Mask(string text, IEnumerable<PrivacyEntity>? entities = null, INerRecognizer? recognizer = null, bool dates = true) =>
        new Pseudonymizer(entities, maskAmounts: true, maskDates: dates, recognizer: recognizer).Mask(new[] { ChatMessage.User(text) })[0].Content;

    private static void AssertHidden(string masked, params string[] values)
    {
        foreach (string value in values) Assert.DoesNotContain(value, masked, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Codice [RSSMRA80A01H501U] in allegato", "RSSMRA80A01H501U")]
    [InlineData("Conto [IT60X0542811101000000123456] intestato", "IT60X0542811101000000123456")]
    [InlineData("Auto targa [AB123CD] ferma", "AB123CD")]
    public void DataInCapitalsBetweenBrackets_IsNotProtected(string text, string value) => AssertHidden(Mask(text), value);

    [Fact]
    public void ProductReferences_StayAsTheyAre()
    {
        string masked = Mask("Vedi [M1], [W2] e [FATTO_3]: tutto confermato.");
        Assert.Contains("[M1]", masked); Assert.Contains("[W2]", masked); Assert.Contains("[FATTO_3]", masked);
    }

    public static IEnumerable<object[]> OddSpaces()
    {
        foreach (string space in new[] { Nbsp, Narrow, Figure })
        {
            yield return new object[] { "Totale €" + space + "1.234,56 da pagare", "1.234,56" };
            yield return new object[] { "Chiama il 333" + space + "1234567 domani", "1234567" };
            yield return new object[] { "IBAN IT60" + space + "X054" + space + "2811" + space + "1010" + space + "0000" + space + "0123" + space + "456 grazie", "0123" + space + "456" };
            yield return new object[] { "Abito in Via" + space + "Roma" + space + "12, ciao", "Roma" + space + "12" };
        }
    }

    [Theory]
    [MemberData(nameof(OddSpaces))]
    public void NonBreakingSpaces_DoNotHideData(string text, string value) => AssertHidden(Mask(text), value);

    [Fact]
    public void KnownContact_WrittenWithANonBreakingSpace_IsMasked()
    {
        string masked = Mask("Ha scritto Mario" + Nbsp + "Rossi ieri", new[] { new PrivacyEntity { Category = "PERSONA", Value = "Mario Rossi" } });
        AssertHidden(masked, "Mario" + Nbsp + "Rossi");
        Assert.Contains("[PERSONA_1]", masked);
    }

    [Theory]
    [InlineData("333/1234567")]
    [InlineData("02/12345678")]
    [InlineData("(02) 1234 5678")]
    [InlineData("(+39) 333 1234567")]
    [InlineData("333 12 34 567")]
    [InlineData("02 12 34 56 78")]
    [InlineData("333 123 45 67")]
    [InlineData("+44 20 7946 0958")]
    [InlineData("+33 1 23 45 67 89")]
    [InlineData("+49 30 12345678")]
    [InlineData("+41 44 123 45 67")]
    [InlineData("0041 44 123 45 67")]
    [InlineData("800 123 456")]
    [InlineData("803.123.456")]
    [InlineData("Tel_3331234567")]
    public void PhoneLayouts_AreMasked(string phone)
    {
        string masked = Mask("Recapito: " + phone + " (ore ufficio).");
        string digits = new(phone.Where(char.IsDigit).ToArray());
        Assert.DoesNotContain(digits.Substring(digits.Length - 4), masked);
        Assert.Contains("[TEL_", masked);
    }

    [Theory]
    [InlineData("it60x0542811101000000123456")]
    [InlineData("IT60-X054-2811-1010-0000-0123-456")]
    [InlineData("IT60  X0542 811101 000000 123456")]
    [InlineData("it60 x054 2811 1010 0000 0123 456")]
    [InlineData("IBAN_IT60X0542811101000000123456.pdf")]
    public void IbanForms_AreMaskedWhole(string iban)
    {
        string masked = Mask("Bonifico su " + iban + " entro venerdì.");
        AssertHidden(masked, "0542", "123456", "0123");
        Assert.Contains("[IBAN_", masked);
        Assert.DoesNotContain("[TEL_", masked);
    }

    [Theory]
    [InlineData("RSSMRA80A01H50MU")]
    [InlineData("RSSMRA8LA01H501U")]
    [InlineData("RSS MRA 80A01 H501U")]
    [InlineData("rss-mra-80a01-h501u")]
    [InlineData("CI_RSSMRA80A01H501U.pdf")]
    public void TaxCodeForms_AreMasked(string code)
    {
        string masked = Mask("Codice fiscale " + code + " del cliente.");
        AssertHidden(masked, "RSS", "H50");
        Assert.Contains("[CF_", masked);
    }

    [Theory]
    [InlineData("P.IVA 01234 567 897", "567")]
    [InlineData("partita IVA IT 012 345 678 97", "678")]
    [InlineData("VAT DE123456789", "123456789")]
    [InlineData("UID ATU12345678", "12345678")]
    [InlineData("IVA svizzera CHE-123.456.789", "456")]
    [InlineData("P.IVA_01234567897.pdf", "01234567897")]
    public void VatForms_AreMasked(string text, string value)
    {
        string masked = Mask(text + " registrata.");
        AssertHidden(masked, value);
        Assert.Contains("[PIVA_", masked);
    }

    [Theory]
    [InlineData("4111 1111 1111 1111")]
    [InlineData("5500-0000-0000-0004")]
    [InlineData("378282246310005")]
    public void PaymentCards_PassingLuhn_AreMasked(string card)
    {
        string masked = Mask("Carta " + card + " in scadenza.");
        AssertHidden(masked, card.Substring(card.Length - 4));
        Assert.Contains("[CARTA_", masked);
    }

    [Theory]
    [InlineData("CHF 1'250.50", "250")]
    [InlineData("Fr. 300", "300")]
    [InlineData("250 CHF", "250")]
    [InlineData("€ -50,00", "50,00")]
    [InlineData("€ 1 234,56", "234,56")]
    [InlineData("1 234,56 €", "234,56")]
    [InlineData("€ 1 234,56", "234,56")]
    public void AmountForms_AreMasked(string amount, string value)
    {
        string masked = Mask("Importo " + amount + " saldato.");
        AssertHidden(masked, value);
        Assert.Contains("[IMPORTO_", masked);
    }

    [Theory]
    [InlineData("Ordine 4111 1111 1111 1112 spedito")]  // fails Luhn
    [InlineData("Versione 1.2.3 del 2026")]
    [InlineData("Consegna il 05.12.2026 alle 10")]       // a date is never a phone number
    [InlineData("Codice ab12 la casa e bella")]          // never an IBAN
    [InlineData("Tracking 3401234567890 in consegna.")]  // 13 digits: not an Italian phone number
    public void Decoys_StayReadable(string text) => Assert.Equal(text, Mask(text, dates: false));

    [Fact]
    public void LooseIban_NeedsAKnownCountry_AndNeverSwallowsTheNextWord() =>
        Assert.Equal("Passaporto [DOCUMENTO_1] allegato.", Mask("Passaporto AX0000000 allegato."));

    // The model sees what the rule left out of its entity (#52): the rest is masked, not sent.
    [Theory]
    [InlineData("Abito in Via Roma 12 San Giovanni da anni.", "Via Roma 12 San Giovanni", "STREET", "San Giovanni")]
    [InlineData("Firmato Anna Maria Bianchi per conto suo.", "Anna Maria Bianchi", "FULLNAME", "Bianchi")]
    [InlineData("Ordine a Cantina Valdelsa di Rossi S.r.l. evaso.", "Cantina Valdelsa di Rossi S.r.l.", "ORG", "Cantina Valdelsa")]
    public void ModelEntity_CutByARule_KeepsTheRestMasked(string text, string entity, string label, string rest)
    {
        var entities = new[] { new PrivacyEntity { Category = "PERSONA", Value = "Anna Maria" } };
        string masked = Mask(text, entities, new LiteralRecognizer((entity, label)));
        AssertHidden(masked, rest);
    }

    [Theory]
    [InlineData("[Messaggio #1 - Sara Conti (01/12/2026 10:00)]:\nCiao, sono Sara Conti.", "Sara Conti")]
    [InlineData("Da: Rossi, Mario <mario.rossi@example.test>\nMario Rossi ha confermato.", "Mario Rossi")]
    [InlineData("Da: Rossi, Mario <mario.rossi@example.test>\nFirmato Rossi, Mario.", "Rossi, Mario")]
    [InlineData("From: \"Luca Verdi\" <luca@example.test>\nLuca Verdi chiede un preventivo.", "Luca Verdi")]
    [InlineData("Paolo Neri [mailto:paolo@example.test]\nscrive Paolo Neri.", "Paolo Neri")]
    [InlineData("Da: giulia bianchi <giulia@example.test>\nGiulia Bianchi ringrazia.", "Giulia Bianchi")]
    [InlineData("G. Esposito <g.esposito@example.test> ha scritto: G. Esposito approva.", "G. Esposito")]
    [InlineData("Marco Gallo </O=EXCHANGELABS/OU=EXCHANGE ADMINISTRATIVE GROUP (FYDIBOHF23SPDLT)/CN=RECIPIENTS/CN=0a1b2c3d-marco.gallo>\nMarco Gallo saluta.", "Marco Gallo")]
    public void SenderNameForms_AreMaskedEverywhere(string text, string name)
    {
        string masked = Mask(text);
        AssertHidden(masked, name);
        AssertHidden(masked, "marco.gallo");
    }

    [Fact]
    public void PeopleFromOutlook_AreMaskedInEveryOrder()
    {
        var entities = RequestNames.Entities(new[] { "Bianchi, Anna", "Ufficio Acquisti Spa" }, Array.Empty<string>()).ToList();
        string masked = Mask("Anna Bianchi e Bianchi Anna, per Ufficio Acquisti Spa.", entities);
        AssertHidden(masked, "Anna", "Bianchi", "Acquisti");
    }

    [Fact]
    public void SingleWordNames_AreMaskedInHeadersAndMarkers_ButCommonWordsStayInTheText()
    {
        // #74: «documento.pdf», «offerta.docx», a mailbox called «Info» and a first name alone used to hide the same words everywhere.
        var entities = RequestNames.Entities(new[] { "Info", "Mario" }, new[] { "documento.pdf", "offerta.docx" }).ToList();
        Assert.All(entities, e => Assert.True(e.HeaderOnly, e.Value));
        string text = "Da: Info\nA: Mario\nOggetto: richiesta\n[Allegato: documento.pdf]\nTesto.\n" +
            "[Email allegata: offerta.docx — non letta]\n--- Allegato: offerta.docx ---\n«documento.pdf»: contenuto non incluso.\n" +
            "Corpo: invio il documento e l'offerta firmata; per info chiedi a Mario.";
        var mask = new Pseudonymizer(entities, true, false);
        string masked = mask.Mask(new[] { ChatMessage.User(text) })[0].Content;
        Assert.DoesNotContain("Da: Info", masked);
        Assert.DoesNotContain("A: Mario", masked);
        Assert.Matches(@"\[Allegato: \[ALLEGATO_\d+\]\.pdf\]", masked);
        Assert.Matches(@"\[Email allegata: \[ALLEGATO_\d+\]\.docx — non letta\]", masked);
        Assert.Matches(@"--- Allegato: \[ALLEGATO_\d+\]\.docx ---", masked);
        Assert.Matches(@"«\[ALLEGATO_\d+\]\.pdf»", masked);
        Assert.EndsWith("Corpo: invio il documento e l'offerta firmata; per info chiedi a Mario.", masked);
        Assert.Equal(text, mask.Restore(masked));
    }

    [Theory]
    [InlineData("[Messaggio #2 - Mario (08/12/2026 10:15)]:\nCiao, ecco il preventivo.")]
    [InlineData("[3] Da: Mario <x> | Oggetto: preventivo | Ricevuta: oggi")]
    [InlineData("> From: Mario\n> Sent: Monday\n> To: Info")]
    [InlineData("**Da:** Mario\n**A:** Info")]
    [InlineData("Mittente: Mario\nDestinatari: Info")]
    [InlineData("[M1] [Email del 08/12/2026 10:15 da Mario — «preventivo»]")]
    public void SingleWordPeople_AreMaskedInEveryHeaderThePaneWrites(string header)
    {
        // Audit #80 (F1): the thread headers, the briefing list and quoted English headers carry names too.
        var entities = RequestNames.Entities(new[] { "Mario", "Info" }, Array.Empty<string>()).ToList();
        string masked = Mask(header + "\nPer info scrivi a Mario.", entities);
        string headers = masked.Substring(0, masked.LastIndexOf('\n'));
        Assert.DoesNotContain("Mario", headers);
        Assert.DoesNotContain(" Info", headers);
        Assert.EndsWith("\nPer info scrivi a Mario.", masked);
    }

    [Theory]
    [InlineData("Mario Rossi", "Mario Rossi")]
    [InlineData("Rossi, Mario", "Mario Rossi")]
    [InlineData("McKenzie", "McKenzie")]
    [InlineData("Ufficio2", "Ufficio2")]
    public void DistinctivePeople_StayMaskedEverywhere(string person, string inText)
    {
        var entities = RequestNames.Entities(new[] { person }, Array.Empty<string>()).ToList();
        Assert.Contains(entities, e => !e.HeaderOnly);
        AssertHidden(Mask("Da: " + person + "\nCorpo: risponde " + inText + " domani.", entities), inText);
    }

    [Theory]
    [InlineData("Fattura2024.pdf", "Fattura2024")]
    [InlineData("OffertaRossi.docx", "OffertaRossi")]
    [InlineData("offerta cliente.docx", "offerta cliente")]
    [InlineData("CI_RSSMRA80A01H501U.pdf", "RSSMRA80A01H501U")]
    public void DistinctiveFileNames_StayMaskedEverywhere(string file, string inText)
    {
        var entities = RequestNames.Entities(Array.Empty<string>(), new[] { file }).ToList();
        Assert.All(entities, e => Assert.False(e.HeaderOnly, e.Value));
        string text = "[Allegato: " + file + "]\nTesto.\nNel corpo: " + Path.GetFileNameWithoutExtension(file) + ".";
        AssertHidden(Mask(text, entities), inText);
    }

    [Theory]
    [InlineData("CI_RSSMRA80A01H501U.pdf", "[ALLEGATO_1].pdf")]
    [InlineData("Offerta Beta S.r.l. firmata.docx", "[ALLEGATO_1].docx")]
    [InlineData("CV.pdf", "[ALLEGATO_1]")]
    public void AttachmentNames_LeaveAsPlaceholders_AndComeBackInTheAnswer(string file, string expected)
    {
        var mask = new Pseudonymizer(RequestNames.Entities(Array.Empty<string>(), new[] { file }), true, true);
        string text = "[Allegato: " + file + "]\nTesto del documento.\n\n[Allegati non letti, contenuto non incluso: " + file + " (protetto)]";
        string masked = mask.Mask(new[] { ChatMessage.User(text) })[0].Content;
        Assert.Contains("[Allegato: " + expected + "]", masked);
        AssertHidden(masked, Path.GetFileNameWithoutExtension(file).Length >= 3 ? Path.GetFileNameWithoutExtension(file) : file);
        Assert.Equal(text, mask.Restore(masked));
        Assert.Equal(2, mask.Audit.Counts[PseudonymizationContext.AttachmentCategory]);
    }

    [Fact]
    public void MeetingOrganizer_IsMaskedEverywhere_AsAKnownPerson()
    {
        string calendar = new OnlyWorkspace.Core.Context.ContextBuilder().FormatCalendarContext(new[]
        {
            new AppointmentInfo { Subject = "Revisione contratto", Start = new DateTime(2026, 12, 9, 10, 0, 0), End = new DateTime(2026, 12, 9, 11, 0, 0), Organizer = "Fontana, Carla" },
            new AppointmentInfo { Subject = "Sopralluogo", Start = new DateTime(2026, 12, 10, 9, 0, 0), End = new DateTime(2026, 12, 10, 10, 0, 0), Organizer = "Studio Pellegrini" }
        }, 4000, out int included);
        Assert.Equal(2, included);
        var mask = new Pseudonymizer(maskAmounts: true, maskDates: false);
        string text = calendar + "Chiedi a Carla Fontana e a Fontana Carla; il cliente è Studio Pellegrini.";
        string masked = mask.Mask(new[] { ChatMessage.User(text) })[0].Content;
        AssertHidden(masked, "Fontana", "Carla", "Pellegrini");
        Assert.Contains("Organizzatore: [PERSONA_", masked);
        Assert.Contains("Organizzatore: [AZIENDA_", masked);
        Assert.Equal(text, mask.Restore(masked));
    }

    [Fact]
    public void NestedAttachmentNames_InAnAttachedEmail_AreMaskedEverywhere()
    {
        // As the attachment reader writes an attached .msg: its own name, then the names of the files inside it.
        var mask = new Pseudonymizer(RequestNames.Entities(Array.Empty<string>(), new[] { "Pratica.msg" }), true, false);
        string text = "[Allegato: Pratica.msg]\n[Email allegata: Pratica Ferri 2026.msg]\nVedi la perizia.\n" +
            "[Allegato: Perizia Galli Tommaso.pdf]\nContenuto della perizia.\n" +
            "[Allegato: Contratto Neri Sara.docx — non letto: troppo grande]\n[Email allegata: Sollecito Bruni Elena.msg — non letta]\n" +
            "[Email allegata: allegato]\n\n--- Allegato: Verbale Costa Ivo.pdf ---\nTesto archiviato.\n" +
            "Nel testo: Perizia Galli Tommaso, Contratto Neri Sara, Sollecito Bruni Elena, Verbale Costa Ivo, Pratica Ferri 2026, un allegato.";
        string masked = mask.Mask(new[] { ChatMessage.User(text) })[0].Content;
        AssertHidden(masked, "Galli", "Neri Sara", "Bruni", "Costa Ivo", "Ferri");
        Assert.Contains("[Allegato: [ALLEGATO_", masked);
        Assert.Matches(@"\[Allegato: \[ALLEGATO_\d+\]\.pdf\]", masked);
        Assert.Matches(@"\[Allegato: \[ALLEGATO_\d+\]\.docx — non letto: troppo grande\]", masked);
        Assert.Matches(@"--- Allegato: \[ALLEGATO_\d+\]\.pdf ---", masked);
        Assert.Contains("[Email allegata: allegato]", masked);
        Assert.EndsWith("un allegato.", masked);
        Assert.Equal(text, mask.Restore(masked));
    }

    [Fact]
    public void ManualMask_IgnoresCaseAndSpacing()
    {
        var mask = new Pseudonymizer();
        var masked = mask.Mask(new[] { ChatMessage.User("[Allegato: a.txt]\nFornitore Zeta  Consulting e ZETA CONSULTING.") });
        var edited = mask.ApplyManualEdits(masked, null, new[] { "zeta consulting" });
        AssertHidden(edited[0].Content, "Zeta", "ZETA");
        Assert.Equal("[Allegato: a.txt]\nFornitore Zeta  Consulting e ZETA CONSULTING.", mask.Restore(edited[0].Content));
    }

    [Fact]
    public void ManualMask_ValueNotInTheText_BlocksTheRequest()
    {
        var mask = new Pseudonymizer();
        var masked = mask.Mask(new[] { ChatMessage.User("[Allegato: a.txt]\nFornitore Zeta Consulting.") });
        Assert.Throws<DataEgressBlockedException>(() => mask.ApplyManualEdits(masked, null, new[] { "Zeta Consultingg" }));
    }

    [Theory]
    [InlineData("Zeta Consulting", "Consulting")]
    [InlineData("zeta consulting", "Zeta Consulting")]
    public void ManualMask_ValueCoveredByAnotherValue_IsNotReportedMissing(string first, string second)
    {
        var mask = new Pseudonymizer();
        var masked = mask.Mask(new[] { ChatMessage.User("[Allegato: a.txt]\nFornitore Zeta Consulting.") });
        var edited = mask.ApplyManualEdits(masked, null, new[] { first, second });
        AssertHidden(edited[0].Content, "Zeta", "Consulting");
        Assert.Equal("[Allegato: a.txt]\nFornitore Zeta Consulting.", mask.Restore(edited[0].Content));
    }

    [Fact]
    public void ManualMask_ValueOfInvisibleSpacesOnly_IsIgnored()
    {
        var mask = new Pseudonymizer();
        var masked = mask.Mask(new[] { ChatMessage.User("[Allegato: a.txt]\nFornitore Zeta Consulting.") });
        var edited = mask.ApplyManualEdits(masked, null, new[] { "​​" });
        Assert.Same(masked, edited);
    }

    [Fact]
    public void LocalRecognition_IsPartOfConsentAndConversationPolicy()
    {
        var on = new LlmProfileConfig { Id = "c", Type = "openai", Model = "m", BaseUrl = "https://api.example.test/v1", External = true, Exposure = ExposureLevel.Standard, LocalRecognition = true };
        var off = new LlmProfileConfig { Id = "c", Type = "openai", Model = "m", BaseUrl = "https://api.example.test/v1", External = true, Exposure = ExposureLevel.Standard, LocalRecognition = false };
        Assert.NotEqual(DataEgress.AuthorizationPolicyKey(on), DataEgress.AuthorizationPolicyKey(off));
        Assert.NotEqual(ConversationPolicy.Key(on), ConversationPolicy.Key(off));
    }

    [Fact]
    public void Catalog_IsRevisionTen()
    {
        Assert.Equal("10", PseudonymizationCatalog.CurrentRevision);
        Assert.Contains(PseudonymizationCatalog.Load().Patterns, p => p.Check == "luhn");
    }

    private sealed class LiteralRecognizer : INerRecognizer
    {
        private readonly (string Value, string Label)[] _entities;
        public LiteralRecognizer(params (string Value, string Label)[] entities) => _entities = entities;
        public string ModelRevision => "synthetic-52";
        public IReadOnlyList<NerSpan> Recognize(string block, TimeSpan budget, CancellationToken token)
        {
            var spans = new List<NerSpan>();
            foreach (var (value, label) in _entities)
                for (int i = block.IndexOf(value, StringComparison.Ordinal); i >= 0; i = block.IndexOf(value, i + 1, StringComparison.Ordinal))
                    spans.Add(new NerSpan { Start = i, Length = value.Length, Label = label });
            return spans;
        }
    }
}
