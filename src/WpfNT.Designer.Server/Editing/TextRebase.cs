// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using WpfNT.Designer.Serialization.Xaml;

namespace WpfNT.Designer.Server.Editing;

/// <summary>
/// Rebases the designer's edits on a buffer that moved on (Phase 16h). The buffer's change is one replacement
/// against the text it started from; the designer's changes since then are taken one at a time (each step of the
/// history), and each is shifted past the typing (the usual operational-transform shift) and applied to the buffer, the
/// typing being shifted past it in turn. A change is a smallest replacement (common prefix and suffix kept); where the
/// text repeats (an element inserted next to an identical one) that replacement could sit at several places, so the
/// conflict test uses the whole range it could cover. Changes whose ranges overlap or touch are a conflict: nothing is
/// rebased.
/// </summary>
internal static class TextRebase
{
    /// <summary>
    /// Applies the change from <paramref name="baseText"/> to <paramref name="ours"/> on <paramref name="theirs"/> (which
    /// also started from <paramref name="baseText"/>). Returns null when the two changes overlap or touch.
    /// </summary>
    public static string? Rebase(string baseText, string theirs, string ours) => Rebase(baseText, theirs, [(baseText, ours)]);

    /// <summary>
    /// Applies the changes of <paramref name="chain"/> (which lead from <paramref name="baseText"/> on, each from the
    /// previous one's text) on <paramref name="theirs"/> (which also started from <paramref name="baseText"/>), one at a
    /// time. Returns null when one of them overlaps or touches the typing.
    /// </summary>
    public static string? Rebase(string baseText, string theirs, IReadOnlyList<(string Before, string After)> chain)
    {
        SourceEdit typing = DocumentEditor.Diff(baseText, theirs);
        (int Start, int End) typed = Range(baseText, theirs);
        bool none = typing.Length == 0 && typing.NewText.Length == 0;
        string text = theirs;
        foreach ((string before, string after) in chain)
        {
            SourceEdit step = DocumentEditor.Diff(before, after);
            (int Start, int End) stepped = Range(before, after);
            if (step.Length == 0 && step.NewText.Length == 0)
            {
                continue;
            }

            if (!none && typed.Start <= stepped.End && stepped.Start <= typed.End)
            {
                return null;
            }

            int typingDelta = typing.NewText.Length - typing.Length;
            SourceEdit shifted = !none && typed.End < stepped.Start ? step with { Start = step.Start + typingDelta } : step;
            text = string.Concat(text.AsSpan(0, shifted.Start), shifted.NewText, text.AsSpan(shifted.Start + shifted.Length));
            if (!none && stepped.End < typed.Start)
            {
                int stepDelta = step.NewText.Length - step.Length;
                typing = typing with { Start = typing.Start + stepDelta };
                typed = (typed.Start + stepDelta, typed.End + stepDelta);
            }
        }

        return text;
    }

    // The range of the old text a change could stand for: its smallest replacement (longest common prefix, so the last
    // place it could be), widened to the left as far as the inserted or removed text could slide, one character at a
    // time (an element inserted next to identical ones could be any of them; text ending like the insertion could hold
    // part of it).
    private static (int Start, int End) Range(string before, string after)
    {
        SourceEdit change = DocumentEditor.Diff(before, after);
        string run = change.Length == 0 ? change.NewText : change.NewText.Length == 0 ? before.Substring(change.Start, change.Length) : string.Empty;
        int start = change.Start;
        for (int k = 0; run.Length > 0 && start > 0 && before[start - 1] == run[run.Length - 1 - (k % run.Length)]; k++)
        {
            start--;
        }

        return (start, change.Start + change.Length);
    }
}
