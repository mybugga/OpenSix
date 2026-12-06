namespace OpenSix.Core.Resources;

/// <summary>
/// The unstable introsort of the Microsoft C++ standard library (std::sort): insertion sort for up to 32 elements,
/// quicksort partitioning around a median of three (or Tukey's ninther above 40 elements), and heap sort after
/// 1.5 log2(N) divisions. Rockstar's resource tools order blocks this way, so equal-sized blocks keep its order.
/// </summary>
static class IntroSort
{
    const int InsertionSortMax = 32;

    public static void Sort<T>(Span<T> items, Func<T, T, bool> less) => Sort(items, items.Length, less);

    static void Sort<T>(Span<T> items, int ideal, Func<T, T, bool> less)
    {
        while (true)
        {
            if (items.Length <= InsertionSortMax)
            {
                InsertionSort(items, less);
                return;
            }
            if (ideal <= 0)
            {
                HeapSort(items, less);
                return;
            }
            var (first, last) = Partition(items, less);
            ideal = (ideal >> 1) + (ideal >> 2);
            if (first < items.Length - last)
            {
                Sort(items[..first], ideal, less);
                items = items[last..];
            }
            else
            {
                Sort(items[last..], ideal, less);
                items = items[..first];
            }
        }
    }

    static void InsertionSort<T>(Span<T> items, Func<T, T, bool> less)
    {
        for (int mid = 1; mid < items.Length; mid++)
        {
            T value = items[mid];
            int hole = mid;
            if (less(value, items[0]))
            {
                items[..mid].CopyTo(items[1..]);
                items[0] = value;
                continue;
            }
            for (int previous = hole - 1; less(value, items[previous]); hole = previous, previous--)
                items[hole] = items[previous];
            items[hole] = value;
        }
    }

    static void Median3<T>(Span<T> items, int first, int mid, int last, Func<T, T, bool> less)
    {
        if (less(items[mid], items[first]))
            Swap(items, mid, first);
        if (less(items[last], items[mid]))
        {
            Swap(items, last, mid);
            if (less(items[mid], items[first]))
                Swap(items, mid, first);
        }
    }

    static void GuessMedian<T>(Span<T> items, int first, int mid, int last, Func<T, T, bool> less)
    {
        int count = last - first;
        if (count > 40)
        {
            int step = (count + 1) >> 3;
            int twoStep = step << 1;
            Median3(items, first, first + step, first + twoStep, less);
            Median3(items, mid - step, mid, mid + step, less);
            Median3(items, last - twoStep, last - step, last, less);
            Median3(items, first + step, mid, last - step, less);
        }
        else
            Median3(items, first, mid, last, less);
    }

    static (int First, int Last) Partition<T>(Span<T> items, Func<T, T, bool> less)
    {
        int first = 0, end = items.Length;
        int mid = end >> 1;
        GuessMedian(items, first, mid, end - 1, less);
        int pivotFirst = mid, pivotLast = mid + 1;
        while (pivotFirst > first && !less(items[pivotFirst - 1], items[pivotFirst]) && !less(items[pivotFirst], items[pivotFirst - 1]))
            pivotFirst--;
        while (pivotLast < end && !less(items[pivotLast], items[pivotFirst]) && !less(items[pivotFirst], items[pivotLast]))
            pivotLast++;

        int greaterFirst = pivotLast, lessLast = pivotFirst;
        while (true)
        {
            for (; greaterFirst < end; greaterFirst++)
            {
                if (less(items[pivotFirst], items[greaterFirst]))
                    continue;
                if (less(items[greaterFirst], items[pivotFirst]))
                    break;
                if (pivotLast != greaterFirst)
                    Swap(items, pivotLast, greaterFirst);
                pivotLast++;
            }
            for (; first < lessLast; lessLast--)
            {
                if (less(items[lessLast - 1], items[pivotFirst]))
                    continue;
                if (less(items[pivotFirst], items[lessLast - 1]))
                    break;
                if (--pivotFirst != lessLast - 1)
                    Swap(items, pivotFirst, lessLast - 1);
            }
            if (lessLast == first && greaterFirst == end)
                return (pivotFirst, pivotLast);
            if (lessLast == first)
            {
                if (pivotLast != greaterFirst)
                    Swap(items, pivotFirst, pivotLast);
                pivotLast++;
                Swap(items, pivotFirst, greaterFirst);
                pivotFirst++;
                greaterFirst++;
            }
            else if (greaterFirst == end)
            {
                if (--lessLast != --pivotFirst)
                    Swap(items, lessLast, pivotFirst);
                Swap(items, pivotFirst, --pivotLast);
            }
            else
                Swap(items, greaterFirst++, --lessLast);
        }
    }

    static void HeapSort<T>(Span<T> items, Func<T, T, bool> less)
    {
        int count = items.Length;
        for (int hole = count >> 1; hole > 0;)
        {
            hole--;
            PopHeapHoleByIndex(items, hole, count, items[hole], less);
        }
        for (int last = count; last > 1; last--)
        {
            T value = items[last - 1];
            items[last - 1] = items[0];
            PopHeapHoleByIndex(items, 0, last - 1, value, less);
        }
    }

    static void PopHeapHoleByIndex<T>(Span<T> items, int hole, int bottom, T value, Func<T, T, bool> less)
    {
        int top = hole, index = hole;
        int maxSequenceNonLeaf = (bottom - 1) >> 1;
        while (index < maxSequenceNonLeaf)
        {
            index = 2 * index + 2;
            if (less(items[index], items[index - 1]))
                index--;
            items[hole] = items[index];
            hole = index;
        }
        if (index == maxSequenceNonLeaf && bottom % 2 == 0)
        {
            items[hole] = items[bottom - 1];
            hole = bottom - 1;
        }
        for (int parent = (hole - 1) >> 1; top < hole && less(items[parent], value); parent = (hole - 1) >> 1)
        {
            items[hole] = items[parent];
            hole = parent;
        }
        items[hole] = value;
    }

    static void Swap<T>(Span<T> items, int a, int b) => (items[a], items[b]) = (items[b], items[a]);
}
