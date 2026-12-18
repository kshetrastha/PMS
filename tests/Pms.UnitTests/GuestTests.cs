using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using Pms.Application.Features.Guests;
using Pms.Domain.Common;
using Pms.Domain.Guests;
using Pms.Infrastructure.Security;
using Shouldly;

namespace Pms.UnitTests;

public class GuestMatchingNormalisationTests
{
    [Theory]
    [InlineData("  José  O'Brien-Smith ", "jose obriensmith")]
    [InlineData("SATŌ", "sato")]
    [InlineData("Nur  Aisyah", "nur aisyah")]
    [InlineData("   ", "")]
    [InlineData(null, "")]
    public void Names_are_normalised(string? input, string expected) => GuestMatching.NameKey(input).ShouldBe(expected);

    [Theory]
    [InlineData(" John.Smith+hotel@GMAIL.com ", "johnsmith@gmail.com")]
    [InlineData("j.o.h.n@googlemail.com", "john@gmail.com")]
    [InlineData("first.last+tag@example.com", "first.last+tag@example.com")] // only Gmail ignores dots and tags
    [InlineData("", "")]
    public void Emails_are_normalised(string input, string expected) => GuestMatching.EmailKey(input).ShouldBe(expected);

    [Theory]
    [InlineData("+60 12-345 6789", "123456789")]
    [InlineData("012-345 6789", "123456789")]  // local and international forms agree on the last 9 digits
    [InlineData("(03) 2141 0000", "321410000")]
    [InlineData("12345", "")]                  // too short to compare
    public void Phones_compare_on_their_last_nine_digits(string input, string expected) => GuestMatching.PhoneKey(input).ShouldBe(expected);

    [Theory]
    [InlineData("A1234 5678", "•••••5678")]
    [InlineData("gb-512-34567", "••••••4567")]
    [InlineData("123456789012345678", "••••••5678")] // at most six bullets
    [InlineData("AB12", "••••")]
    public void Document_numbers_are_masked(string input, string expected) => GuestMatching.Mask(input).ShouldBe(expected);

    [Fact]
    public void Document_numbers_compare_without_punctuation_or_case() =>
        GuestMatching.DocumentNumberKey("gb-512-34567").ShouldBe(GuestMatching.DocumentNumberKey("GB5123 4567"));
}

public class GuestDuplicateScoreTests
{
    private static readonly DateOnly Dob = new(1985, 4, 12);

    private static GuestMatchFacts Facts(string first, string last, DateOnly? dob = null, string? email = null, string? phone = null, params string[] docs) =>
        GuestMatchFacts.From(first, last, dob, email, [phone], docs);

    [Fact]
    public void Same_id_document_alone_is_likely()
    {
        var s = GuestMatching.Score(Facts("Emma", "Wilson", docs: "h1"), Facts("Emma", "Wilson-Hart", docs: "h1"));
        s.Score.ShouldBe(70);
        s.Rules.ShouldBe([DuplicateRule.IdDocument]);
        s.Band.ShouldBe(DuplicateBand.Likely);
    }

    [Fact]
    public void Same_name_and_birth_date_is_possible()
    {
        var s = GuestMatching.Score(Facts("Hiroshi", "Sato", Dob), Facts("Hiroshi", "Satō", Dob));
        s.Score.ShouldBe(50);
        s.Rules.ShouldBe([DuplicateRule.NameAndDateOfBirth]);
        s.Band.ShouldBe(DuplicateBand.Possible);
    }

    [Fact]
    public void Swapped_names_with_the_same_birth_date_score_forty()
    {
        var s = GuestMatching.Score(Facts("Wei", "Chen", Dob), Facts("Chen", "Wei", Dob));
        s.Score.ShouldBe(40);
        s.Rules.ShouldBe([DuplicateRule.SwappedNameAndDateOfBirth]);
    }

    [Fact]
    public void Same_name_with_a_different_birth_date_scores_nothing() =>
        GuestMatching.Score(Facts("John", "Smith", Dob), Facts("John", "Smith", Dob.AddYears(30))).Score.ShouldBe(0);

    [Fact]
    public void Same_name_when_a_birth_date_is_missing_is_weak_evidence_only()
    {
        var s = GuestMatching.Score(Facts("John", "Smith", Dob), Facts("John", "Smith"));
        s.Score.ShouldBe(15);
        s.Band.ShouldBe(DuplicateBand.None);
    }

