using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Pms.Domain.Common;
using Pms.Domain.Rooms;

namespace Pms.Infrastructure.Persistence.Seeding;

/// <summary>
/// Development demo data for the default property: 8 amenities, 5 room attributes, 4 room types and 30 rooms on floors 1–3.
/// Runs only when that property has no room types yet. Runs as the System actor, which may write with an explicit PropertyId.
/// </summary>
internal static class DemoDataSeeder
{
    public static async Task SeedAsync(PmsDbContext db, SeedOptions options, ILogger logger, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(options.DefaultPropertyCode)) return;
        var code = options.DefaultPropertyCode.Trim().ToUpperInvariant();
        var property = await db.Properties.SingleOrDefaultAsync(p => p.Code == code, ct);
        if (property is null) return;

        // Seeding has no selected property, so the property filter would hide every row: read across it for this one property.
        if (await db.RoomTypes.IgnoreQueryFilters([PmsDbContext.PropertyFilter]).AnyAsync(t => t.PropertyId == property.Id, ct)) return;

        var pid = property.Id;
        var currency = property.CurrencyCode;

        var amenities = new[]
        {
            new Amenity(pid, "WIFI", "Free Wi-Fi", "wifi", 10),
            new Amenity(pid, "AC", "Air conditioning", "snow", 20),
            new Amenity(pid, "TV", "Smart TV", "tv", 30),
            new Amenity(pid, "MINIBAR", "Minibar", "cup-straw", 40),
            new Amenity(pid, "KETTLE", "Coffee and tea maker", "cup-hot", 50),
            new Amenity(pid, "SAFE", "In-room safe", "safe", 60),
            new Amenity(pid, "BATHTUB", "Bathtub", "droplet", 70),
            new Amenity(pid, "BALCONY", "Balcony", "door-open", 80),
        };
        var attributes = new[]
        {
            new RoomAttribute(pid, "SEAVIEW", "Sea view", 10),
            new RoomAttribute(pid, "SMOKING", "Smoking", 20),
            new RoomAttribute(pid, "ACCESSIBLE", "Accessible", 30),
            new RoomAttribute(pid, "CONNECTING", "Connecting", 40),
            new RoomAttribute(pid, "HIGHFLOOR", "High floor", 50),
        };
        db.Amenities.AddRange(amenities);
        db.RoomAttributes.AddRange(attributes);

        RoomType Type(string c, string name, RoomCapacity cap, decimal rate, decimal min, string beds, decimal size, int sort, params string[] amenityCodes)
        {
            var t = new RoomType(pid, c, name, cap, new Money(rate, currency), new Money(min, currency));
            t.SetDetails($"{name} room.", beds, size, sort);
            t.SetAmenities(amenities.Where(a => amenityCodes.Contains(a.Code)).Select(a => a.Id));
            return t;
        }

        var standard = Type("STD", "Standard Queen", new(2, 1, 2, 2), 220m, 160m, "1 Queen", 24m, 10, "WIFI", "AC", "TV", "KETTLE");
        var deluxe = Type("DLX", "Deluxe King", new(2, 2, 3, 2), 320m, 240m, "1 King", 32m, 20, "WIFI", "AC", "TV", "KETTLE", "MINIBAR", "SAFE");
        var suite = Type("STE", "Executive Suite", new(4, 2, 4, 2), 580m, 450m, "1 King + sofa bed", 55m, 30,
            "WIFI", "AC", "TV", "KETTLE", "MINIBAR", "SAFE", "BATHTUB", "BALCONY");
        var family = Type("FAM", "Family Room", new(4, 3, 5, 2), 420m, 320m, "2 Queens", 42m, 25, "WIFI", "AC", "TV", "KETTLE", "MINIBAR", "SAFE");
        db.RoomTypes.AddRange(standard, deluxe, family, suite);

        Guid Attr(string c) => attributes.Single(a => a.Code == c).Id;
        for (var floor = 1; floor <= 3; floor++)
        for (var n = 1; n <= 10; n++)
        {
            var type = floor == 3 ? (n <= 4 ? suite : n >= 8 ? family : deluxe) : floor == 2 ? (n <= 5 ? deluxe : standard) : standard;
            var room = new Room(pid, $"{floor}{n:00}", floor, type.Id);
            var attrs = new List<Guid>();
            if (n >= 8) attrs.Add(Attr("SEAVIEW"));
            if (floor == 1 && n is 1 or 2) attrs.Add(Attr("ACCESSIBLE"));
            if (n is 5 or 6) attrs.Add(Attr("CONNECTING"));
            if (floor == 3) attrs.Add(Attr("HIGHFLOOR"));
            if (floor == 1 && n == 10) attrs.Add(Attr("SMOKING"));
            room.SetAttributes(attrs);
            db.Rooms.Add(room);
        }

        await db.SaveChangesAsync(ct);
        logger.LogInformation("Seeded demo room setup for property {Code}: 4 room types, 30 rooms", code);
    }
}
