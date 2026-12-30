namespace KinBar.Core.Services;

/// <summary>Place rows from the selected edge inward. All inputs are physical pixels.</summary>
public static class IslandLayout
{
    public readonly record struct Slot(int X, int Y);

    public static int UnifiedSignatureLeft(int screenLeft, int screenWidth, int slotOffset, int slotWidth) =>
        screenLeft + screenWidth / 2 - slotOffset - slotWidth / 2;

    public static int UnifiedSignatureLeftClamped(int boundsLeft, int boundsWidth, int barWidth,
        int slotOffset, int slotWidth, int margin = 6)
    {
        int ideal = UnifiedSignatureLeft(boundsLeft, boundsWidth, slotOffset, slotWidth);
        int minX = boundsLeft + margin;
        int maxX = Math.Max(minX, boundsLeft + boundsWidth - barWidth - margin);
        return Math.Clamp(ideal, minX, maxX);
    }

    // Lay out the two sides independently. A changing width on either side cannot move the anchor.
    public static Slot[] Signature(IReadOnlyList<int> widths, int center, int left, int available,
        int railY, int height, int gap, bool top)
    {
        if (center < 0 || center >= widths.Count)
            return Arrange(widths, left, available, railY, height, gap, top);

        var slots = new Slot[widths.Count];
        int sumWidths = widths.Sum();
        int gapCount = Math.Max(0, widths.Count - 1);
        int effectiveGap = gap;
        if (gapCount > 0 && sumWidths + gapCount * gap > available)
        {
            int tightGap = Math.Clamp((available - sumWidths) / gapCount, 4, gap);
            if (sumWidths + gapCount * tightGap <= available)
                effectiveGap = tightGap;
        }
        if (sumWidths + gapCount * effectiveGap <= available)
        {
            int leftTotal = 0;
            for (int i = 0; i < center; i++) leftTotal += widths[i] + effectiveGap;
            int rightTotal = 0;
            for (int i = center + 1; i < widths.Count; i++) rightTotal += widths[i] + effectiveGap;

            int idealAnchor = left + (available - widths[center]) / 2;
            int minAnchor = left + leftTotal;
            int maxAnchor = left + available - widths[center] - rightTotal;
            int anchorX = Math.Clamp(idealAnchor, minAnchor, maxAnchor);

            slots[center] = new Slot(anchorX, railY);
            int cur = anchorX - effectiveGap;
            for (int i = center - 1; i >= 0; i--)
            {
                slots[i] = new Slot(cur - widths[i], railY);
                cur -= widths[i] + effectiveGap;
            }
            cur = anchorX + widths[center] + effectiveGap;
            for (int i = center + 1; i < widths.Count; i++)
            {
                slots[i] = new Slot(cur, railY);
                cur += widths[i] + effectiveGap;
            }
            return slots;
        }

        int wrapAnchorX = left + (available - widths[center]) / 2;
        slots[center] = new Slot(wrapAnchorX, railY);
        var overflow = new List<int>();
        int edge = wrapAnchorX - gap;
        for (int i = center - 1; i >= 0; i--)
        {
            if (edge - widths[i] < left)
            {
                overflow.AddRange(Enumerable.Range(0, i + 1));
                break;
            }
            slots[i] = new Slot(edge - widths[i], railY);
            edge -= widths[i] + gap;
        }
        edge = wrapAnchorX + widths[center] + gap;
        for (int i = center + 1; i < widths.Count; i++)
        {
            if (edge + widths[i] > left + available)
            {
                overflow.AddRange(Enumerable.Range(i, widths.Count - i));
                break;
            }
            slots[i] = new Slot(edge, railY);
            edge += widths[i] + gap;
        }
        if (overflow.Count > 0)
        {
            int next = railY + (top ? 1 : -1) * (height + gap);
            var more = Arrange(overflow.Select(i => widths[i]).ToArray(), left, available, next, height, gap, top);
            for (int i = 0; i < more.Length; i++) slots[overflow[i]] = more[i];
        }
        return slots;
    }

    public static Slot[] Arrange(IReadOnlyList<int> widths, int left, int available,
        int railY, int height, int gap, bool top)
    {
        var positions = new Slot[widths.Count];
        int y = railY;
        for (int start = 0; start < widths.Count;)
        {
            int end = start + 1;
            int total = widths[start];
            while (end < widths.Count && total + gap + widths[end] <= available)
                total += gap + widths[end++];
            int x = left + Math.Max(0, (available - total) / 2);
            for (int i = start; i < end; i++)
            {
                positions[i] = new Slot(x, y);
                x += widths[i] + gap;
            }
            start = end;
            y += (top ? 1 : -1) * (height + gap);
        }
        return positions;
    }
}
