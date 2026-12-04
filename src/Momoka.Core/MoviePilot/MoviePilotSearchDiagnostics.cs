using System.Text.Json;

namespace Momoka.MoviePilot;

/// <summary>A detached projection of the server's completed search diagnosis.</summary>
public sealed record MoviePilotSearchDiagnostics(
    bool PageOnly, int Candidates, int Retained,
    IReadOnlyList<MoviePilotSearchDiagnosticSite> Sites,
    IReadOnlyList<MoviePilotSearchDiagnosticRejection> Rejections,
    IReadOnlyList<MoviePilotSearchDiagnosticWarning> Warnings)
{
    // MoviePilot v3.3.0 39e6617a: app/schemas/search.py (SearchDiagnostics) and
    // app/chain/search/manual.py (_page_events). Optional diagnostics must never break valid results.
    internal static MoviePilotSearchDiagnostics? Parse(JsonElement value, int resultCount)
    {
        if (!Count(value, "version", out var version) || version != 1
            || MoviePilotTransfer.Text(value, "search_id") is not { Length: > 0 and <= 128 }
            || MoviePilotTransfer.Text(value, "scope") is not ("page" or "search")
            || !value.TryGetProperty("stage_counts", out var counts)
            || !Count(counts, "candidates", out var candidates) || !Count(counts, "retained", out var retained)
            || retained != resultCount || retained > candidates) return null;

        return new(
            MoviePilotTransfer.Text(value, "scope") == "page", candidates, retained,
            Array(value, "searched_sites").Where(site => Count(site, "raw_count", out _)
                && site.TryGetProperty("attempted", out var attempted) && attempted.ValueKind is JsonValueKind.True or JsonValueKind.False)
                .Select(site => new MoviePilotSearchDiagnosticSite(Label(site, "site_name"),
                    MoviePilotTransfer.Bool(site, "attempted"), Outcome(site), site.GetProperty("raw_count").GetInt32())).ToArray(),
            Array(value, "rejection_reasons").Where(row => Count(row, "count", out var count) && count > 0)
                .Select(row => new MoviePilotSearchDiagnosticRejection(Rejection(row), row.GetProperty("count").GetInt32())).ToArray(),
            Array(value, "warnings").Select(row => new MoviePilotSearchDiagnosticWarning(Warning(row), Label(row, "rule_group"))).ToArray());
    }

    private static IEnumerable<JsonElement> Array(JsonElement value, string property) =>
        value.TryGetProperty(property, out var rows) && rows.ValueKind == JsonValueKind.Array
            ? rows.EnumerateArray().Take(256).Where(row => row.ValueKind == JsonValueKind.Object)
            : [];

    private static bool Count(JsonElement value, string key, out int count)
    {
        count = 0;
        return value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var field)
            && field.ValueKind == JsonValueKind.Number && field.TryGetInt32(out count) && count >= 0;
    }

    // Only short labels, no request details, raw rules, IDs, errors or arbitrary server text.
    private static string Label(JsonElement value, string field)
    {
        var label = MoviePilotTransfer.Text(value, field);
        return label.Length <= 100 && label.All(character => char.IsLetterOrDigit(character)
                || character is ' ' or '-' or '_' or '(' or ')' or '（' or '）' or '·')
            && MoviePilotDisplayText.CanDisplay(label) ? label.Trim() : "";
    }

    private static string Outcome(JsonElement site) => MoviePilotTransfer.Text(site, "outcome") switch
    {
        "success" => "success",
        "empty" => "empty",
        "error" => "error",
        "cooldown" => "cooldown",
        _ => "unknown"
    };

    private static string Rejection(JsonElement row) => MoviePilotTransfer.Text(row, "code") switch
    {
        "filter_params" => "filter_params",
        "filter_rules" => "filter_rules",
        "title_missing" => "title_missing",
        "scope_mismatch" => "scope_mismatch",
        "identity_mismatch" => "identity_mismatch",
        "type_mismatch" => "type_mismatch",
        "caller_filter" => "caller_filter",
        "duplicate" => "duplicate",
        _ => ""
    };

    private static string Warning(JsonElement row) => MoviePilotTransfer.Text(row, "code") switch
    {
        "rule_group_not_applicable" => "rule_group_not_applicable",
        "rule_group_missing" => "rule_group_missing",
        "rule_id_invalid" => "rule_id_invalid",
        "rule_id_missing" => "rule_id_missing",
        "rule_syntax_invalid" => "rule_syntax_invalid",
        "provider_error" => "provider_error",
        "provider_cooldown" => "provider_cooldown",
        "provider_outcome_unknown" => "provider_outcome_unknown",
        _ => ""
    };
}

public sealed record MoviePilotSearchDiagnosticSite(string Name, bool Attempted, string Outcome, int RawCount);
public sealed record MoviePilotSearchDiagnosticRejection(string Code, int Count);
public sealed record MoviePilotSearchDiagnosticWarning(string Code, string RuleGroup);
