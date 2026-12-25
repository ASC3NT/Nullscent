#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Nullscent.Rulesets.Mania.Difficulty
{
    internal readonly record struct StrainNote(double Start, double End, int Column);

    public readonly record struct ManiaStarRatings(double Normal, double HalfTime, double DoubleTime)
    {
        public double AtRate(double rate)
        {
            if (!double.IsFinite(rate) || Math.Abs(rate - 1.0) < 1e-6) return Normal;
            if (Math.Abs(rate - 0.75) < 1e-6) return HalfTime;
            if (Math.Abs(rate - 1.5) < 1e-6) return DoubleTime;
            if (rate < 1.0)
                return Math.Max(0.0, Normal + (Normal - HalfTime) * ((rate - 1.0) / 0.25));
            return Math.Max(0.0, Normal + (DoubleTime - Normal) * ((rate - 1.0) / 0.50));
        }
    }

    // Adapted from ppy/osu mania difficulty version 20241007 (MIT).
    // See ThirdPartyNotices.md for source and attribution.
    internal static class ManiaStarCalculator
    {
        private const double SectionLength = 400;
        private const double PeakWeightDecay = 0.9;
        private const double IndividualDecay = 0.125;
        private const double OverallDecay = 0.30;
        private const double StarMultiplier = 0.018;

        public static ManiaStarRatings Calculate(IEnumerable<StrainNote> notes, int columns)
        {
            // Match the decoder's stable ordering before applying the ruleset's
            // historical sort, which can change the order within chords.
            var sortedNotes = notes.OrderBy(note => note.Start).ToArray();
            ManiaChordOrder.Sort(sortedNotes);
            return new ManiaStarRatings(
                CalculateAtRate(sortedNotes, columns, 1),
                CalculateAtRate(sortedNotes, columns, 0.75),
                CalculateAtRate(sortedNotes, columns, 1.5));
        }

        private static double CalculateAtRate(StrainNote[] notes, int columns, double rate)
        {
            if (notes.Length < 2)
                return 0;

            Span<double> individualByColumn = stackalloc double[columns];
            Span<StrainNote> previousByColumn = stackalloc StrainNote[columns];
            individualByColumn.Clear();
            previousByColumn.Fill(new StrainNote(double.NegativeInfinity, double.NegativeInfinity, -1));

            var peaks = new List<double>();
            double sectionEnd = Math.Ceiling(notes[1].Start / rate / SectionLength) * SectionLength;
            double peak = 0;
            double highestIndividual = 0;
            double overall = 1;

            // The first note supplies the first delta, but is not processed as a strain object.
            for (int i = 1; i < notes.Length; i++)
            {
                StrainNote note = notes[i];
                double start = note.Start / rate;
                double end = note.End / rate;
                double previousStart = notes[i - 1].Start / rate;
                double delta = (note.Start - notes[i - 1].Start) / rate;
                while (start > sectionEnd)
                {
                    if (peak > 0)
                        peaks.Add(peak);
                    peak = Decay(highestIndividual, sectionEnd - previousStart, IndividualDecay)
                        + Decay(overall, sectionEnd - previousStart, OverallDecay);
                    sectionEnd += SectionLength;
                    if (peak == 0 && start > sectionEnd)
                        sectionEnd = Math.Ceiling(start / SectionLength) * SectionLength;
                }

                double holdFactor = 1;
                bool overlapsRelease = false;
                double nearestRelease = Math.Abs(end - start);
                foreach (StrainNote previous in previousByColumn)
                {
                    overlapsRelease |= previous.End - start > 1 && end - previous.End > 1 && start - previous.Start > 1;
                    if (previous.End - end > 1 && start - previous.Start > 1)
                        holdFactor = 1.25;
                    nearestRelease = Math.Min(nearestRelease, Math.Abs(end - previous.End));
                }

                int column = note.Column;
                double lastInColumn = previousByColumn[column].Start;
                double columnDelta = double.IsNegativeInfinity(lastInColumn) ? start : start - lastInColumn;
                double individual = Decay(individualByColumn[column], columnDelta, IndividualDecay) + 2 * holdFactor;
                individualByColumn[column] = individual;
                highestIndividual = delta <= 1 ? Math.Max(highestIndividual, individual) : individual;

                double releaseBonus = overlapsRelease ? 1 / (1 + Math.Exp(0.27 * (30 - nearestRelease))) : 0;
                overall = Decay(overall, delta, OverallDecay) + (1 + releaseBonus) * holdFactor;
                peak = Math.Max(peak, highestIndividual + overall);
                previousByColumn[column] = new StrainNote(start, end, column);
            }

            peaks.Add(peak);
            peaks.Sort();
            double difficulty = 0;
            double weight = 1;
            for (int i = peaks.Count - 1; i >= 0; i--)
            {
                difficulty += peaks[i] * weight;
                weight *= PeakWeightDecay;
            }
            return difficulty * StarMultiplier;
        }

        private static double Decay(double strain, double elapsed, double factor) =>
            strain * Math.Pow(factor, elapsed / 1000);
    }
}
