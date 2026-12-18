using Pms.Application.Features.Guests;
using Pms.Application.Features.Integrations;
using Pms.Domain.Common;
using Pms.Domain.Integrations;
using Shouldly;

namespace Pms.UnitTests;

/// <summary>Phase 9: outbox retries and dead letters, signatures, card-data detection, redaction and the interface domain rules.</summary>
public class InterfaceRulesTests
{
    private static readonly DateTime Now = new(2026, 12, 17, 10, 0, 0, DateTimeKind.Utc);

    private static OutboxMessage Message() =>
        new(Guid.NewGuid(), Guid.NewGuid(), IntegrationKind.ChannelManager, "channel.ari", "roomType:1", "{}", null, Now);

    [Fact]
    public void Outbox_backs_off_then_dead_letters_after_ten_attempts()
    {
        var m = Message();
        var delays = new List<TimeSpan>();
        for (var i = 1; i <= OutboxMessage.MaxAttempts; i++)
        {
            m.MarkSending(Now);
            m.Attempts.ShouldBe(i);
            m.MarkFailed("HTTP 503", permanent: false, retryAfter: null, Now);
            if (i < OutboxMessage.MaxAttempts)
            {
                m.Status.ShouldBe(OutboxStatus.Failed);
                delays.Add(m.NextAttemptAtUtc - Now);
            }
        }
        m.Status.ShouldBe(OutboxStatus.DeadLetter);
        delays[0].ShouldBe(TimeSpan.FromSeconds(30));
        delays[1].ShouldBe(TimeSpan.FromMinutes(1));
        delays[6].ShouldBe(TimeSpan.FromMinutes(32));
        delays[7].ShouldBe(TimeSpan.FromHours(1));
    }

    [Fact]
    public void Permanent_failure_dead_letters_at_once_and_retry_after_is_honoured()
    {
        var m = Message();
        m.MarkSending(Now);
        m.MarkFailed("HTTP 429", permanent: false, retryAfter: TimeSpan.FromMinutes(10), Now);
        m.NextAttemptAtUtc.ShouldBe(Now.AddMinutes(10));
        m.MarkSending(Now);
        m.MarkFailed("HTTP 400", permanent: true, retryAfter: null, Now);
        m.Status.ShouldBe(OutboxStatus.DeadLetter);
    }

    [Fact]
    public void Manual_retry_requeues_a_dead_letter_and_sent_messages_cannot_be_retried()
    {
        var m = Message();
        m.MarkSending(Now);
        m.MarkFailed("HTTP 400", true, null, Now);
        m.Retry(Guid.NewGuid(), "Mapping fixed", Now);
        m.Status.ShouldBe(OutboxStatus.Pending);
        m.HandledReason.ShouldBe("Mapping fixed");
        m.MarkSending(Now);
        m.MarkSent("ext-1", Now);
        Should.Throw<DomainException>(() => m.Retry(Guid.NewGuid(), "again", Now)).Code.ShouldBe("message_not_retryable");
    }

    [Fact]
    public void Coalescing_replaces_only_untried_pending_messages()
    {
        var m = Message();
        m.TryReplacePayload("{\"v\":2}").ShouldBeTrue();
        m.PayloadJson.ShouldBe("{\"v\":2}");
        m.MarkSending(Now);
        m.MarkFailed("timeout", false, null, Now);
        m.TryReplacePayload("{\"v\":3}").ShouldBeFalse();
    }

    [Fact]
    public void Signatures_verify_with_the_right_secret_and_a_fresh_timestamp_only()
    {
        var secret = IntegrationSecurity.NewSecret();
        var ts = new DateTimeOffset(Now).ToUnixTimeSeconds();
        const string body = "{\"a\":1}";
        var sig = IntegrationSecurity.Sign(secret, ts, body);
        sig.ShouldStartWith("v1=");
        IntegrationSecurity.Verify([secret], ts.ToString(), sig, body, Now).ShouldBeTrue();
        IntegrationSecurity.Verify(["whsec_other", secret], ts.ToString(), "v0=x," + sig, body, Now).ShouldBeTrue(); // rotation overlap
        IntegrationSecurity.Verify([IntegrationSecurity.NewSecret()], ts.ToString(), sig, body, Now).ShouldBeFalse();
        IntegrationSecurity.Verify([secret], ts.ToString(), sig, body + " ", Now).ShouldBeFalse();
        IntegrationSecurity.Verify([secret], ts.ToString(), sig, body, Now.AddMinutes(6)).ShouldBeFalse();
        IntegrationSecurity.Verify([secret], null, sig, body, Now).ShouldBeFalse();
    }

    [Theory]
    [InlineData("4111 1111 1111 1111", true)]
    [InlineData("{\"pan\":\"5555-5555-5555-4444\"}", true)]
    [InlineData("378282246310005", true)]
    [InlineData("4111111111111112", false)]   // fails Luhn
    [InlineData("0000000000000000", false)]   // repeated digits
    [InlineData("tok_visa_4242_a1b2c3d4e5f6", false)]
    [InlineData("check 20261217-0042, room 1204", false)]
    public void Card_numbers_are_detected_by_length_and_Luhn(string text, bool expected) =>
        IntegrationSecurity.ContainsCardNumber(text).ShouldBe(expected);

