using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pms.Application.Security;
using Pms.Contracts.Common;
using Pms.Contracts.Guests;
using Pms.Domain.Common;
using Pms.IntegrationTests.Infrastructure;
using Shouldly;

namespace Pms.IntegrationTests;

/// <summary>
/// Phase 3: guest profiles through the API against PostgreSQL. Tests that create guests work in the second property, so the
/// demo duplicate pairs in the main property stay exactly as seeded.
/// </summary>
[Collection(PmsCollection.Name)]
public sealed class GuestsApiTests(PmsAppFixture app)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static string Tag() => Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    /// <summary>A tiny but real PNG (signature + IHDR), enough for the content sniffer.</summary>
    private static readonly byte[] Png =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
        0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01, 0x08, 0x06, 0x00, 0x00, 0x00, 0x1F, 0x15, 0xC4, 0x89,
        .. "PMS-TEST-SCAN-MARKER"u8.ToArray(),
    ];

    private Task<HttpClient> Admin(Guid? property = null) =>
        app.SignedInAsync(PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword, property ?? app.OtherPropertyId);

    private async Task<HttpClient> As(string role, Guid? property = null)
    {
        var p = property ?? app.OtherPropertyId;
        var user = await app.CreateUserAsync(role, [app.MainPropertyId, app.OtherPropertyId]);
        return await app.SignedInAsync(user.UserName, PmsAppFixture.DefaultPassword, p);
    }

    private static async Task<T> OkAsync<T>(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        response.StatusCode.ShouldBe(expected, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
    }

    private static async Task<Guid> CreateGuestAsync(HttpClient client, string first, string last, string? email = null, string? phone = null,
        DateOnly? dob = null, string? nationality = "MY")
    {
        var result = await OkAsync<GuestSaveResult>(await client.PostAsJsonAsync("/api/v1/guests", new GuestRequest
        {
            FirstName = first, LastName = last, Email = email, DateOfBirth = dob, NationalityCode = nationality,
            Phones = phone is null ? [] : [new PhoneDto(PhoneType.Mobile, phone, true)],
            NoContactDetails = email is null && phone is null,
        }, Ct), HttpStatusCode.Created);
        return result.Id;
    }

    private static MultipartFormDataContent DocumentForm(string? number, IdentityDocumentType type = IdentityDocumentType.Passport, string country = "MY",
        byte[]? image = null, uint version = 0)
    {
        var form = new MultipartFormDataContent
        {
            { new StringContent(type.ToString()), "Type" },
            { new StringContent(country), "IssuingCountryCode" },
            { new StringContent(version.ToString()), "Version" },
            { new StringContent("2031-01-31"), "ExpiryDate" },
        };
        if (number is not null) form.Add(new StringContent(number), "Number");
        if (image is not null)
        {
            var file = new ByteArrayContent(image);
            file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            form.Add(file, "Image", "scan.bin");
        }
        return form;
    }

    private static async Task<IdentityDocumentItem> AddDocumentAsync(HttpClient client, Guid guestId, string number, byte[]? image = null) =>
        await OkAsync<IdentityDocumentItem>(await client.PostAsync($"/api/v1/guests/{guestId}/documents", DocumentForm(number, image: image), Ct),
            HttpStatusCode.Created);

    private async Task<T> ScalarAsync<T>(string sql, params (string Name, object Value)[] parameters)
    {
        await using var conn = new NpgsqlConnection(app.ConnectionString);
        await conn.OpenAsync(Ct);
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value);
        return (T)(await cmd.ExecuteScalarAsync(Ct))!;
    }

    // ---------- Identity documents: encryption, masking, audit ----------

    [Fact]
    public async Task Document_numbers_and_scans_are_encrypted_at_rest_and_never_reach_the_audit_log()
    {
        var client = await Admin();
        var guestId = await CreateGuestAsync(client, "Iris", $"Enc{Tag()}", email: $"iris.{Tag()}@example.com");
        var number = $"Q{Random.Shared.Next(10_000_000, 99_999_999)}";

        var doc = await AddDocumentAsync(client, guestId, number, Png);
        doc.MaskedNumber.ShouldBe(GuestMaskOf(number));
        doc.HasImage.ShouldBeTrue();
        doc.ImageContentType.ShouldBe("image/png");

        // The row holds ciphertext and a keyed hash, never the number.
        var cipher = await ScalarAsync<byte[]>("SELECT number_ciphertext FROM guest_identity_documents WHERE id = @id", ("id", doc.Id));
        cipher.Length.ShouldBeGreaterThan(number.Length);
        Encoding.UTF8.GetString(cipher).ShouldNotContain(number);
        Convert.ToHexString(cipher).ShouldNotContain(Convert.ToHexString(Encoding.UTF8.GetBytes(number)));
        var plainAnywhere = await ScalarAsync<long>(
            "SELECT count(*) FROM guest_identity_documents d WHERE d.id = @id AND (d.masked_number LIKE @n OR d.number_hash LIKE @n OR coalesce(d.image_blob_name,'') LIKE @n)",
            ("id", doc.Id), ("n", $"%{number}%"));
        plainAnywhere.ShouldBe(0);

        // No audit row (insert, reveal or otherwise) carries the plain number or the ciphertext columns.
        var reveal = await OkAsync<RevealedDocumentNumber>(await client.GetAsync($"/api/v1/guests/{guestId}/documents/{doc.Id}/number", Ct));
        reveal.Number.ShouldBe(number);
        var leaked = await ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE coalesce(old_values::text,'') || coalesce(new_values::text,'') LIKE @n", ("n", $"%{number}%"));
        leaked.ShouldBe(0);
        var insert = await ScalarAsync<string>(
            "SELECT new_values::text FROM audit_logs WHERE entity_name = 'GuestIdentityDocument' AND entity_id = @id AND action = 'Create'", ("id", doc.Id.ToString()));
        insert.ShouldNotContain("NumberCiphertext");
        insert.ShouldNotContain("NumberHash");
        insert.ShouldNotContain("ImageWrappedKey");

        // The scan file on disk is ciphertext too.
        var files = Directory.GetFiles(app.IdDocumentsPath, "*.bin", SearchOption.AllDirectories);
        files.ShouldNotBeEmpty();
        foreach (var f in files)
        {
            var bytes = await File.ReadAllBytesAsync(f, Ct);
            Encoding.ASCII.GetString(bytes).ShouldNotContain("PMS-TEST-SCAN-MARKER");
        }

        // ...and comes back decrypted, uncached, for someone allowed to see it.
        var image = await client.GetAsync($"/api/v1/guests/{guestId}/documents/{doc.Id}/image", Ct);
        image.StatusCode.ShouldBe(HttpStatusCode.OK);
        image.Content.Headers.ContentType!.MediaType.ShouldBe("image/png");
        image.Headers.CacheControl!.NoStore.ShouldBeTrue();
        (await image.Content.ReadAsByteArrayAsync(Ct)).ShouldBe(Png);
    }

    private static string GuestMaskOf(string number) => Pms.Domain.Guests.GuestMatching.Mask(number);

    [Fact]
    public async Task Lists_never_carry_document_numbers_and_search_by_number_uses_the_hash()
    {
        var client = await Admin();
        var last = $"Hash{Tag()}";
        var guestId = await CreateGuestAsync(client, "Omar", last, phone: "+60 19-555 0101");
        var number = $"K{Random.Shared.Next(10_000_000, 99_999_999)}";
        await AddDocumentAsync(client, guestId, number);

        var list = await client.GetStringAsync($"/api/v1/guests?search={last}", Ct);
        list.ShouldContain(last);
        list.ShouldNotContain(number);
        var docs = await client.GetStringAsync($"/api/v1/guests/{guestId}/documents", Ct);
        docs.ShouldNotContain(number);

        // Spaces, dashes and case do not matter; the number never goes in a URL.
        var spaced = $"{number[..1].ToLowerInvariant()}-{number[1..5]} {number[5..]}";
        var found = await OkAsync<List<GuestListItem>>(await client.PostAsJsonAsync("/api/v1/guests/find-by-document", new FindByDocumentRequest(spaced), Ct));
        found.Select(g => g.Id).ShouldBe([guestId]);
    }

    [Fact]
    public async Task Revealing_a_number_needs_identity_read_and_is_audited_as_a_sensitive_read()
    {
        var admin = await Admin();
        var guestId = await CreateGuestAsync(admin, "Lena", $"Rev{Tag()}", email: $"lena.{Tag()}@example.com");
        var doc = await AddDocumentAsync(admin, guestId, $"R{Random.Shared.Next(10_000_000, 99_999_999)}", Png);

        var accounting = await As(SystemRoles.Accounting); // guests.read, not guests.identity.read
        (await accounting.GetAsync($"/api/v1/guests/{guestId}/documents", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await accounting.GetAsync($"/api/v1/guests/{guestId}/documents/{doc.Id}/number", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await accounting.GetAsync($"/api/v1/guests/{guestId}/documents/{doc.Id}/image", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var frontOffice = await As(SystemRoles.FrontOffice);
        (await frontOffice.GetAsync($"/api/v1/guests/{guestId}/documents/{doc.Id}/number", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await frontOffice.GetAsync($"/api/v1/guests/{guestId}/documents/{doc.Id}/image?download=true", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var sensitive = await ScalarAsync<long>(
            "SELECT count(*) FROM audit_logs WHERE entity_name = 'GuestIdentityDocument' AND entity_id = @id AND action = 'SensitiveRead'",
            ("id", doc.Id.ToString()));
        sensitive.ShouldBe(2);
    }

    [Fact]
    public async Task A_scan_that_is_not_a_jpeg_png_or_pdf_is_rejected()
    {
        var client = await Admin();
        var guestId = await CreateGuestAsync(client, "Ravi", $"Up{Tag()}", phone: "+60 17-222 3344");
        var svg = "<svg xmlns='http://www.w3.org/2000/svg'><script>alert(1)</script></svg>"u8.ToArray();
        var response = await client.PostAsync($"/api/v1/guests/{guestId}/documents", DocumentForm($"S{Random.Shared.Next(10_000_000, 99_999_999)}", image: svg), Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync(Ct)).ShouldContain("Image");
    }

    [Fact]
    public async Task The_same_document_cannot_be_added_twice_to_one_guest()
    {
        var client = await Admin();
        var guestId = await CreateGuestAsync(client, "Mia", $"Twice{Tag()}", phone: "+60 11-333 4455");
        var number = $"T{Random.Shared.Next(10_000_000, 99_999_999)}";
        await AddDocumentAsync(client, guestId, number);
        var again = await client.PostAsync($"/api/v1/guests/{guestId}/documents", DocumentForm(number.ToLowerInvariant()), Ct);
        again.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    // ---------- Guests ----------

    [Fact]
    public async Task A_guest_needs_contact_details_unless_flagged_and_errors_use_flat_field_names()
    {
        var client = await Admin();
        var response = await client.PostAsJsonAsync("/api/v1/guests", new GuestRequest { FirstName = "No", LastName = "Contact", NationalityCode = "XX" }, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var body = await response.Content.ReadAsStringAsync(Ct);
        body.ShouldContain("\"nationalityCode\"", Case.Insensitive);
        body.ShouldNotContain("Data.");

        var walkIn = await client.PostAsJsonAsync("/api/v1/guests", new GuestRequest { FirstName = "Walk", LastName = $"In{Tag()}", NoContactDetails = true }, Ct);
        walkIn.StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Creating_a_likely_duplicate_warns_but_never_blocks()
    {
        var client = await Admin();
        var email = $"dup.{Tag()}@gmail.com";
        var last = $"Warn{Tag()}";
        var first = await CreateGuestAsync(client, "Nadia", last, email: email);
        var second = await OkAsync<GuestSaveResult>(await client.PostAsJsonAsync("/api/v1/guests", new GuestRequest
        {
            FirstName = "Nadia", LastName = last, Email = email.Replace("dup.", "d.u.p.", StringComparison.Ordinal),
        }, Ct), HttpStatusCode.Created);
        second.Id.ShouldNotBe(first);
        var match = second.PossibleDuplicates.ShouldHaveSingleItem();
        match.GuestId.ShouldBe(first);
        match.Rules.ShouldContain(DuplicateRule.Email);
        match.Rules.ShouldContain(DuplicateRule.NameOnly);
        match.Score.ShouldBe(55);
    }

    [Fact]
    public async Task Guests_are_isolated_by_property()
    {
        var client = await Admin(app.OtherPropertyId);
        var guestId = await CreateGuestAsync(client, "Iso", $"Lated{Tag()}", phone: "+60 12-000 1111");
        var main = await Admin(app.MainPropertyId);
        (await main.GetAsync($"/api/v1/guests/{guestId}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    // ---------- Duplicates and merge ----------

    [Fact]
    public async Task The_duplicate_queue_finds_the_seeded_pairs_with_their_scores()
    {
        var client = await Admin(app.MainPropertyId);
        var pairs = await client.GetFromJsonAsync<PagedResponse<DuplicatePairItem>>("/api/v1/guests/duplicates?pageSize=100", Ct);

        DuplicatePairItem Pair(string a, string b) => pairs!.Items.Single(p =>
            (p.GuestA.FullName.Contains(a) && p.GuestB.FullName.Contains(b)) || (p.GuestA.FullName.Contains(b) && p.GuestB.FullName.Contains(a)));

        var emma = Pair("Emma Wilson", "Emma Wilson-Hart");
        emma.Score.ShouldBe(70);
        emma.Rules.ShouldBe([DuplicateRule.IdDocument]);
        emma.Band.ShouldBe(DuplicateBand.Likely);

        var hiroshi = Pair("Hiroshi Sato", "Hiroshi Satō");
        hiroshi.Score.ShouldBe(50);
        hiroshi.Rules.ShouldBe([DuplicateRule.NameAndDateOfBirth]);

        var aisha = Pair("Aisyah Rahman", "Aisha Rahman");
        aisha.Score.ShouldBe(40);
        aisha.Rules.ShouldBe([DuplicateRule.Email]);

        pairs!.Items.Select(p => p.Score).ShouldBeInOrder(SortDirection.Descending);
        (await client.GetFromJsonAsync<PagedResponse<DuplicatePairItem>>("/api/v1/guests/duplicates?minScore=70&pageSize=100", Ct))!
            .Items.ShouldAllBe(p => p.Score >= 70);
    }

    [Fact]
    public async Task A_dismissed_pair_leaves_the_queue_and_merge_needs_the_merge_permission()
    {
        var client = await Admin();
        var last = $"Pair{Tag()}";
        var dob = new DateOnly(1990, 5, 6);
        var a = await CreateGuestAsync(client, "Dina", last, dob: dob, phone: "+60 13-111 2222");
        var b = await CreateGuestAsync(client, "Dina", last, dob: dob, phone: "+60 13-999 8888");

        var queue = await client.GetFromJsonAsync<PagedResponse<DuplicatePairItem>>($"/api/v1/guests/duplicates?pageSize=100", Ct);
        queue!.Items.ShouldContain(p => (p.GuestA.Id == a && p.GuestB.Id == b) || (p.GuestA.Id == b && p.GuestB.Id == a));

        var frontOffice = await As(SystemRoles.FrontOffice);
        (await frontOffice.GetAsync("/api/v1/guests/duplicates", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await frontOffice.PostAsJsonAsync($"/api/v1/guests/{a}/merge", new MergeGuestsRequest(b, [], 0, 0), Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        (await client.PostAsJsonAsync("/api/v1/guests/duplicates/dismiss", new DismissDuplicateRequest(b, a), Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        queue = await client.GetFromJsonAsync<PagedResponse<DuplicatePairItem>>($"/api/v1/guests/duplicates?pageSize=100", Ct);
        queue!.Items.ShouldNotContain(p => (p.GuestA.Id == a && p.GuestB.Id == b) || (p.GuestA.Id == b && p.GuestB.Id == a));
        // Dismissing again is harmless.
        (await client.PostAsJsonAsync("/api/v1/guests/duplicates/dismiss", new DismissDuplicateRequest(a, b), Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Merging_moves_every_child_record_and_is_audited()
    {
        var client = await Admin();
        var last = $"Merge{Tag()}";
        var survivor = await CreateGuestAsync(client, "Sara", last, email: $"sara.{Tag()}@example.com", nationality: null);
        var merged = await CreateGuestAsync(client, "Sarah", last, email: $"sarah.{Tag()}@example.com", phone: "+60 16-777 8899", dob: new DateOnly(1988, 2, 3));

        // Children on the profile that will be merged away.
        var number = $"M{Random.Shared.Next(10_000_000, 99_999_999)}";
        var doc = await AddDocumentAsync(client, merged, number, Png);
        (await client.PostAsJsonAsync($"/api/v1/guests/{merged}/preferences", new PreferenceRequest(PreferenceCategory.Pillow, "Feather-free"), Ct)).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync($"/api/v1/guests/{survivor}/preferences", new PreferenceRequest(PreferenceCategory.Pillow, "Feather-free"), Ct)).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync($"/api/v1/guests/{merged}/communications",
            new CommunicationRequest(CommunicationChannel.WhatsApp, CommunicationDirection.Inbound, "Late arrival", "Arriving 11pm"), Ct)).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync($"/api/v1/guests/{merged}/loyalty-notes", new LoyaltyNoteRequest("Prefers quiet rooms"), Ct)).EnsureSuccessStatusCode();
        var mergedDetail = await client.GetFromJsonAsync<GuestDetail>($"/api/v1/guests/{merged}", Ct);
        (await client.PutAsJsonAsync($"/api/v1/guests/{merged}/loyalty", new LoyaltyRequest(LoyaltyTier.Gold, "LOY-1", 1200, mergedDetail!.Version), Ct)).EnsureSuccessStatusCode();

        var s = await client.GetFromJsonAsync<GuestDetail>($"/api/v1/guests/{survivor}", Ct);
        var m = await client.GetFromJsonAsync<GuestDetail>($"/api/v1/guests/{merged}", Ct);

        // A stale version is refused.
        (await client.PostAsJsonAsync($"/api/v1/guests/{survivor}/merge", new MergeGuestsRequest(merged, [], s!.Version, m!.Version - 1), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var result = await OkAsync<MergeGuestsResult>(await client.PostAsJsonAsync($"/api/v1/guests/{survivor}/merge",
            new MergeGuestsRequest(merged, [MergeField.DateOfBirth], s.Version, m.Version), Ct));
        result.DocumentsMoved.ShouldBe(1);
        result.PreferencesMoved.ShouldBe(1); // moved, then retired: the survivor already had it
        result.CommunicationsMoved.ShouldBe(1);
        result.LoyaltyNotesMoved.ShouldBe(1);
        result.PhonesAdded.ShouldBe(1);

        var after = await client.GetFromJsonAsync<GuestDetail>($"/api/v1/guests/{survivor}", Ct);
        after!.DateOfBirth.ShouldBe(new DateOnly(1988, 2, 3)); // picked from the merged profile
        after.FirstName.ShouldBe("Sara");                       // survivor's value kept
        after.NationalityCode.ShouldBeNull();                   // not picked, so the survivor's (empty) value stays
        after.LoyaltyTier.ShouldBe(LoyaltyTier.Gold);
        after.LoyaltyPoints.ShouldBe(1200);
        after.Phones.ShouldContain(p => p.Number == "+60 16-777 8899");

        var gone = await client.GetFromJsonAsync<GuestDetail>($"/api/v1/guests/{merged}", Ct);
        gone!.IsActive.ShouldBeFalse();
        gone.MergedIntoGuestId.ShouldBe(survivor);

        (await client.GetFromJsonAsync<List<IdentityDocumentItem>>($"/api/v1/guests/{survivor}/documents", Ct))!.ShouldContain(d => d.Id == doc.Id);
        (await client.GetFromJsonAsync<List<IdentityDocumentItem>>($"/api/v1/guests/{merged}/documents", Ct))!.ShouldBeEmpty();
        (await client.GetFromJsonAsync<PagedResponse<CommunicationItem>>($"/api/v1/guests/{survivor}/communications", Ct))!.Items.ShouldContain(c => c.Subject == "Late arrival");
        (await client.GetFromJsonAsync<List<LoyaltyNoteItem>>($"/api/v1/guests/{survivor}/loyalty-notes", Ct))!.ShouldContain(n => n.Text == "Prefers quiet rooms");
        var survivorPrefs = await client.GetFromJsonAsync<List<PreferenceItem>>($"/api/v1/guests/{survivor}/preferences", Ct);
        survivorPrefs!.Count(p => p.IsActive && p.Value == "Feather-free").ShouldBe(1);

        // The moved scan still opens: its encryption is bound to the document, not the guest.
        (await client.GetAsync($"/api/v1/guests/{survivor}/documents/{doc.Id}/image", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Audited: one Merge row on the survivor, plus Update rows for every moved child and the merged guest.
        var mergeRows = await ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE entity_name = 'Guest' AND entity_id = @id AND action = 'Merge'",
            ("id", survivor.ToString()));
        mergeRows.ShouldBe(1);
        // The merged guest's own row records MergedIntoGuestId (deactivation is audited as a status change).
        var mergedRow = await ScalarAsync<long>(
            "SELECT count(*) FROM audit_logs WHERE entity_name = 'Guest' AND entity_id = @id AND action IN ('Update', 'StatusChange') AND new_values::text LIKE @s",
            ("id", merged.ToString()), ("s", $"%{survivor}%"));
        mergedRow.ShouldBe(1);
        var docMoved = await ScalarAsync<long>(
            "SELECT count(*) FROM audit_logs WHERE entity_name = 'GuestIdentityDocument' AND entity_id = @id AND action = 'Update' AND new_values::text LIKE @s",
            ("id", doc.Id.ToString()), ("s", $"%{survivor}%"));
        docMoved.ShouldBe(1);

        // A merged profile cannot be merged again (409: make changes on the survivor).
        (await client.PostAsJsonAsync($"/api/v1/guests/{survivor}/merge", new MergeGuestsRequest(merged, [], after.Version, gone.Version), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task A_guest_from_another_property_cannot_be_merged()
    {
        var side = await Admin(app.OtherPropertyId);
        var main = await Admin(app.MainPropertyId);
        var here = await CreateGuestAsync(side, "Cross", $"Prop{Tag()}", phone: "+60 12-404 0404");
        var there = await CreateGuestAsync(main, "Cross", $"Prop{Tag()}", phone: "+60 12-404 0405");
        var h = await side.GetFromJsonAsync<GuestDetail>($"/api/v1/guests/{here}", Ct);
        (await side.PostAsJsonAsync($"/api/v1/guests/{here}/merge", new MergeGuestsRequest(there, [], h!.Version, 0), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    // ---------- Stay history ----------

    [Fact]
    public async Task Stay_history_is_an_empty_page_until_reservations_exist()
    {
        var client = await Admin();
        var guestId = await CreateGuestAsync(client, "Stay", $"Less{Tag()}", phone: "+60 12-505 0505");
        var stays = await OkAsync<PagedResponse<GuestStayItem>>(await client.GetAsync($"/api/v1/guests/{guestId}/stays", Ct));
        stays.TotalCount.ShouldBe(0);
        stays.Items.ShouldBeEmpty();
    }

    // ---------- Setup ----------

    [Fact]
    public async Task Each_property_gets_the_default_sources_and_codes_are_unique()
    {
        var client = await Admin();
        var sources = await client.GetFromJsonAsync<PagedResponse<LookupItem>>("/api/v1/sources-of-business?pageSize=100", Ct);
        new[] { "IBE", "OTA", "DIRECT", "AFFILIATE", "ASSOCIATION" }.ShouldBeSubsetOf(sources!.Items.Select(s => s.Code));

        var code = $"S{Tag()}";
        (await client.PostAsJsonAsync("/api/v1/sources-of-business", new LookupRequest(code, "Walk-in", null, 900), Ct)).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await client.PostAsJsonAsync("/api/v1/sources-of-business", new LookupRequest(code.ToLowerInvariant(), "Again", null, 901), Ct))
            .StatusCode.ShouldBeOneOf(HttpStatusCode.Conflict, HttpStatusCode.BadRequest);

        var frontOffice = await As(SystemRoles.FrontOffice);
        (await frontOffice.GetAsync("/api/v1/sources-of-business", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await frontOffice.PostAsJsonAsync("/api/v1/sources-of-business", new LookupRequest($"F{Tag()}", "Nope", null, 1), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_country_can_belong_to_one_geographic_segment_only()
    {
        var client = await Admin();
        var segments = await client.GetFromJsonAsync<PagedResponse<GeographicalSegmentItem>>("/api/v1/geographical-segments?pageSize=100", Ct);
        segments!.Items.ShouldContain(s => s.Countries.Contains("MY"));

        var clash = await client.PostAsJsonAsync("/api/v1/geographical-segments",
            new GeographicalSegmentRequest($"G{Tag()}", "Home market", null, 5, ["MY"]), Ct);
        clash.StatusCode.ShouldBeOneOf(HttpStatusCode.BadRequest, HttpStatusCode.Conflict);
        (await clash.Content.ReadAsStringAsync(Ct)).ShouldContain("MY");

        var ok = await client.PostAsJsonAsync("/api/v1/geographical-segments",
            new GeographicalSegmentRequest($"G{Tag()}", "Antarctica", null, 99, ["AQ"]), Ct);
        ok.StatusCode.ShouldBeOneOf(HttpStatusCode.Created, HttpStatusCode.BadRequest); // AQ may already be in a seeded region
    }

    [Fact]
    public async Task Only_travel_agents_keep_an_iata_number_and_commission()
    {
        var client = await Admin();
        var agent = await client.PostAsJsonAsync("/api/v1/companies", new CompanyRequest
        {
            Code = $"TA{Tag()}", Name = "Test Travel", Type = CompanyType.TravelAgent, IataNumber = "12345678", CommissionPercent = 8.5m,
        }, Ct);
        agent.StatusCode.ShouldBe(HttpStatusCode.Created, await agent.Content.ReadAsStringAsync(Ct));

        var company = await client.PostAsJsonAsync("/api/v1/companies", new CompanyRequest
        {
            Code = $"CO{Tag()}", Name = "Test Co", Type = CompanyType.Company, IataNumber = "12345678", CommissionPercent = 5m,
        }, Ct);
        var detail = await OkAsync<CompanyDetail>(company, HttpStatusCode.Created);
        detail.CommissionPercent.ShouldBeNull();
        detail.IataNumber.ShouldBeNull();
        (await OkAsync<CompanyDetail>(agent, HttpStatusCode.Created)).CommissionPercent.ShouldBe(8.5m);
    }
}