    [Fact]
    public void Same_email_scores_forty_after_normalisation()
    {
        var s = GuestMatching.Score(Facts("Aisyah", "Rahman", email: "aisyah.rahman@gmail.com"), Facts("Aisha", "Rahman", email: "AisyahRahman+promo@googlemail.com"));
        s.Score.ShouldBe(40);
        s.Rules.ShouldBe([DuplicateRule.Email]);
    }

    [Fact]
    public void A_family_sharing_an_email_and_phone_is_only_possible()
    {
        // Parent and child: same surname, shared contact details, different first names and birth dates.
        var s = GuestMatching.Score(Facts("Ahmad", "Ismail", Dob, "family@example.com", "+60123456789"),
            Facts("Siti", "Ismail", Dob.AddYears(28), "family@example.com", "012-345 6789"));
        s.Score.ShouldBe(70);
        s.Rules.ShouldBe([DuplicateRule.Email, DuplicateRule.Phone]);
    }

    [Fact]
    public void Phone_matches_across_local_and_international_formats() =>
        GuestMatching.Score(Facts("A", "B", phone: "+60 12-345 6789"), Facts("C", "D", phone: "0123456789")).Rules.ShouldBe([DuplicateRule.Phone]);

    [Fact]
    public void Score_is_capped_at_one_hundred()
    {
        var s = GuestMatching.Score(Facts("Emma", "Wilson", Dob, "emma@example.com", "+447700900123", "h1"),
            Facts("Emma", "Wilson", Dob, "emma@example.com", "07700 900123", "h1"));
        s.Score.ShouldBe(100);
        s.Rules.Count.ShouldBe(4);
    }

    [Theory]
    [InlineData(100, DuplicateBand.Likely)]
    [InlineData(70, DuplicateBand.Likely)]
    [InlineData(69, DuplicateBand.Possible)]
    [InlineData(40, DuplicateBand.Possible)]
    [InlineData(39, DuplicateBand.None)]
    public void Bands_follow_the_thresholds(int score, DuplicateBand band) => GuestMatching.Band(score).ShouldBe(band);

    [Fact]
    public void Blank_values_never_match() =>
        GuestMatching.Score(Facts("", "", null, "", ""), Facts("", "", null, "", "")).Score.ShouldBe(0);
}

public class GuestRulesTests
{
    private static readonly DateOnly Today = new(2026, 12, 16);

    private static Guest NewGuest() => new(Guid.NewGuid(), "Ana", "Lima");

    [Fact]
    public void A_guest_needs_an_email_or_a_phone_unless_flagged_without_contact()
    {
        var g = NewGuest();
        Should.Throw<DomainException>(() => g.SetContact(null, [], noContactDetails: false));
        Should.NotThrow(() => g.SetContact(null, [], noContactDetails: true));
        Should.NotThrow(() => g.SetContact("ana@example.com", [], noContactDetails: false));
    }

    [Fact]
    public void An_implausible_birth_date_is_rejected()
    {
        var g = NewGuest();
        Should.Throw<DomainException>(() => g.SetPersonal(null, Today.AddDays(1), null, Today));
        Should.Throw<DomainException>(() => g.SetPersonal(null, Today.AddYears(-131), null, Today));
    }

    [Fact]
    public void A_merged_guest_is_inactive_and_cannot_be_reactivated()
    {
        var g = NewGuest();
        g.MarkMergedInto(Guid.NewGuid(), null, new DateTime(2026, 12, 16, 0, 0, 0, DateTimeKind.Utc));
        g.IsActive.ShouldBeFalse();
        Should.Throw<DomainException>(() => g.SetActive(true));
    }

    [Fact]
    public void A_guest_cannot_be_merged_into_itself()
    {
        var g = NewGuest();
        Should.Throw<DomainException>(() => g.MarkMergedInto(g.Id, null, new DateTime(2026, 12, 16, 0, 0, 0, DateTimeKind.Utc)));
    }

    [Fact]
    public void Dismissed_pairs_are_stored_in_uuid_order_whichever_way_round_they_arrive()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var one = new GuestDuplicateDismissal(Guid.NewGuid(), a, b);
        var two = new GuestDuplicateDismissal(Guid.NewGuid(), b, a);
        (one.GuestAId, one.GuestBId).ShouldBe((two.GuestAId, two.GuestBId));
        GuestDuplicateDismissal.CompareUuid(one.GuestAId, one.GuestBId).ShouldBeLessThan(0);
    }
}

public class SensitiveDataProtectorTests
{
    private static AesGcmSensitiveDataProtector Protector(string activeKeyId = "k1", Dictionary<string, string>? keys = null, string? hmac = null) =>
        new(Options.Create(new EncryptionOptions
        {
            Keys = keys ?? new Dictionary<string, string> { ["k1"] = Key1 },
            ActiveKeyId = activeKeyId,
            HmacKey = hmac ?? HmacKey,
        }));

