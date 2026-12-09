namespace ChoirLauncher.Core;

public static class ModListDragGeometry
{
    public static double ScrollDelta(double pointerY, double viewportHeight)
    {
        if (viewportHeight <= 0 || pointerY < 0 || pointerY >= viewportHeight) return 0;
        var zone = Math.Min(56, viewportHeight / 3);
        var distance = Math.Min(pointerY, viewportHeight - pointerY);
        if (distance >= zone) return 0;

        var strength = 1 - distance / zone;
        var speed = 1 + 27 * strength * strength;
        return pointerY < viewportHeight / 2 ? -speed : speed;
    }

    public static bool? BeforeRow(double pointerY, double rowTop, double rowHeight)
    {
        var relative = pointerY - rowTop;
        if (relative < 0 || relative >= rowHeight) return null;
        return relative < rowHeight / 2;
    }
}
