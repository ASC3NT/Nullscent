using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Nullscent.UI;

internal sealed class BeatmapSearch
{
    private static readonly Regex tokenPattern = new(@"(?:[^\s""]+|""[^""]*"")+", RegexOptions.Compiled);
    private static readonly Regex filterPattern = new(@"^(keys|key|od|hp|bpm|stars|sr|length|objects)(<=|>=|!=|=|<|>)(.+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private readonly List<(string Field, string Operator, double Value)> _filters = new();
    private readonly List<(string Field, string Value)> _words = new();
    private readonly double _rate;

    internal BeatmapSearch(string query, double rate = 1.0)
    {
        _rate = double.IsFinite(rate) && rate > 0 ? rate : 1.0;
        foreach (Match match in tokenPattern.Matches(query))
        {
            string token = match.Value.Replace("\"", "");
            var filter = filterPattern.Match(token);
            if (filter.Success && double.TryParse(filter.Groups[3].Value.Replace(',', '.'), NumberStyles.Float,
                CultureInfo.InvariantCulture, out double number) && double.IsFinite(number))
                _filters.Add((filter.Groups[1].Value.ToLowerInvariant(), filter.Groups[2].Value, number));
            else if (token.StartsWith("tag:", StringComparison.OrdinalIgnoreCase) || token.StartsWith("tag=", StringComparison.OrdinalIgnoreCase))
                _words.Add(("tag", token[4..]));
            else if (token.Length > 0)
                _words.Add(("", token));
        }
    }

    internal bool Matches(BeatmapSet set, BeatmapDifficulty difficulty)
    {
        foreach (var (field, value) in _words)
        {
            bool Has(string text) => text.Contains(value, StringComparison.OrdinalIgnoreCase);
            if (field == "tag")
            {
                if (value.Length == 0 || !Has(difficulty.Tags)) return false;
            }
            else if (!Has(set.Title) && !Has(set.TitleUnicode) && !Has(set.Artist) && !Has(set.ArtistUnicode) &&
                !Has(set.Creator) && !Has(difficulty.DifficultyName) && !Has(difficulty.Tags))
                return false;
        }

        foreach (var (field, op, value) in _filters)
        {
            double? chartValue = field switch
            {
                "keys" or "key" => difficulty.KeyCount,
                "od" => difficulty.OverallDifficulty,
                "hp" => difficulty.HPDrainRate,
                "bpm" => difficulty.BPM,
                "length" => difficulty.Length / 1000.0,
                "objects" => difficulty.ObjectCount,
                _ => difficulty.StarRatings?.AtRate(_rate)
            };
            if (chartValue is not double actual) return false;
            bool equal = Math.Abs(actual - value) < 0.00001;
            if (!(op switch
            {
                "=" => equal,
                "!=" => !equal,
                "<" => actual < value && !equal,
                "<=" => actual < value || equal,
                ">" => actual > value && !equal,
                ">=" => actual > value || equal,
                _ => false
            }))
                return false;
        }
        return true;
    }
}