    private static readonly string Key1 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    private static readonly string Key2 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    private static readonly string HmacKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    [Fact]
    public void A_field_round_trips_and_the_ciphertext_hides_the_plaintext()
    {
        var p = Protector();
        var id = Guid.NewGuid();
        var cipher = p.Encrypt("A12345678", id);
        System.Text.Encoding.UTF8.GetString(cipher).ShouldNotContain("A12345678");
        p.Decrypt(cipher, id).ShouldBe("A12345678");
    }

    [Fact]
    public void The_same_value_encrypts_differently_each_time()
    {
        var p = Protector();
        var id = Guid.NewGuid();
        p.Encrypt("A12345678", id).ShouldNotBe(p.Encrypt("A12345678", id));
    }

    [Fact]
    public void Ciphertext_is_bound_to_its_record()
    {
        var p = Protector();
        var cipher = p.Encrypt("A12345678", Guid.NewGuid());
        Should.Throw<CryptographicException>(() => p.Decrypt(cipher, Guid.NewGuid()));
    }

    [Fact]
    public void Tampering_is_detected()
    {
        var p = Protector();
        var id = Guid.NewGuid();
        var cipher = p.Encrypt("A12345678", id);
        cipher[^1] ^= 0x01;
        Should.Throw<CryptographicException>(() => p.Decrypt(cipher, id));
    }

    [Fact]
    public void Old_keys_still_decrypt_after_rotation_and_unknown_keys_fail()
    {
        var id = Guid.NewGuid();
        var cipher = Protector().Encrypt("A12345678", id);
        var rotated = Protector("k2", new Dictionary<string, string> { ["k1"] = Key1, ["k2"] = Key2 });
        rotated.Decrypt(cipher, id).ShouldBe("A12345678");
        var other = Protector("k2", new Dictionary<string, string> { ["k2"] = Key2 });
        Should.Throw<CryptographicException>(() => other.Decrypt(cipher, id));
    }

    [Fact]
    public void Files_round_trip_with_a_wrapped_data_key()
    {
        var p = Protector();
        var id = Guid.NewGuid();
        var content = RandomNumberGenerator.GetBytes(4096);
        var (cipher, wrapped) = p.EncryptFile(content, id);
        cipher.ShouldNotBe(content);
        p.DecryptFile(cipher, wrapped, id).ShouldBe(content);
        Should.Throw<CryptographicException>(() => p.DecryptFile(cipher, wrapped, Guid.NewGuid()));
    }

    [Fact]
    public void Hashes_are_stable_keyed_and_lower_case_hex()
    {
        var h = Protector().Hash("A12345678");
        h.ShouldBe(Protector().Hash("A12345678"));
        h.ShouldMatch("^[0-9a-f]{64}$");
        Protector(hmac: Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))).Hash("A12345678").ShouldNotBe(h);
    }

    [Fact]
    public void Missing_or_short_keys_are_refused_at_start_up()
    {
        Should.Throw<InvalidOperationException>(() => Protector(keys: []));
        Should.Throw<InvalidOperationException>(() => Protector(keys: new Dictionary<string, string> { ["k1"] = Convert.ToBase64String(new byte[16]) }));
        Should.Throw<InvalidOperationException>(() => Protector(hmac: "not-base64"));
        Should.Throw<InvalidOperationException>(() => Protector(activeKeyId: "missing"));
    }

    [Fact]
    public void Development_defaults_are_valid() => EncryptionOptions.DevelopmentDefaults().Problems().ShouldBeEmpty();
}

public class FileSnifferTests
{
    [Fact]
    public void Jpeg_png_and_pdf_are_recognised_by_their_bytes()
    {
        FileSniffer.DetectContentType([0xFF, 0xD8, 0xFF, 0xE0, 0, 0, 0, 0]).ShouldBe("image/jpeg");
        FileSniffer.DetectContentType([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0]).ShouldBe("image/png");
        FileSniffer.DetectContentType("%PDF-1.7\n"u8).ShouldBe("application/pdf");
    }

    [Fact]
    public void Other_content_is_rejected_whatever_its_name()
    {
        FileSniffer.DetectContentType("<svg xmlns='http://www.w3.org/2000/svg'/>"u8).ShouldBeNull();
        FileSniffer.DetectContentType("MZ\x90\0"u8).ShouldBeNull();
        FileSniffer.DetectContentType([]).ShouldBeNull();
    }
}
