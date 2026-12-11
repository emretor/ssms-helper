using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Linq;
using System.Threading;
using Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion;
using Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion.Data;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Utilities;
using SsmsHelper.Core.Completion;
using SsmsHelper.Core.Metadata;
using SsmsHelper.Editor;
using SsmsHelper.Options;

namespace SsmsHelper.Completion;

[Export(typeof(IAsyncCompletionCommitManagerProvider))]
[Name("SsmsHelperSqlCompletionCommitManager")]
[ContentType(SqlContentType.Name)]
internal sealed class SqlCompletionCommitManagerProvider : IAsyncCompletionCommitManagerProvider
{
    private static readonly SqlCompletionCommitManager Instance = new();

    public IAsyncCompletionCommitManager GetOrCreate(ITextView textView) => Instance;
}

/// <summary>
/// Handles "No suggestions" and table/view picks that can be committed with automatic source edits.
/// </summary>
internal sealed class SqlCompletionCommitManager : IAsyncCompletionCommitManager
{
    public IEnumerable<char> PotentialCommitCharacters => Enumerable.Empty<char>();

    public bool ShouldCommitCompletion(IAsyncCompletionSession session, SnapshotPoint location, char typedChar, CancellationToken token) => false;

    public CommitResult TryCommit(IAsyncCompletionSession session, ITextBuffer buffer, CompletionItem item, char typedChar, CancellationToken token)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (item.Properties.ContainsProperty(SqlCompletionSource.PlaceholderProperty))
        {
            return new CommitResult(isHandled: true, CommitBehavior.RaiseFurtherReturnKeyAndTabKeyCommandHandlers);
        }

        var settings = SettingsStore.Current;
        if ((!settings.AutoTableAliases && (!settings.AutoTableHints || settings.DefaultTableHints.Length == 0)) ||
            !settings.CompletionList || token.IsCancellationRequested ||
            typedChar is not ('\0' or '\t' or '\r' or '\n') ||
            !item.Properties.TryGetProperty<DatabaseSchema>(SqlCompletionSource.TableSchemaProperty, out var schema))
        {
            return CommitResult.Unhandled;
        }

        var view = session.TextView;
        if (buffer != view.TextBuffer || !view.Selection.IsEmpty || view.Caret.InVirtualSpace)
        {
            return CommitResult.Unhandled;
        }

        var snapshot = buffer.CurrentSnapshot;
        var handled = new CommitResult(isHandled: true, CommitBehavior.None);
        try
        {
            var span = session.ApplicableToSpan.GetSpan(snapshot);
            var plan = TableCompletion.Plan(snapshot.Length, snapshot.GetText, span.Start.Position, span.End.Position,
                item.InsertText, settings.AutoTableAliases, settings.AutoInsertJoinConditions ? schema : null,
                settings.AutoTableHints ? settings.DefaultTableHints : null, token);
            if (plan is null || token.IsCancellationRequested)
            {
                return CommitResult.Unhandled;
            }

            var replacement = plan.Replacement(item.InsertText);
            var caretPosition = span.Start.Position + replacement.Length;
            using var edit = buffer.CreateEdit();
            if (edit.Snapshot != snapshot || !edit.Replace(span.Span, replacement) ||
                !JoinCommaEdits.TryApply(edit, plan.CommaEdits, ref caretPosition))
            {
                return CommitResult.Unhandled;
            }

            if (plan.ExistingAliasEnd is { } aliasEnd)
            {
                if (!edit.Replace(new Span(aliasEnd, 0), plan.HintClause))
                {
                    return CommitResult.Unhandled;
                }

                caretPosition = aliasEnd + replacement.Length - span.Length + plan.HintClause.Length;
            }

            if (token.IsCancellationRequested)
            {
                return CommitResult.Unhandled;
            }

            var updated = edit.Apply();
            if (edit.Canceled || updated == snapshot)
            {
                return CommitResult.Unhandled;
            }

            var caret = new SnapshotPoint(updated, caretPosition);
            view.Caret.MoveTo(caret);
            view.Caret.EnsureVisible();
            if (plan.Join is { } join && settings.JoinAutoOpen &&
                view.Properties.TryGetProperty<SqlEditorCommandFilter>(typeof(SqlEditorCommandFilter), out var filter))
            {
                var tableSpan = new SnapshotSpan(updated, caretPosition - replacement.Length, item.InsertText.Length);
                filter.Joins.OpenAfterTableCommit(caret, tableSpan, join, schema);
            }

            return handled;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return buffer.CurrentSnapshot == snapshot ? CommitResult.Unhandled : handled;
        }
        catch (Exception ex)
        {
            Log.Error("Committing automatic table completion edits failed.", ex);
            return buffer.CurrentSnapshot == snapshot ? CommitResult.Unhandled : handled;
        }
    }
}
