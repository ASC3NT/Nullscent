using System;

namespace Nullscent.Rulesets.Mania.Difficulty
{
    // Match the tie ordering of ppy/osu's LegacySortHelper. Array.Sort in current
    // .NET partitions differently, which can change SR for coincident LN heads.
    internal static class ManiaChordOrder
    {
        public static void Sort(Span<StrainNote> notes) => SortPartition(notes, 32);

        private static void SortPartition(Span<StrainNote> notes, int budget)
        {
            while (notes.Length > 1)
            {
                if (budget-- == 0)
                {
                    HeapSort(notes);
                    return;
                }

                int middle = (notes.Length - 1) / 2;
                int left = 0;
                int right = notes.Length - 1;
                SwapIfOutOfOrder(notes, left, middle);
                SwapIfOutOfOrder(notes, left, right);
                SwapIfOutOfOrder(notes, middle, right);
                double pivot = Math.Round(notes[middle].Start);

                do
                {
                    while (Math.Round(notes[left].Start) < pivot) left++;
                    while (Math.Round(notes[right].Start) > pivot) right--;
                    if (left > right)
                        break;
                    if (left < right)
                        (notes[left], notes[right]) = (notes[right], notes[left]);
                    left++;
                    right--;
                } while (left <= right);

                Span<StrainNote> lower = notes[..(right + 1)];
                Span<StrainNote> upper = notes[left..];
                if (lower.Length <= upper.Length)
                {
                    SortPartition(lower, budget);
                    notes = upper;
                }
                else
                {
                    SortPartition(upper, budget);
                    notes = lower;
                }
            }
        }

        private static void SwapIfOutOfOrder(Span<StrainNote> notes, int first, int second)
        {
            if (Math.Round(notes[first].Start) > Math.Round(notes[second].Start))
                (notes[first], notes[second]) = (notes[second], notes[first]);
        }

        private static void HeapSort(Span<StrainNote> notes)
        {
            for (int i = notes.Length / 2 - 1; i >= 0; i--)
                Sink(notes, i);
            for (int last = notes.Length - 1; last > 0; last--)
            {
                (notes[0], notes[last]) = (notes[last], notes[0]);
                Sink(notes[..last], 0);
            }
        }

        private static void Sink(Span<StrainNote> heap, int index)
        {
            StrainNote value = heap[index];
            for (int child = 2 * index + 1; child < heap.Length; child = 2 * index + 1)
            {
                if (child + 1 < heap.Length && Math.Round(heap[child].Start) < Math.Round(heap[child + 1].Start))
                    child++;
                if (Math.Round(value.Start) >= Math.Round(heap[child].Start))
                    break;
                heap[index] = heap[child];
                index = child;
            }
            heap[index] = value;
        }
    }
}
