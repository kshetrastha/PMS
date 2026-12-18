using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Pms.Application.Features.Guests;
using Pms.Domain.Guests;

namespace Pms.Infrastructure.Persistence.Seeding;

/// <summary>
/// Development demo guests for the default property (Phase 3): the standard lookups, 3 companies and 2 travel agents, about 40
/// guests with preferences, communication and loyalty, and three deliberate duplicate pairs (same email, same passport, same
/// name and date of birth). Document numbers are encrypted with the configured key. Runs only when the property has no guests.
/// All names, emails and numbers are fictitious.
/// </summary>
internal static class DemoGuestsSeeder
{
    private static readonly string[] FirstNames =
    [
        "Aisyah", "Wei Ming", "Priya", "Daniel", "Siti", "Hiroshi", "Emma", "Rajesh", "Nurul", "Chen", "Olivia", "Ahmad", "Mei Ling",
        "Lucas", "Farah", "Kenji", "Sophie", "Arjun", "Hana", "Marcus", "Zara", "Liam", "Yuki", "Nadia", "Oscar", "Leila", "Tomás",
        "Grace", "Imran", "Anika", "Ethan", "Sakura", "Hafiz", "Chloe", "Ravi",
    ];

    private static readonly string[] LastNames =
    [
        "Rahman", "Tan", "Nair", "Fischer", "Abdullah", "Sato", "Wilson", "Kumar", "Hassan", "Lim", "Brown", "Ismail", "Wong",
        "Martin", "Aziz", "Tanaka", "Dubois", "Patel", "Kim", "Lee", "Khan", "O'Connor", "Suzuki", "Yusof", "Larsen", "Haddad",
        "García", "Taylor", "Ali", "Singh", "Clarke", "Ito", "Osman", "Moreau", "Menon",
    ];

    private static readonly string[] Nationalities = ["MY", "SG", "CN", "JP", "GB", "AU", "IN", "DE", "US", "ID", "FR", "KR", "AE"];

    public static async Task SeedAsync(PmsDbContext db, SeedOptions options, ISensitiveDataProtector protector, DateTime now, ILogger logger, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(options.DefaultPropertyCode)) return;
        var code = options.DefaultPropertyCode.Trim().ToUpperInvariant();
        var property = await db.Properties.SingleOrDefaultAsync(p => p.Code == code, ct);
        if (property is null) return;
        var pid = property.Id;
        var all = new[] { PmsDbContext.PropertyFilter };
        if (await db.Guests.IgnoreQueryFilters(all).AnyAsync(g => g.PropertyId == pid, ct)) return;

        // Lookups (only when the property has none; the API also creates them on first use).
        var sources = new Dictionary<string, SourceOfBusiness>();
        if (!await db.SourcesOfBusiness.IgnoreQueryFilters(all).AnyAsync(x => x.PropertyId == pid, ct))
        {
            var i = 0;
            foreach (var (c, n) in GuestLookupDefaults.Sources) db.SourcesOfBusiness.Add(sources[c] = new SourceOfBusiness(pid, c, n, null, i += 10));
        }
        var segments = new Dictionary<string, BusinessSegment>();
        if (!await db.BusinessSegments.IgnoreQueryFilters(all).AnyAsync(x => x.PropertyId == pid, ct))
        {
            var i = 0;
            foreach (var (c, n) in GuestLookupDefaults.Segments) db.BusinessSegments.Add(segments[c] = new BusinessSegment(pid, c, n, null, i += 10));
        }
        if (!await db.GeographicalSegments.IgnoreQueryFilters(all).AnyAsync(x => x.PropertyId == pid, ct))
        {
            var i = 0;
            foreach (var (c, n, countries) in GuestLookupDefaults.Regions)
            {
                var seg = new GeographicalSegment(pid, c, n, null, i += 10);
                db.GeographicalSegments.Add(seg);
                foreach (var country in countries) db.GeographicalSegmentCountries.Add(new GeographicalSegmentCountry(pid, seg.Id, country));
            }
        }

