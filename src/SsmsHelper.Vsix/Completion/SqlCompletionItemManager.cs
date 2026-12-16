using System.Collections.Generic;
using System.Linq;
using System.Collections.Immutable;
using System.ComponentModel.Composition;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion;
using Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion.Data;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Utilities;
using SsmsHelper.Core.Completion;
using SsmsHelper.Editor;

namespace SsmsHelper.Completion;

[Export(typeof(IAsyncCompletionItemManagerProvider))]
[Name("SsmsHelperSqlCompletionItemManager")]
[ContentType(SqlContentType.Name)]
internal sealed class SqlCompletionItemManagerProvider : IAsyncCompletionItemManagerProvider
{
    private SqlCompletionItemManager? _instance;

    [Import]
    internal IAsyncCompletionBroker CompletionBroker { get; set; } = null!;

    public IAsyncCompletionItemManager GetOrCreate(ITextView textView) => _instance ??= new SqlCompletionItemManager(CompletionBroker);
}

/// <summary>
/// Filters our list as you type: "contains", best match first (<see cref="CompletionMatcher"/>), the best match
/// always selected so Enter or Tab picks it, and the list closes when nothing matches. Runs off the UI thread.
/// </summary>
internal sealed class SqlCompletionItemManager : IAsyncCompletionItemManager
{
    private const string CandidatesProperty = "SsmsHelper.Candidates";

    private readonly IAsyncCompletionBroker _broker;

    public SqlCompletionItemManager(IAsyncCompletionBroker broker) => _broker = broker;

    public Task<ImmutableArray<CompletionItem>> SortCompletionListAsync(IAsyncCompletionSession session, AsyncCompletionSessionInitialDataSnapshot data, CancellationToken token)
    {
        // The source already orders the items: tables, views, functions; columns by table. The "No suggestions" line
        // comes last and is never matched.
        var initial = data.InitialItemList;
        var candidates = new CompletionCandidate[RealCount(initial)];
        for (var i = 0; i < candidates.Length; i++)
        {
            var item = initial[i];
            var group = item.Properties.TryGetProperty(SqlCompletionSource.GroupProperty, out int g) ? g : 0;
            var tier = item.Properties.TryGetProperty(SqlCompletionSource.TierProperty, out int t) ? t : 0;
            candidates[i] = new CompletionCandidate(item.FilterText, group, tier);
        }

        session.Properties[CandidatesProperty] = candidates;
        return Task.FromResult(initial.ToImmutableArray());
    }

    public Task<FilteredCompletionModel?> UpdateCompletionListAsync(IAsyncCompletionSession session, AsyncCompletionSessionDataSnapshot data, CancellationToken token)
    {
        var items = data.InitialSortedItemList;
        var realCount = RealCount(items);
        if (!session.Properties.TryGetProperty(CandidatesProperty, out CompletionCandidate[] candidates) || candidates.Length != realCount)
        {
            candidates = new CompletionCandidate[realCount];
            for (var i = 0; i < realCount; i++)
            {
                candidates[i] = new CompletionCandidate(items[i].FilterText, 0);
            }
        }

        var typed = Typed(session, data.Snapshot);
        if (EndsWord(typed))
        {
            IntelliSenseSessions.SetHelperItemsVisible(session, false, token);
            // "SELECT * from" + space with the keyword list open: the space ends that list. The editor does not start
            // a new one for a space typed into an open list, so ask for one here ("FROM " then lists the tables).
            var view = session.TextView;
            Background.Run(async () =>
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                session.Dismiss();
                if (!view.IsClosed)
                {
                    SqlCompletionSource.Open(_broker, view);
                }
            }, "Opening the next completion list");
            return Task.FromResult<FilteredCompletionModel?>(null);
        }

        var matches = CompletionMatcher.Filter(candidates, typed);
        if (matches.Count == 0 && realCount < items.Count &&
            data.Trigger.Reason is CompletionTriggerReason.Invoke or CompletionTriggerReason.InvokeAndCommitIfUnique)
        {
            IntelliSenseSessions.SetHelperItemsVisible(session, true, token);
            // Ctrl+Space / Ctrl+J and nothing matches (SSM-53): say so instead of showing nothing. Typing on closes it
            // (the next update is not an invoke). Soft-selected, so Enter closes it without picking.
            return Task.FromResult<FilteredCompletionModel?>(new FilteredCompletionModel(
                ImmutableArray.Create(new CompletionItemWithHighlight(items[items.Count - 1])), 0,
                ImmutableArray<CompletionFilterWithState>.Empty, UpdateSelectionHint.SoftSelected, centerSelection: false, uniqueItem: null));
        }

