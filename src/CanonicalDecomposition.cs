using System.Text;
using System.Globalization;

// Build form D data only for assemblies that actually need the operation.
// Generate recursive decompositions from the build runtime and derive a dense
// canonical ordering by observing pairs rather than shipping another Unicode DB.
static class CanonicalDecomposition
{
    static readonly Lazy<string> table = new(Build);
    public static string Data => table.Value;

    static int Compare(string a, string b)
    {
        if (a == b) return 0;
        if (!(a + b).IsNormalized(NormalizationForm.FormD)) return 1;
        return (b + a).IsNormalized(NormalizationForm.FormD) ? 0 : -1;
    }

    static string Build()
    {
        if ("é".Normalize(NormalizationForm.FormD) != "e\u0301")
            throw new InvalidDataException("Form D requires Unicode normalization on the build machine.");
        var decomposed = new Dictionary<int,string>();
        var marks = new List<string>();
        for (int i = 0; i <= 0x10ffff; i++)
        {
            // Hangul syllables are decomposed algorithmically by the runtime.
            if (!Rune.IsValid(i) || i is >= 0xac00 and <= 0xd7a3 or 0xfffe) continue;
            var category = Rune.GetUnicodeCategory(new Rune(i));
            if (category is UnicodeCategory.OtherNotAssigned or UnicodeCategory.PrivateUse) continue;
            string scalar = char.ConvertFromUtf32(i);
            string normalized = scalar.Normalize(NormalizationForm.FormD);
            if (scalar != normalized) decomposed.Add(i, normalized);
            else if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.SpacingCombiningMark &&
                (Compare(scalar, "\u0334") != 0 || Compare(scalar, "\u0345") != 0)) marks.Add(scalar);
        }
        marks.Sort(Compare);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, true);
        writer.Write(decomposed.Count);
        foreach (var pair in decomposed) { writer.Write(pair.Key); writer.Write(pair.Value); }
        writer.Write(marks.Count);
        byte rank = 0;
        for (int i = 0; i < marks.Count; i++)
        {
            if (i == 0 || Compare(marks[i-1], marks[i]) != 0) rank = checked((byte)(rank + 1));
            writer.Write(char.ConvertToUtf32(marks[i], 0));
            writer.Write(rank);
        }
        return Convert.ToBase64String(stream.ToArray());
    }
}
