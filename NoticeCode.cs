using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace Notchy;

/// <summary>Finds the access code in a notification ("Seu código de verificação é 482 913"), on the PC, from the text Windows already shows.</summary>
public static class NoticeCode
{
    private const RegexOptions Loose = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const int NearWord = 120; // (letters between the word "código" and the number)

    private static readonly Regex Word = new(
        @"\b(c[óo]digos?|(?<!claude |vs |studio )codes?|passcode|otp|pin|token|2fa|senha (tempor[áa]ria|de uso [úu]nico)|(one-time|temporary) password)\b", Loose);

    /// <summary>Codes that don't let anyone in: a parcel, an order, a coupon, an error…</summary>
    private static readonly Regex OtherCode = new(
        @"c[óo]digo (de |do |da )?(rastre|barras|pedido|desconto|promo|cupo|postal|erro|produto|reserva)|(tracking|order|promo\w*|discount|coupon|zip|postal|error|status|source|qr|bar)[ -]?code|\bcupo[mn]|\bcoupon", Loose);

    // numbers (482913, 482 913, 1234-5678), with a prefix (G-482913) or mixed with capitals (A7K9P2);
    // never a piece of a price, a time, a date, a phone number, an address or a link
    private static readonly Regex Candidate = new(
        @"(?<![\w/+#@$.-])(?<!\d[ :.,-])(?<![$€£]\s?)" +
        @"(?:[A-Z]{1,3}-(?<n>\d{4,8})|(?<n>\d{3}[ -]\d{3}|\d{4}[ -]\d{4}|\d{4,8})|(?<n>(?=[A-Z]*\d)(?=\d*[A-Z])[A-Z0-9]{5,8}))" +
        @"(?![\w%/@]|[.,:-]\w|[ ]\d{3})", RegexOptions.CultureInvariant);

    /// <summary>The code, ready to paste (no spaces, hyphens or prefix), or null when there's none.</summary>
    public static string? Find(string title, string body)
    {
        string text = title + "\n" + body;
        var words = Word.Matches(text);
        if (words.Count == 0 || OtherCode.IsMatch(text)) return null;
        return Candidate.Matches(text)
            .Where(c => !Regex.IsMatch(c.Value, @"^(19|20)\d\d$")) // (a year)
            .Select(c => (code: Regex.Replace(c.Groups["n"].Value, "[ -]", ""),
                far: words.Min(w => Math.Max(c.Index - (w.Index + w.Length), w.Index - (c.Index + c.Length)))))
            .Where(c => c.far <= NearWord)
            .OrderBy(c => c.far).Select(c => c.code).FirstOrDefault();
    }

    /// <summary>As it's easier to check: "482 913", "1234 5678".</summary>
    public static string Spaced(string code) =>
        code.Length is 6 or 8 && code.All(char.IsAsciiDigit) ? code[..(code.Length / 2)] + " " + code[(code.Length / 2)..] : code;
}
