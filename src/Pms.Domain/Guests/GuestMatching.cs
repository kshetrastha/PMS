using System.Globalization;
using System.Text;

namespace Pms.Domain.Guests;

/// <summary>
/// Normalisation and duplicate scoring for guest profiles (doc 5(e)). The keys are stored on the rows so the duplicate
/// queue can join on indexed columns; the database query and <see cref="Score"/> use the same points table.
/// </summary>
public static class GuestMatching
{
    public const int IdDocumentPoints = 70;
    public const int NameAndBirthDatePoints = 50;
    public const int SwappedNameAndBirthDatePoints = 40;
    public const int EmailPoints = 40;
    public const int PhonePoints = 30;
    public const int NameOnlyPoints = 15;

    /// <summary>A pair at or above this score is a likely duplicate.</summary>
    public const int LikelyThreshold = 70;
    /// <summary>A pair at or above this score is shown at all (possible duplicate).</summary>
    public const int PossibleThreshold = 40;

    /// <summary>Phones match on their last <c>PhoneDigits</c> digits, so +60 12-345 6789 equals 012 3456789.</summary>
    public const int PhoneDigits = 9;
    private const int MinPhoneDigits = 7;

    private static readonly HashSet<string> DotlessDomains = new(StringComparer.Ordinal) { "gmail.com", "googlemail.com" };

    /// <summary>Lower case, accents and punctuation removed, single spaces. "  José  O'Brien-Smith " → "jose obriensmith".</summary>
    public static string NameKey(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        var decomposed = name.Trim().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        var space = false;
        foreach (var ch in decomposed)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(ch))
            {
                if (space && sb.Length > 0) sb.Append(' ');
                sb.Append(char.ToLowerInvariant(ch));
                space = false;
            }
            else if (char.IsWhiteSpace(ch))
            {
                space = true;
            }
            // Other punctuation (apostrophes, hyphens, dots) is dropped without a space.
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>Trimmed, lower case; for Gmail the dots and any +tag in the local part are removed. Blank → empty.</summary>
    public static string EmailKey(string? email)
    {
        if (string.IsNullOrWhiteSpace(email)) return string.Empty;
        var e = email.Trim().ToLowerInvariant();
        var at = e.LastIndexOf('@');
        if (at <= 0 || at == e.Length - 1) return e;
        var local = e[..at];
        var domain = e[(at + 1)..];
        if (DotlessDomains.Contains(domain))
        {
            var plus = local.IndexOf('+');
            if (plus >= 0) local = local[..plus];
            local = local.Replace(".", string.Empty, StringComparison.Ordinal);
            domain = "gmail.com";
        }
        return $"{local}@{domain}";
    }

    /// <summary>The last <see cref="PhoneDigits"/> digits of the number; empty when it has fewer than 7 digits.</summary>
    public static string PhoneKey(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone)) return string.Empty;
        var digits = new string(phone.Where(char.IsAsciiDigit).ToArray());
        if (digits.Length < MinPhoneDigits) return string.Empty;
        return digits.Length <= PhoneDigits ? digits : digits[^PhoneDigits..];
    }

    /// <summary>Document numbers compare without spaces, dashes or dots, upper case.</summary>
    public static string DocumentNumberKey(string number) =>
        new(number.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    /// <summary>"•••••1234": the last four characters of the normalised number, the rest hidden.</summary>
    public static string Mask(string number)
    {
        var key = DocumentNumberKey(number);
        if (key.Length <= 4) return new string('•', key.Length);
        return new string('•', Math.Min(key.Length - 4, 6)) + key[^4..];
    }

    /// <summary>Scores one pair. Pure: the duplicate queue's SQL applies the same rules.</summary>
    public static DuplicateScore Score(GuestMatchFacts a, GuestMatchFacts b)
    {
        var rules = new List<DuplicateRule>();

        if (a.DocumentHashes.Count > 0 && a.DocumentHashes.Overlaps(b.DocumentHashes)) rules.Add(DuplicateRule.IdDocument);

        var sameName = a.FirstNameKey.Length > 0 && a.LastNameKey.Length > 0
                       && a.FirstNameKey == b.FirstNameKey && a.LastNameKey == b.LastNameKey;
        var swapped = a.FirstNameKey.Length > 0 && a.LastNameKey.Length > 0 && a.FirstNameKey != a.LastNameKey
                      && a.FirstNameKey == b.LastNameKey && a.LastNameKey == b.FirstNameKey;
        var bothBirthDates = a.DateOfBirth is not null && b.DateOfBirth is not null;

        if (sameName && bothBirthDates && a.DateOfBirth == b.DateOfBirth) rules.Add(DuplicateRule.NameAndDateOfBirth);
        else if (swapped && bothBirthDates && a.DateOfBirth == b.DateOfBirth) rules.Add(DuplicateRule.SwappedNameAndDateOfBirth);
        else if (sameName && !bothBirthDates) rules.Add(DuplicateRule.NameOnly);

        if (a.EmailKey.Length > 0 && a.EmailKey == b.EmailKey) rules.Add(DuplicateRule.Email);
        if (a.PhoneKeys.Count > 0 && a.PhoneKeys.Overlaps(b.PhoneKeys)) rules.Add(DuplicateRule.Phone);

        return new DuplicateScore(Math.Min(100, rules.Sum(Points)), rules);
    }

    public static int Points(DuplicateRule rule) => rule switch
    {
        DuplicateRule.IdDocument => IdDocumentPoints,
        DuplicateRule.NameAndDateOfBirth => NameAndBirthDatePoints,
        DuplicateRule.SwappedNameAndDateOfBirth => SwappedNameAndBirthDatePoints,
        DuplicateRule.Email => EmailPoints,
        DuplicateRule.Phone => PhonePoints,
        DuplicateRule.NameOnly => NameOnlyPoints,
        _ => 0,
    };

    public static DuplicateBand Band(int score) =>
        score >= LikelyThreshold ? DuplicateBand.Likely : score >= PossibleThreshold ? DuplicateBand.Possible : DuplicateBand.None;
}

public enum DuplicateRule { IdDocument, NameAndDateOfBirth, SwappedNameAndDateOfBirth, Email, Phone, NameOnly }

public enum DuplicateBand { None, Possible, Likely }

public sealed record DuplicateScore(int Score, IReadOnlyList<DuplicateRule> Rules)
{
    public DuplicateBand Band => GuestMatching.Band(Score);
}

/// <summary>The normalised values one guest is matched on.</summary>
public sealed record GuestMatchFacts(
    string FirstNameKey, string LastNameKey, DateOnly? DateOfBirth, string EmailKey,
    IReadOnlySet<string> PhoneKeys, IReadOnlySet<string> DocumentHashes)
{
    public static GuestMatchFacts From(string? firstName, string? lastName, DateOnly? dateOfBirth, string? email,
        IEnumerable<string?> phones, IEnumerable<string> documentHashes) =>
        new(GuestMatching.NameKey(firstName), GuestMatching.NameKey(lastName), dateOfBirth, GuestMatching.EmailKey(email),
            phones.Select(GuestMatching.PhoneKey).Where(p => p.Length > 0).ToHashSet(StringComparer.Ordinal),
            documentHashes.ToHashSet(StringComparer.Ordinal));
}