        // Companies and travel agents.
        CompanyProfile Company(string c, string n, CompanyType type, string country, string contact, string? iata = null, decimal? commission = null)
        {
            var p = new CompanyProfile(pid, c, n, type);
            p.SetRegistration(type == CompanyType.Company ? $"2019010{c.Length:D2}{c[0] % 100:D3}" : null, null, iata);
            p.SetAddress(null, null, null, null, null, country);
            p.SetContact(contact, $"{contact.Split(' ')[0].ToLowerInvariant()}@{c.ToLowerInvariant()}.example.com", "+60 3-2000 1000");
            p.SetCommercial(commission,
                sources.GetValueOrDefault(type == CompanyType.Company ? "DIRECT" : "AFFILIATE")?.Id,
                segments.GetValueOrDefault(type == CompanyType.Company ? "CORPORATE" : "LEISURE")?.Id, null);
            db.CompanyProfiles.Add(p);
            return p;
        }

        var companies = new[]
        {
            Company("ACME", "Acme Engineering Sdn Bhd", CompanyType.Company, "MY", "Nora Halim"),
            Company("GLOBEX", "Globex Asia Pte Ltd", CompanyType.Company, "SG", "Peter Ng"),
            Company("PETRONOVA", "PetroNova Energy", CompanyType.Company, "MY", "Azman Yusof"),
            Company("SUNTRAVEL", "Sun Travel & Tours", CompanyType.TravelAgent, "MY", "Lina Chua", "14322015", 10m),
            Company("ORIENTX", "Orient Express Holidays", CompanyType.TravelAgent, "JP", "Kaito Mori", "21376540", 8m),
        };

        var today = DateOnly.FromDateTime(now.Date);
        var guests = new List<Guest>();
        for (var i = 0; i < FirstNames.Length; i++)
        {
            var g = new Guest(pid, FirstNames[i], LastNames[i]);
            var nationality = Nationalities[i % Nationalities.Length];
            var emailLocal = $"{GuestMatching.NameKey(FirstNames[i]).Replace(" ", "")}.{GuestMatching.NameKey(LastNames[i]).Replace(" ", "")}";
            g.SetName(i % 3 == 0 ? "Ms" : i % 3 == 1 ? "Mr" : null, FirstNames[i], LastNames[i]);
            g.SetContact($"{emailLocal}@example.com",
                i % 4 == 3 ? [] : [(PhoneType.Mobile, $"+60 1{i % 10}-{100 + i:D3} {4000 + i * 7:D4}", true)], false);
            g.SetAddress(null, null, nationality == "MY" ? "Kuala Lumpur" : null, null, null, nationality);
            g.SetPersonal(nationality, i % 5 == 4 ? null : new DateOnly(1960 + i, 1 + i % 12, 1 + i % 27), nationality == "MY" ? "ms" : "en", today);
            g.SetVip(i % 9 == 0 ? 2 : i % 13 == 0 ? 4 : 0);
            if (i % 6 == 0) g.SetCompany(companies[i % 3].Id);
            g.SetMarketingConsent(i % 2 == 0, i % 2 == 0 ? "Booking form" : null, now);
            if (i % 5 == 0) g.SetLoyalty(i % 10 == 0 ? LoyaltyTier.Gold : LoyaltyTier.Silver, $"PMS{100000 + i}", 1200 + i * 150);
            db.Guests.Add(g);
            guests.Add(g);
        }

