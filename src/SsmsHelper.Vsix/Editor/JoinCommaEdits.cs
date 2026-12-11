using System.Collections.Generic;
using Microsoft.VisualStudio.Text;
using SsmsHelper.Core.Joins;

namespace SsmsHelper.Editor;

internal static class JoinCommaEdits
{
    public static bool TryApply(ITextEdit edit, IReadOnlyList<JoinCommaEdit>? commas, ref int caret)
    {
        if (commas is null)
        {
            return true;
        }

        foreach (var comma in commas)
        {
            if (comma.Position < 0 || comma.Position >= edit.Snapshot.Length || edit.Snapshot[comma.Position] != ',' ||
                !edit.Replace(new Span(comma.Position, 1), comma.Replacement))
            {
                return false;
            }

            caret += comma.Replacement.Length - 1;
        }

        return true;
    }
}
