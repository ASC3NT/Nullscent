#nullable enable
using System;
using System.Collections.Generic;
using Nullscent.Rulesets.Mania.Objects;

namespace Nullscent.Gameplay
{
    // Auto produces input edges at chart time, even if a frame spans several edges.
    internal sealed class ManiaAutoplay
    {
        private readonly List<InputEdge> _edges = new();
        private readonly ManiaHitObject?[] _held;
        private int _next;

        private readonly record struct InputEdge(double Time, bool Pressed, ManiaHitObject Note);

        public ManiaAutoplay(IEnumerable<ManiaHitObject> notes, int keyCount)
        {
            _held = new ManiaHitObject?[keyCount];
            foreach (var note in notes)
            {
                if (note.Column < 0 || note.Column >= keyCount) continue;
                _edges.Add(new InputEdge(note.StartTime, true, note));
                _edges.Add(new InputEdge(note is HoldNote hold ? hold.EndTime : note.StartTime + 80, false, note));
            }
            _edges.Sort((a, b) =>
            {
                int time = a.Time.CompareTo(b.Time);
                return time != 0 ? time : a.Pressed.CompareTo(b.Pressed); // Release before the next press at the same time.
            });
        }

        public void Advance(double time, Action<int, double, bool> input)
        {
            while (_next < _edges.Count && _edges[_next].Time <= time)
            {
                var edge = _edges[_next++];
                int column = edge.Note.Column;
                if (edge.Pressed)
                {
                    if (_held[column] != null)
                        input(column, edge.Time, false);
                    _held[column] = edge.Note;
                    input(column, edge.Time, true);
                }
                else if (ReferenceEquals(_held[column], edge.Note))
                {
                    _held[column] = null;
                    input(column, edge.Time, false);
                }
            }
        }
    }
}
