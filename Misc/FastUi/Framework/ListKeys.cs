namespace FastUi;

/// <summary>Keyboard movement through rows, shared by lists, trees and dropdowns.</summary>
internal static class ListKeys
{
    /// <summary>
    /// Row that <paramref name="key"/> moves a selection at <paramref name="index"/>, or -1 for none, to among
    /// <paramref name="count"/> rows: arrows by one, Page Up and Page Down by <paramref name="pageRows"/>, Home and End
    /// to the ends. Returns false for any other key, or when there are no rows.
    /// </summary>
    public static bool TryMove(UiKey key, int index, int count, int pageRows, out int target)
    {
        if (count == 0)
        {
            target = -1;
            return false;
        }

        target = key switch
        {
            UiKey.Up => index - 1,
            UiKey.Down => index + 1,
            UiKey.PageUp => index - pageRows,
            UiKey.PageDown => index + pageRows,
            UiKey.Home => 0,
            UiKey.End => count - 1,
            _ => index,
        };

        target = Math.Clamp(target, 0, count - 1);
        return key is UiKey.Up or UiKey.Down or UiKey.PageUp or UiKey.PageDown or UiKey.Home or UiKey.End;
    }

    /// <summary>Rows of <paramref name="rowHeight"/> logical pixels that fit in <paramref name="list"/>, at least one.</summary>
    public static int PageRows(Ui ui, Node list, float rowHeight) => Math.Max(1, (int)(list.Rect.Height / ui.Px(rowHeight)));
}
