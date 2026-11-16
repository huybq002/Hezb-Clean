using System.Globalization;
using System.Text;

namespace HezbClean.Core.LinkGuard;

/// <summary>Host helpers: registrable domain, punycode, look-alike normalization.</summary>
public static class DomainTools
{
    // Multi-label public suffixes common for Vietnamese users. Not a full
    // Public Suffix List: unknown suffixes fall back to "last two labels".
    private static readonly HashSet<string> GenericSecondLevels = new(StringComparer.OrdinalIgnoreCase)
    {
        "com", "co", "net", "org", "gov", "edu", "ac", "ne", "or", "go", "gob", "gouv", "nom", "mil", "sch", "ltd", "plc"
    };

    private static readonly HashSet<string> MultiLabelSuffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "com.vn", "net.vn", "org.vn", "edu.vn", "gov.vn", "ac.vn", "info.vn", "biz.vn", "name.vn",
        "pro.vn", "health.vn", "int.vn", "co.uk", "org.uk", "ac.uk", "gov.uk", "com.au", "net.au",
        "co.jp", "co.kr", "com.sg", "com.cn", "com.tw", "com.hk", "com.br", "co.in", "co.id",
        "com.my", "com.ph", "co.th"
    };

    private static readonly IdnMapping Idn = new();

    /// <summary>"login.secure.vietcombank.com.vn" → "vietcombank.com.vn".</summary>
    public static string RegistrableDomain(string host)
    {
        var labels = host.TrimEnd('.').ToLowerInvariant().Split('.');
        if (labels.Length <= 2)
        {
            return string.Join('.', labels);
        }

        var lastTwo = $"{labels[^2]}.{labels[^1]}";

        // Country domains nearly always put a generic word before the country code
        // (com.br, ne.jp, co.id): treat those as one public suffix even when listed nowhere.
        var countrySecondLevel = labels[^1].Length == 2 && GenericSecondLevels.Contains(labels[^2]);
        return MultiLabelSuffixes.Contains(lastTwo) || countrySecondLevel
            ? $"{labels[^3]}.{lastTwo}"
            : lastTwo;
    }

    /// <summary>First label of the registrable domain: "vietcombank.com.vn" → "vietcombank".</summary>
    public static string SecondLevelLabel(string host) => RegistrableDomain(host).Split('.')[0];

    public static bool IsSameOrSubdomain(string host, string domain)
    {
        host = host.TrimEnd('.');
        return host.Equals(domain, StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);
    }

    public static string ToUnicode(string asciiHost)
    {
        try
        {
            return Idn.GetUnicode(asciiHost);
        }
        catch (ArgumentException)
        {
            return asciiHost;
        }
    }

    public enum ScriptMix
    {
        AsciiOnly,
        LatinOnly,
        /// <summary>Latin mixed with Cyrillic or Greek: the classic homoglyph attack.</summary>
        MixedConfusable,
        Other
    }

    /// <summary>Classifies the letters of one (unicode) label.</summary>
    public static ScriptMix ClassifyLabel(string label)
    {
        bool latin = false, confusable = false, other = false, nonAscii = false;
        foreach (var character in label)
        {
            if (character < 0x80)
            {
                if (char.IsLetter(character))
                {
                    latin = true;
                }

                continue;
            }

            nonAscii = true;
            if (character is >= 'À' and <= 'ɏ' or >= 'Ḁ' and <= 'ỿ')
            {
                latin = true; // Latin with diacritics (incl. Vietnamese)
            }
            else if (character is >= 'Ͱ' and <= 'Ͽ' or >= 'Ѐ' and <= 'ӿ')
            {
                confusable = true; // Greek, Cyrillic
            }
            else if (char.IsLetter(character))
            {
                other = true;
            }
        }

        if (!nonAscii)
        {
            return ScriptMix.AsciiOnly;
        }

        if (confusable && latin)
        {
            return ScriptMix.MixedConfusable;
        }

        if (confusable && !other)
        {
            // All-Cyrillic/Greek label that maps onto Latin letters (e.g. "аррӏе").
            return Skeleton(label).All(c => c < 0x80) ? ScriptMix.MixedConfusable : ScriptMix.Other;
        }

        return latin && !other ? ScriptMix.LatinOnly : ScriptMix.Other;
    }

    /// <summary>
    /// Maps look-alike characters to the ASCII letters they imitate:
    /// Cyrillic/Greek homoglyphs, digit swaps (0→o, 1→l) and "rn"→"m", "vv"→"w".
    /// </summary>
    public static string Skeleton(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var character in text.ToLowerInvariant())
        {
            builder.Append(character switch
            {
                'а' => 'a', 'е' => 'e', 'о' => 'o', 'р' => 'p', 'с' => 'c', 'у' => 'y', 'х' => 'x',
                'і' => 'i', 'ј' => 'j', 'ӏ' => 'l', 'ѕ' => 's', 'ԁ' => 'd', 'ɡ' => 'g', 'һ' => 'h',
                'ο' => 'o', 'α' => 'a', 'ε' => 'e', 'ι' => 'i', 'κ' => 'k', 'ν' => 'v', 'ρ' => 'p',
                'τ' => 't', 'υ' => 'u', 'χ' => 'x',
                '0' => 'o', '1' => 'l', '3' => 'e', '5' => 's', '@' => 'a',
                _ => character
            });
        }

        return builder.ToString().Replace("rn", "m").Replace("vv", "w");
    }

    /// <summary>Optimal-string-alignment distance (Levenshtein + adjacent swaps).</summary>
    public static int EditDistance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++)
        {
            d[i, 0] = i;
        }

        for (var j = 0; j <= b.Length; j++)
        {
            d[0, j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                {
                    d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
                }
            }
        }

        return d[a.Length, b.Length];
    }
}
