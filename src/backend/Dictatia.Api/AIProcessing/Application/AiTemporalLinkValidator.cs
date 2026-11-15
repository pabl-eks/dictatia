using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Dictatia.Api.AIProcessing.Application;

/// <summary>Checks an optional deadline's owner using exact source clauses, never array proximity.</summary>
internal static class AiTemporalLinkValidator
{
    private static readonly Regex Tokens = new(@"[\p{L}\p{N}]+", RegexOptions.CultureInvariant);
    private static readonly Regex NamedRecipient = new(@"\b(?:a|to|for)\s+(?<name>\p{Lu}[\p{L}]+(?:\s+\p{Lu}[\p{L}]+)*)", RegexOptions.CultureInvariant);
    private static readonly Regex Pronoun = new(@"\b((se|me|te)\s+l[oa]s?|es[ae]\s+(respuesta|env[ií]o)|l[oa]s?\s+enviar[eé]|them|it)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly HashSet<string> Generic = new(("de del la el los las un una unos unas a al en con para por sobre que y o si se lo le les me mi su sus " +
        "yo nosotros nuestro nuestra antes despues como tarde dentro dia dias semana semanas lunes martes miercoles jueves viernes sabado domingo " +
        "hoy ayer manana viene proximo diez uno dos tres cuatro cinco seis siete ocho nueve " +
        "enviar enviare enviaremos enviamos mandare mandar preparar preparare oferta ofertas cliente clientes " +
        "the a an of to for and or with in on at before after next this last day days week weeks " +
        "i we will send sending sent offer quotation customer agreed requested").Split(' '), StringComparer.Ordinal);

    public static bool SupportsOwner(IReadOnlyList<AiExtractedCommercialItem> items, int sourceIndex, int ownerIndex)
    {
        if (sourceIndex < 0 || sourceIndex >= items.Count || ownerIndex < 0 || ownerIndex >= items.Count) return false;
        var source = items[sourceIndex];
        var owner = items[ownerIndex];
        if (source.ClipId != owner.ClipId) return false;
        // Historical interpretations nested on their own action retain their identity.
        if (sourceIndex == ownerIndex) return owner.Kind is "PENDING_ACTION" or "COMMITMENT";
        if (owner.Kind is not ("PENDING_ACTION" or "COMMITMENT") ||
            !source.Evidence.Contains(source.Text, StringComparison.OrdinalIgnoreCase)) return false;

        var candidates = items.Select((item, index) => (item, index))
            .Where(value => value.item.ClipId == source.ClipId && value.item.Kind is "PENDING_ACTION" or "COMMITMENT").ToArray();
        var context = OwningClause(source.Evidence, source.Text);
        var ignored = items.Where(item => item.ClipId == source.ClipId && item.Kind is "CONTACT_MENTION" or "CUSTOMER_MENTION")
            .SelectMany(item => Words(item.Text)).ToHashSet(StringComparer.Ordinal);
        foreach (var phrase in items.Where(item => item.ClipId == source.ClipId && item.Kind is "DATE" or "FOLLOW_UP"))
            ignored.UnionWith(Words(phrase.Text));
        foreach (var candidate in candidates)
            foreach (Match recipient in NamedRecipient.Matches(candidate.item.Evidence))
                ignored.UnionWith(Words(recipient.Groups["name"].Value));
        var contextWords = Words(context).Where(word => !Generic.Contains(word) && !ignored.Contains(word)).ToHashSet(StringComparer.Ordinal);
        var ranked = candidates.Select(candidate =>
        {
            var words = Words(candidate.item.Evidence).Where(word => !Generic.Contains(word) && !ignored.Contains(word)).ToHashSet(StringComparer.Ordinal);
            var shared = contextWords.Intersect(words).Count();
            // Exact shared wording is strong evidence only with an action/object anchor.
            var exactClause = context.Contains(candidate.item.Evidence, StringComparison.OrdinalIgnoreCase) ||
                candidate.item.Evidence.Contains(context, StringComparison.OrdinalIgnoreCase);
            // Historical providers may quote the whole clip on every item. In that
            // case use supported object words from normalized text to distinguish
            // actions, without requiring literal equality with that text.
            var supportedTextAnchors = Words(candidate.item.Text).Where(word => words.Contains(word) && contextWords.Contains(word))
                .Distinct(StringComparer.Ordinal).Count();
            var score = shared == 0 ? 0 : shared + (exactClause ? 100 : 0) + supportedTextAnchors * 10;
            return (candidate.index, score);
        }).OrderByDescending(value => value.score).ToArray();
        if (ranked.Length == 0 || ranked[0].index != ownerIndex || ranked[0].score == 0) return false;
        return ranked.Length == 1 || ranked[0].score > ranked[1].score;
    }

    private static string OwningClause(string evidence, string phrase)
    {
        var at = evidence.IndexOf(phrase, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return string.Empty;
        var separators = new[] { '.', ';', '!', '?' };
        var start = at == 0 ? 0 : evidence.LastIndexOfAny(separators, at - 1) + 1;
        var end = evidence.IndexOfAny(separators, at + phrase.Length);
        if (end < 0) end = evidence.Length;
        var clause = evidence[start..end].Trim();
        if (start > 0 && Pronoun.IsMatch(clause))
        {
            var precedingEnd = start - 1;
            start = precedingEnd > 0 ? evidence.LastIndexOfAny(separators, precedingEnd - 1) + 1 : 0;
        }
        return evidence[start..end].Trim();
    }

    private static IEnumerable<string> Words(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var normalized = new string(decomposed.Where(character => CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark).ToArray())
            .ToLowerInvariant();
        return Tokens.Matches(normalized).Select(match => match.Value).Where(word => word.Length > 2);
    }
}
