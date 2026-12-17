using System.Buffers;

namespace WinOptimizer.Core.Features.Common.Utils;

public static class SearchHelper
{
    /// <summary>Parses text once for consumers that apply the same search to many rows.</summary>
    public static PreparedSearch Prepare(string? searchTerm) => string.IsNullOrWhiteSpace(searchTerm)
        ? default : new(searchTerm.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Matches every space-separated term against the supplied searchable fields.</summary>
    public readonly struct PreparedSearch
    {
        private readonly string[]? _terms;
        internal PreparedSearch(string[] terms) => _terms = terms;

        public bool Matches(ReadOnlySpan<string?> fields)
        {
            if (_terms is null) return true;
            Span<bool> matched = _terms.Length <= 128 ? stackalloc bool[_terms.Length] : new bool[_terms.Length];
            matched.Clear();
            int remaining = _terms.Length;
            foreach (var field in fields)
            {
                if (string.IsNullOrEmpty(field)) continue;
                MatchField(field, _terms, matched, ref remaining);
                if (remaining == 0) return true;
            }
            return remaining == 0;
        }

        private static void MatchField(string field, string[] terms, Span<bool> matched, ref int remaining)
        {
            char[]? rented = null;
            Span<char> lowercase = field.Length <= 256 ? stackalloc char[field.Length]
                : (rented = ArrayPool<char>.Shared.Rent(field.Length)).AsSpan(0, field.Length);
            try
            {
                var written = field.AsSpan().ToLowerInvariant(lowercase);
                for (int i = 0; i < terms.Length; i++)
                {
                    if (matched[i] || !lowercase[..written].Contains(terms[i].AsSpan(), StringComparison.Ordinal)) continue;
                    matched[i] = true;
                    remaining--;
                }
            }
            finally
            {
                if (rented is not null) ArrayPool<char>.Shared.Return(rented);
            }
        }
    }
}
