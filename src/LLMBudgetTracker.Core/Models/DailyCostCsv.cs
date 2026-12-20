using System.Globalization;
using System.Text;

namespace LLMBudgetTracker.Core.Models;

public static class DailyCostCsv
{
    private static readonly char[] CsvSpecialChars = [',', '"', '\r', '\n'];
    private static readonly char[] FormulaPrefixes = ['=', '+', '-', '@', '\t', '\r'];

    public static string Text(IEnumerable<DailyCostRow> rows)
    {
        var records = new List<string> { "date,model,spend" };
        foreach (var row in rows)
        {
            var date = EscapedField(row.Date);
            foreach (var part in row.Parts)
            {
                records.Add($"{date},{ModelField(part.Name)},{SpendField(part.Spend)}");
            }

            records.Add($"{date},Total,{SpendField(row.Total)}");
        }

        return string.Join("\r\n", records) + "\r\n";
    }

    private static string EscapedField(string value)
    {
        if (value.IndexOfAny(CsvSpecialChars) < 0)
        {
            return value;
        }

        return "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    private static string ModelField(string name)
    {
        var needsPrefix = name.Length > 0 && Array.IndexOf(FormulaPrefixes, name[0]) >= 0;
        return EscapedField(needsPrefix ? "'" + name : name);
    }

    private static string SpendField(double spend)
    {
        if (spend == 0)
        {
            return "0.0";
        }

        var text = spend.ToString("G17", CultureInfo.InvariantCulture);
        var eIdx = text.IndexOfAny(['e', 'E']);
        if (eIdx < 0)
        {
            return text;
        }

        var mantissaPart = text[..eIdx];
        var exponent = int.Parse(text[(eIdx + 1)..], CultureInfo.InvariantCulture);
        var isNegative = mantissaPart.StartsWith('-');
        var unsignedMantissa = isNegative ? mantissaPart[1..] : mantissaPart;
        var parts = unsignedMantissa.Split('.');
        var digits = string.Concat(parts);
        var point = parts[0].Length + exponent;
        var sign = isNegative ? "-" : "";

        if (point <= 0)
        {
            return sign + "0." + new string('0', -point) + digits;
        }

        if (point >= digits.Length)
        {
            return sign + digits + new string('0', point - digits.Length);
        }

        return sign + digits[..point] + "." + digits[point..];
    }
}
