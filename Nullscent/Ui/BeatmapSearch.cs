#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using Nullscent.Core.Library;
using Nullscent.Core.PlayerData;

namespace Nullscent.UI;

internal sealed class BeatmapSearch
{
    private static readonly Regex tokenPattern = new(@"(?:[^\s""]+|""[^""]*"")+", RegexOptions.Compiled);
    private static readonly Regex filterPattern = new(@"^(keys|key|od|hp|bpm|stars|sr|length|objects|taps|tap|lns|longnotes|ln|lnratio|acc|accuracy|attempts|plays)(<=|>=|!=|=|<|>)(.+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private readonly List<(string Field, string Operator, double Value)> _filters = new();
    private readonly List<(string Field, string Value)> _words = new();
    private readonly double _rate;
    private readonly IReadOnlyDictionary<string, BeatmapPracticeAggregate>? _practiceIndex;

    internal BeatmapSearch(string query, double rate = 1.0, IReadOnlyDictionary<string, BeatmapPracticeAggregate>? practiceIndex = null)
    {
        _rate = double.IsFinite(rate) && rate > 0 ? rate : 1.0;
        _practiceIndex = practiceIndex;
        foreach (Match match in tokenPattern.Matches(query))
        {
            string token = match.Value.Replace("\"", "");
            var filter = filterPattern.Match(token);
            string rawNum = filter.Success ? filter.Groups[3].Value.Trim().TrimEnd('%').Replace(',', '.') : string.Empty;
            if (filter.Success && double.TryParse(rawNum, NumberStyles.Float,
                CultureInfo.InvariantCulture, out double number) && double.IsFinite(number))
                _filters.Add((filter.Groups[1].Value.ToLowerInvariant(), filter.Groups[2].Value, number));
            else if (token.StartsWith("tag:", StringComparison.OrdinalIgnoreCase) || token.StartsWith("tag=", StringComparison.OrdinalIgnoreCase))
                _words.Add(("tag", token[4..]));
            else if (token.StartsWith("collection:", StringComparison.OrdinalIgnoreCase) || token.StartsWith("collection=", StringComparison.OrdinalIgnoreCase))
                _words.Add(("collection", token[11..]));
            else if (token.StartsWith("col:", StringComparison.OrdinalIgnoreCase) || token.StartsWith("col=", StringComparison.OrdinalIgnoreCase))
                _words.Add(("collection", token[4..]));
            else if (token.StartsWith("source:", StringComparison.OrdinalIgnoreCase) || token.StartsWith("source=", StringComparison.OrdinalIgnoreCase))
                _words.Add(("source", token[7..]));
            else if (token.StartsWith("played:", StringComparison.OrdinalIgnoreCase) || token.StartsWith("played=", StringComparison.OrdinalIgnoreCase))
                _words.Add(("played", token[7..]));
            else if (token.Equals("unplayed", StringComparison.OrdinalIgnoreCase))
                _words.Add(("played", "no"));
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
            else if (field == "collection")
            {
                if (value.Length == 0 || difficulty.Collections.Count == 0) return false;
                bool matchedCol = false;
                for (int i = 0; i < difficulty.Collections.Count; i++)
                {
                    if (Has(difficulty.Collections[i])) { matchedCol = true; break; }
                }
                if (!matchedCol) return false;
            }
            else if (field == "source")
            {
                string srcName = difficulty.PrimarySource switch
                {
                    LibraryProviderKind.OsuStable => "stable",
                    LibraryProviderKind.OsuLazer => "lazer",
                    LibraryProviderKind.CustomFolder => "folder",
                    _ => "local"
                };
                if (!srcName.Contains(value, StringComparison.OrdinalIgnoreCase)) return false;
            }
            else if (field == "played")
            {
                bool isPlayed = AsyncLibraryQueryEngine.TryLookupPractice(difficulty, _practiceIndex, out var agg) && agg.AttemptCount > 0;
                bool wantPlayed = value.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
                                  value.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                                  value == "1";
                bool wantUnplayed = value.Equals("no", StringComparison.OrdinalIgnoreCase) ||
                                    value.Equals("false", StringComparison.OrdinalIgnoreCase) ||
                                    value == "0";
                if (wantPlayed && !isPlayed) return false;
                if (wantUnplayed && isPlayed) return false;
            }
            else if (!Has(set.Title) && !Has(set.TitleUnicode) && !Has(set.Artist) && !Has(set.ArtistUnicode) &&
                !Has(set.Creator) && !Has(difficulty.DifficultyName) && !Has(difficulty.Tags))
                return false;
        }

        foreach (var (field, op, value) in _filters)
        {
            double? chartValue;
            if (field is "acc" or "accuracy")
            {
                chartValue = AsyncLibraryQueryEngine.TryLookupPractice(difficulty, _practiceIndex, out var agg) && agg.AttemptCount > 0
                    ? agg.BestAccuracy : null;
            }
            else if (field is "attempts" or "plays")
            {
                chartValue = AsyncLibraryQueryEngine.TryLookupPractice(difficulty, _practiceIndex, out var agg)
                    ? agg.AttemptCount : 0.0;
            }
            else
            {
                chartValue = field switch
                {
                    "keys" or "key" => difficulty.KeyCount,
                    "od" => difficulty.OverallDifficulty,
                    "hp" => difficulty.HPDrainRate,
                    "bpm" => difficulty.BPM,
                    "length" => difficulty.Length / 1000.0,
                    "objects" => difficulty.ObjectCount,
                    "taps" or "tap" => difficulty.TapNoteCount.HasValue ? difficulty.TapNoteCount.Value : null,
                    "lns" or "longnotes" => difficulty.LongNoteCount.HasValue ? difficulty.LongNoteCount.Value : null,
                    "ln" or "lnratio" => difficulty.LongNoteRatio,
                    _ => difficulty.StarRatings?.AtRate(_rate)
                };
            }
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