    [Fact]
    public void Redaction_hides_secrets_cards_and_contact_details()
    {
        var redacted = IntegrationSecurity.Redact(
            "{\"apiKey\":\"abc123\",\"guest\":{\"email\":\"jane.doe@example.com\",\"phone\":\"+15551234567\"},\"note\":\"card 4111111111111111\"}");
        redacted.ShouldNotContain("abc123");
        redacted.ShouldNotContain("4111111111111111");
        redacted.ShouldNotContain("jane.doe");
        redacted.ShouldNotContain("+1555123");
        redacted.ShouldContain("4567");
    }

    [Fact]
    public void Card_guard_refuses_requests_that_carry_a_card_number()
    {
        Should.Throw<DomainException>(() => CardDataGuard.EnsureNone(new { remarks = "pay with 4111-1111-1111-1111" }))
            .Code.ShouldBe(IntegrationErrorCodes.CardDataNotAccepted);
        Should.NotThrow(() => CardDataGuard.EnsureNone(new { token = "tok_visa_4242_abc" }));
    }

    [Fact]
    public void Stored_cards_keep_last_four_only_and_know_when_they_expire()
    {
        Should.Throw<DomainException>(() => new StoredCard(Guid.NewGuid(), Guid.NewGuid(), null, "fake", "enc", "Visa", "41111", 12, 2030, null));
        Should.Throw<DomainException>(() => new StoredCard(Guid.NewGuid(), null, null, "fake", "enc", "Visa", "4242", 12, 2030, null));
        var card = new StoredCard(Guid.NewGuid(), Guid.NewGuid(), null, "fake", "enc", "Visa", "4242", 11, 2026, null);
        card.IsExpired(new DateOnly(2026, 11, 30)).ShouldBeFalse();
        card.IsExpired(new DateOnly(2026, 12, 1)).ShouldBeTrue();
    }

    [Fact]
    public void A_journal_must_balance()
    {
        Should.Throw<DomainException>(() => new AccountingExport(Guid.NewGuid(), new DateOnly(2026, 12, 16), 1, "csv", 100m, 90m, 2, 0, null,
            Guid.NewGuid(), "j.csv", "EUR", Now)).Code.ShouldBe("journal_not_balanced");
    }

    [Fact]
    public void A_rate_mapping_needs_its_room_type_and_a_code()
    {
        Should.Throw<DomainException>(() => new ChannelMapping(Guid.NewGuid(), Guid.NewGuid(), ChannelMappingKind.RatePlan, Guid.NewGuid(), null, "BAR"));
        Should.Throw<DomainException>(() => new ChannelMapping(Guid.NewGuid(), Guid.NewGuid(), ChannelMappingKind.RoomType, Guid.NewGuid(), null, " "));
        new ChannelMapping(Guid.NewGuid(), Guid.NewGuid(), ChannelMappingKind.RoomType, Guid.NewGuid(), Guid.NewGuid(), " DBL ").RoomTypeId.ShouldBeNull();
    }

    [Fact]
    public void Concierge_requests_follow_their_workflow()
    {
        Should.Throw<DomainException>(() => new ConciergeRequest(Guid.NewGuid(), Guid.NewGuid(), null, ConciergeServiceType.Tour, null, Now, 2, "City tour",
            null, "EUR", postToFolio: true, null));
        var r = new ConciergeRequest(Guid.NewGuid(), Guid.NewGuid(), null, ConciergeServiceType.Transport, null, Now, 2, "Airport", 45m, "EUR", true, null);
        r.Confirm("T-77");
        r.Status.ShouldBe(ConciergeRequestStatus.Confirmed);
        r.Cancel("Flight cancelled");
        Should.Throw<DomainException>(() => r.Complete()).Code.ShouldBe("concierge_closed");
    }

    private sealed class TestProtector : ISensitiveDataProtector
    {
        public byte[] Encrypt(string plaintext, Guid associatedId) => System.Text.Encoding.UTF8.GetBytes(plaintext);
        public string Decrypt(byte[] ciphertext, Guid associatedId) => System.Text.Encoding.UTF8.GetString(ciphertext);
        public string Hash(string normalisedValue) =>
            Convert.ToHexStringLower(System.Security.Cryptography.HMACSHA256.HashData("test-key"u8, System.Text.Encoding.UTF8.GetBytes(normalisedValue)));
        public (byte[] Ciphertext, byte[] WrappedKey) EncryptFile(ReadOnlySpan<byte> content, Guid associatedId) => throw new NotSupportedException();
        public byte[] DecryptFile(byte[] ciphertext, byte[] wrappedKey, Guid associatedId) => throw new NotSupportedException();
    }

    [Fact]
    public void Booking_engine_quotes_are_signed_bound_to_the_property_and_expire()
    {
        var protector = new TestProtector();
        var property = Guid.NewGuid();
        var token = new IbeRules.QuoteToken(property, new DateOnly(2027, 1, 10), new DateOnly(2027, 1, 12), Guid.NewGuid(), Guid.NewGuid(), 2, 0, 240m,
            Now.AddMinutes(15));
        var id = IbeRules.Sign(protector, token);
        IbeRules.Read(protector, id, property, Now).Total.ShouldBe(240m);
        Should.Throw<DomainException>(() => IbeRules.Read(protector, id, Guid.NewGuid(), Now)).Code.ShouldBe("quote_invalid");
        Should.Throw<DomainException>(() => IbeRules.Read(protector, id, property, Now.AddMinutes(16))).Code.ShouldBe("quote_expired");
        var tampered = IbeRules.Sign(protector, token with { Total = 1m }).Split('.')[0] + "." + id.Split('.')[1];
        Should.Throw<DomainException>(() => IbeRules.Read(protector, tampered, property, Now)).Code.ShouldBe("quote_invalid");
    }
}