        if (matches.Count == 0)
        {
            IntelliSenseSessions.SetHelperItemsVisible(session, false, token);
            // "SELECT * FROM dbo.Nope": nothing left to offer, so the list goes away instead of showing unrelated names.
            Background.Run(async () =>
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                session.Dismiss();
            }, "Closing the completion list");
            return Task.FromResult<FilteredCompletionModel?>(null);
        }

        var shown = ImmutableArray.CreateBuilder<CompletionItemWithHighlight>(matches.Count);
        foreach (var match in matches)
        {
            var item = items[match.Index];
            shown.Add(match.MatchLength == 0
                ? new CompletionItemWithHighlight(item)
                : new CompletionItemWithHighlight(item, ImmutableArray.Create(new Span(match.MatchStart, match.MatchLength))));
        }

        // A hard selection on the best match, so Enter / Tab pick it without arrow keys (as SQL Prompt does). Optional
        // words (ASC / DESC after an ORDER BY item) are soft-selected until a letter is typed: Tab picks, Enter is a new line.
        // Keywords for the next clause (SSM-69) are soft-selected where the word may be an alias, and when it is the
        // keyword already ("WHERE", "or"), so Enter keeps it and starts a new line.
        var best = items[matches[0].Index];
        IntelliSenseSessions.SetHelperItemsVisible(session, best.Properties.ContainsProperty(SqlCompletionSource.GroupProperty), token);
        var soft = (typed.Length == 0 && best.Properties.ContainsProperty(SqlCompletionSource.OptionalProperty)) ||
                   best.Properties.ContainsProperty(SqlCompletionSource.SoftProperty) ||
                   (best.Properties.ContainsProperty(SqlCompletionSource.ClauseProperty) &&
                    string.Equals(best.FilterText, typed, System.StringComparison.OrdinalIgnoreCase));
        return Task.FromResult<FilteredCompletionModel?>(new FilteredCompletionModel(
            shown.MoveToImmutable(), 0, ImmutableArray<CompletionFilterWithState>.Empty,
            soft ? UpdateSelectionHint.SoftSelected : UpdateSelectionHint.Selected, centerSelection: true, uniqueItem: null));
    }

    // Items other than the "No suggestions" line, which the source puts last.
    private static int RealCount(IReadOnlyList<CompletionItem> items) =>
        items.Count > 0 && items[items.Count - 1].Properties.ContainsProperty(SqlCompletionSource.PlaceholderProperty) ? items.Count - 1 : items.Count;

    /// <summary>
    /// The filter text: the span up to the caret. A pick replaces the whole name around the caret (SSM-64), but only
    /// what is left of it filters, so "JOIN |dbo.Orders" lists every table and "dbo.Or|ders" filters by "dbo.Or".
    /// </summary>
    private static string Typed(IAsyncCompletionSession session, ITextSnapshot snapshot)
    {
        var span = session.ApplicableToSpan.GetSpan(snapshot);
        var caret = session.TextView.Caret.Position.BufferPosition;
        if (caret.Snapshot.TextBuffer != snapshot.TextBuffer)
        {
            return span.GetText();
        }

        var position = caret.TranslateTo(snapshot, PointTrackingMode.Positive).Position;
        return position <= span.Start ? string.Empty : snapshot.GetText(Span.FromBounds(span.Start, System.Math.Min(position, span.End)));
    }

    /// <summary>Whitespace typed after the name, outside [brackets] ("[Order Notes" keeps filtering).</summary>
    private static bool EndsWord(string typed)
    {
        var inBrackets = false;
        for (var i = 0; i < typed.Length; i++)
        {
            var c = typed[i];
            if (inBrackets && c == ']' && i + 1 < typed.Length && typed[i + 1] == ']')
            {
                i++;
                continue;
            }

            if (c == '[')
            {
                inBrackets = true;
            }
            else if (c == ']')
            {
                inBrackets = false;
            }
            else if (char.IsWhiteSpace(c) && !inBrackets)
            {
                return true;
            }
        }

        return false;
    }
}
