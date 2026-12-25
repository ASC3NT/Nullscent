#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using Nullscent.Rulesets.Mania.Objects;

namespace Nullscent.Rulesets.Mania.Replays
{
    internal static class ReplaySelfTests
    {
        public static void RunAll()
        {
            // 1. Autoplay generates a standard ManiaReplay and plays back through ManiaReplayPlayer
            var objects = new List<ManiaHitObject>
            {
                new Note { StartTime = 1000, Column = 0 },
                new Note { StartTime = 1000, Column = 3 },
                new HoldNote { StartTime = 1500, EndTime = 2000, Column = 1 },
                new Note { StartTime = 2000, Column = 1 } // Adjacent to LN end in same column
            };
            var autoReplay = ManiaReplayPlayer.GenerateAutoReplay(objects, 4, beatmapHash: "hash1", title: "Test", rate: 1.0);
            Check(autoReplay.IsAutoplay && autoReplay.SourceFormat == "auto" && autoReplay.Frames.Count > 0,
                "Autoplay generates a standard ManiaReplay");

            var player = new ManiaReplayPlayer(autoReplay, 4);
            var events = new List<(int Col, double Time, bool Pressed)>();
            player.Advance(3000, (c, t, p) => events.Add((c, t, p)));

            Check(events.Exists(e => e.Col == 0 && e.Time == 1000 && e.Pressed)
                && events.Exists(e => e.Col == 3 && e.Time == 1000 && e.Pressed),
                "Replay player emits simultaneous chord presses");
            int relIdx = events.FindIndex(e => e.Col == 1 && e.Time == 2000 && !e.Pressed);
            int pressIdx = events.FindIndex(e => e.Col == 1 && e.Time == 2000 && e.Pressed);
            Check(relIdx >= 0 && pressIdx > relIdx,
                "Auto replay releases previous LN before pressing adjacent note at identical timestamp");

            // 2. Native .nsr codec round-trip (Save + Load)
            string nsrPath = Path.Combine(Path.GetTempPath(), $"ns-replay-test-{Guid.NewGuid():N}.nsr");
            try
            {
                autoReplay.PlayerName = "Tester";
                autoReplay.Score = 987654;
                autoReplay.Accuracy = 99.45;
                autoReplay.UnstableRate = 72.3;
                NsrReplayCodec.Save(nsrPath, autoReplay);
                var loaded = NsrReplayCodec.Load(nsrPath);
                Check(loaded.SourceFormat == "nsr" && loaded.BeatmapHash == "hash1" && loaded.PlayerName == "Tester"
                    && loaded.Score == 987654 && loaded.Frames.Count == autoReplay.Frames.Count
                    && loaded.Frames[0] == autoReplay.Frames[0],
                    ".nsr replay codec preserves metadata and frames across GZip round-trip");
            }
            finally { if (File.Exists(nsrPath)) File.Delete(nsrPath); }

            // 3. Legacy .osr frame stream parsing (w|x|y|z -> bitmask, sentinel -12345, dummy frames)
            var osrFrames = new List<ManiaReplayFrame>();
            OsrReplayDecoder.ParseFrames("0|256|-500|0,100|256|-500|0,900|5|0|0,100|0|0|0,50|2|0|0,-12345|0|0|99999", osrFrames);
            Check(osrFrames.Count == 3
                && osrFrames[0] == new ManiaReplayFrame(1000, 5)
                && osrFrames[1] == new ManiaReplayFrame(1100, 0)
                && osrFrames[2] == new ManiaReplayFrame(1150, 2),
                ".osr frame parser decodes mania bitmasks and skips dummy/sentinel frames");

            // 4. Recorder deduplicates identical masks
            var rec = new ManiaReplayRecorder();
            rec.Record(0, 500, true);
            rec.Record(0, 505, true); // duplicate press ignored
            rec.Record(2, 510, true);
            rec.Record(0, 550, false);
            Check(rec.Frames.Count == 3 && rec.Frames[0].KeyBitmask == 1 && rec.Frames[1].KeyBitmask == 5 && rec.Frames[2].KeyBitmask == 4,
                "ManiaReplayRecorder records only bitmask transitions");

            Console.WriteLine("[ReplayTests] .nsr codec, .osr parser, Auto-as-Replay, and recorder checks passed.");
        }

        private static void Check(bool condition, string scenario)
        {
            if (!condition) throw new InvalidOperationException($"Replay regression: {scenario}");
        }
    }
}
