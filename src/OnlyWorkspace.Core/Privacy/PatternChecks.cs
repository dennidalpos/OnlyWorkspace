using System;
using System.Text;
using System.Text.RegularExpressions;

namespace OnlyWorkspace.Core.Privacy;

/// <summary>Text helpers shared by the masking strategies. Every change keeps the length, so offsets stay valid.</summary>
internal static class PrivacyText
{
    /// <summary>
    /// Non-breaking, narrow, figure, thin and zero-width spaces become a plain space, one character for one: rules written
    /// for spaces see «€ 1.234,56» or «333 1234567» with any of them, and the masks are applied to the original text.
    /// </summary>
    internal static string NormalizeSpaces(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        char[]? copy = null;
        for (int i = 0; i < text.Length; i++)
        {
            if (!IsOddSpace(text[i])) continue;
            copy ??= text.ToCharArray();
            copy[i] = ' ';
        }
        return copy == null ? text : new string(copy);
    }

    internal static bool IsOddSpace(char c) =>
        c == ' ' || c == ' ' || (c >= ' ' && c <= '​') || c == ' ' || c == ' ' || c == '　' || c == '⁠' || c == '﻿';
}

/// <summary>Checksums a rule can ask for (<see cref="PrivacyPattern.Check"/>): a match that fails is shortened or dropped.</summary>
internal static class PatternChecks
{
    internal const string Luhn = "luhn", Iban = "iban", Vat = "piva", Phone = "phone";
    private static readonly Regex DateShape = PseudonymizationCatalog.Regex(@"\A(?:\d{1,2}[ ]?[./\-][ ]?\d{1,2}[ ]?[./\-][ ]?\d{2,4}|\d{4}[./\-]\d{1,2}[./\-]\d{1,2})\z");

    internal static bool Known(string check) => check == "" || check == Luhn || check == Iban || check == Vat || check == Phone;

    /// <summary>The longest prefix of <paramref name="value"/> that passes the check and ends on a letter or digit; 0 when none does.</summary>
    internal static int ValidLength(string check, string value)
    {
        if (check == "") return value.Length;
        for (int end = value.Length; end > 0; end--)
        {
            if (!char.IsLetterOrDigit(value[end - 1])) continue;
            if (Passes(check, value.Substring(0, end))) return end;
            if (check != Iban) return 0; // only an IBAN pattern may run into the next word; the others never need a shorter match
        }
        return 0;
    }

    private static bool Passes(string check, string value) => check switch
    {
        Luhn => LuhnValid(Digits(value), 13, 19),
        Iban => IbanValid(value),
        Vat => VatValid(Digits(value)),
        Phone => PhoneValid(value),
        _ => false
    };

    private static string Digits(string value)
    {
        var digits = new StringBuilder(value.Length);
        foreach (char c in value) if (c >= '0' && c <= '9') digits.Append(c);
        return digits.ToString();
    }

    internal static bool LuhnValid(string digits, int min, int max)
    {
        if (digits.Length < min || digits.Length > max) return false;
        int sum = 0;
        for (int i = 0; i < digits.Length; i++)
        {
            int d = digits[digits.Length - 1 - i] - '0';
            if (i % 2 == 1) { d *= 2; if (d > 9) d -= 9; }
            sum += d;
        }
        return sum % 10 == 0;
    }

    private static readonly System.Collections.Generic.Dictionary<string, int> IbanLengths = new(StringComparer.Ordinal)
    {
        ["IT"] = 27,
        ["SM"] = 27,
        ["VA"] = 22,
        ["FR"] = 27,
        ["MC"] = 27,
        ["DE"] = 22,
        ["AT"] = 20,
        ["CH"] = 21,
        ["LI"] = 21,
        ["ES"] = 24,
        ["PT"] = 25,
        ["BE"] = 16,
        ["NL"] = 18,
        ["LU"] = 20,
        ["GB"] = 22,
        ["IE"] = 22,
        ["SI"] = 19,
        ["HR"] = 21,
        ["GR"] = 27,
        ["MT"] = 31,
        ["PL"] = 28,
        ["CZ"] = 24,
        ["SK"] = 24,
        ["HU"] = 28,
        ["RO"] = 24,
        ["BG"] = 22,
        ["DK"] = 18,
        ["SE"] = 24,
        ["FI"] = 18,
        ["NO"] = 15
    };

    /// <summary>ISO 13616 mod 97 on the compact form, any case, spaces and dashes ignored.</summary>
    internal static bool IbanValid(string value)
    {
        var compact = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            if (c == ' ' || c == '-') continue;
            if (!(c >= '0' && c <= '9') && !(c >= 'A' && c <= 'Z') && !(c >= 'a' && c <= 'z')) return false;
            compact.Append(char.ToUpperInvariant(c));
        }
        string iban = compact.ToString();
        if (iban.Length < 15 || iban.Length > 34 || !char.IsLetter(iban[0]) || !char.IsLetter(iban[1]) || !char.IsDigit(iban[2]) || !char.IsDigit(iban[3])) return false;
        // Only known countries, at their fixed length: «AX0000000 allegato» is not a code that a word completes by chance.
        if (!IbanLengths.TryGetValue(iban.Substring(0, 2), out int length) || iban.Length != length) return false;
        string rotated = iban.Substring(4) + iban.Substring(0, 4);
        int remainder = 0;
        foreach (char c in rotated)
        {
            int n = char.IsDigit(c) ? c - '0' : c - 'A' + 10;
            remainder = n >= 10 ? (remainder * 100 + n) % 97 : (remainder * 10 + n) % 97;
        }
        return remainder == 1;
    }

    /// <summary>Italian VAT number: 11 digits with the Luhn-style check digit of the Agenzia delle Entrate.</summary>
    internal static bool VatValid(string digits) => digits.Length == 11 && digits != "00000000000" && LuhnValid(digits, 11, 11);

    /// <summary>
    /// At least 8 digits (6 for a toll-free 80x number), never a date; at most 11 for an Italian number, 15 with an
    /// international prefix, so a 13-digit tracking code is not a phone.
    /// </summary>
    private static bool PhoneValid(string value)
    {
        string digits = Digits(value), trimmed = value.Trim().TrimStart('(');
        if (DateShape.IsMatch(value.Trim())) return false;
        bool international = trimmed.StartsWith("+", StringComparison.Ordinal) || trimmed.StartsWith("00", StringComparison.Ordinal);
        int min = digits.StartsWith("80", StringComparison.Ordinal) ? 6 : 8;
        return digits.Length >= min && digits.Length <= (international ? 15 : 11);
    }
}
