using System.Text;

namespace Hl7FhirBridge.Core;

/// <summary>Decodes HL7 v2 escape sequences in leaf (subcomponent-level) values.</summary>
internal static class Hl7Escape
{
    public static string Decode(string value, Hl7Delimiters d)
    {
        var escape = d.Escape;
        if (value.IndexOf(escape) < 0) return value;

        var sb = new StringBuilder(value.Length);
        var i = 0;
        while (i < value.Length)
        {
            var c = value[i];
            if (c != escape)
            {
                sb.Append(c);
                i++;
                continue;
            }

            var close = value.IndexOf(escape, i + 1);
            if (close < 0)
            {
                // Unterminated escape: keep the rest verbatim.
                sb.Append(value, i, value.Length - i);
                break;
            }

            var code = value.AsSpan(i + 1, close - i - 1);
            char? replacement = code switch
            {
                "F" => d.Field,
                "S" => d.Component,
                "T" => d.Subcomponent,
                "R" => d.Repetition,
                "E" => d.Escape,
                _ => null,
            };

            if (replacement is { } r)
            {
                sb.Append(r);
            }
            else
            {
                // TODO: decode hex data (\Xhh..\), character set changes (\Cxxyy\, \Mxxyyzz\),
                // highlighting (\H\, \N\) and formatted-text commands (\.br\, \.sp\, \.in\, ...).
                // Until then, the sequence is passed through unchanged.
                sb.Append(value, i, close - i + 1);
            }

            i = close + 1;
        }

        return sb.ToString();
    }
}