        // Deliberate duplicates (doc 5(e)): one per matching rule.
        var emailDup = new Guest(pid, "Aisha", "Rahman");               // same email as guest 0 (Aisyah Rahman) → possible (40)
        emailDup.SetContact(guests[0].Email, [], false);
        var idDupBase = guests[6];                                       // Emma Wilson
        var idDup = new Guest(pid, "Emma", "Wilson-Hart");               // same passport as Emma Wilson → likely (70)
        idDup.SetContact(null, [(PhoneType.Mobile, "+44 7700 900123", true)], false);
        var dobDup = new Guest(pid, "Hiroshi", "Satō");                  // same name (accent ignored) and date of birth → possible (50)
        dobDup.SetContact("h.sato@example.jp", [], false);
        dobDup.SetPersonal("JP", guests[5].DateOfBirth, "ja", today);
        db.Guests.AddRange(emailDup, idDup, dobDup);

        GuestIdentityDocument Doc(Guest g, IdentityDocumentType type, string country, string number, DateOnly? expiry)
        {
            var d = new GuestIdentityDocument(pid, g.Id, type, country, expiry);
            var key = GuestMatching.DocumentNumberKey(number);
            d.SetNumber(protector.Encrypt(key, d.Id), protector.Hash(key), GuestMatching.Mask(key));
            db.GuestIdentityDocuments.Add(d);
            return d;
        }

        for (var i = 0; i < guests.Count; i += 2)
        {
            var g = guests[i];
            if (g.NationalityCode == "MY") Doc(g, IdentityDocumentType.NationalId, "MY", $"{800101 + i:D6}-14-{5000 + i:D4}", null);
            else Doc(g, IdentityDocumentType.Passport, g.NationalityCode!, $"{g.NationalityCode}{7000000 + i * 31:D7}", today.AddYears(3 + i % 5));
        }
        Doc(idDupBase, IdentityDocumentType.Passport, "GB", "GB5123 4567", today.AddYears(6));
        Doc(idDup, IdentityDocumentType.Passport, "GB", "gb-512-34567", today.AddYears(6));

        // Preferences, communication and loyalty notes.
        var prefs = new (PreferenceCategory Category, string Value)[]
        {
            (PreferenceCategory.Floor, "High floor"), (PreferenceCategory.Pillow, "Firm pillows"), (PreferenceCategory.Bed, "King bed"),
            (PreferenceCategory.Room, "Away from lift"), (PreferenceCategory.Newspaper, "The Star"), (PreferenceCategory.Diet, "Vegetarian"),
            (PreferenceCategory.Smoking, "Non-smoking"), (PreferenceCategory.View, "City view"), (PreferenceCategory.Allergy, "Feather allergy"),
        };
        for (var i = 0; i < guests.Count; i++)
        {
            if (i % 3 != 0) continue;
            db.GuestPreferences.Add(new GuestPreference(pid, guests[i].Id, prefs[i % prefs.Length].Category, prefs[i % prefs.Length].Value));
            db.GuestPreferences.Add(new GuestPreference(pid, guests[i].Id, prefs[(i + 4) % prefs.Length].Category, prefs[(i + 4) % prefs.Length].Value));
        }
        for (var i = 0; i < guests.Count; i += 4)
        {
            db.CommunicationLogEntries.Add(new CommunicationLogEntry(pid, guests[i].Id, CommunicationChannel.Email, CommunicationDirection.Outbound,
                "Pre-arrival welcome", "Sent the pre-arrival email with directions and parking information.", now.AddDays(-20 + i), null));
            db.CommunicationLogEntries.Add(new CommunicationLogEntry(pid, guests[i].Id, CommunicationChannel.Phone, CommunicationDirection.Inbound,
                "Asked about airport transfer", "Guest asked for a 10:00 pickup; passed to concierge.", now.AddDays(-18 + i), null));
        }
        db.LoyaltyNotes.Add(new LoyaltyNote(pid, guests[0].Id, "Celebrated 10th stay; upgraded to Gold at the front desk."));
        db.LoyaltyNotes.Add(new LoyaltyNote(pid, guests[10].Id, "Prefers points over room upgrades."));

        await db.SaveChangesAsync(ct);
        logger.LogInformation("Seeded demo guests for property {Code}: {Guests} guests, {Companies} companies and agents", code, guests.Count + 3, companies.Length);
    }
}
