using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Language.Intellisense;
using Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion;
using Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion.Data;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.TextManager.Interop;
using SsmsHelper.Core.Completion;
using SsmsHelper.Options;

namespace SsmsHelper.Editor;

/// <summary>Closes SSMS's own completion list so it does not compete with ours for Tab and Enter.</summary>
internal sealed class IntelliSenseSessions
{
    private static readonly object ShowsHelperItems = new();

    private readonly ITextView _view;
    private readonly ICompletionBroker? _completionBroker;
    private readonly IAsyncCompletionBroker? _asyncCompletionBroker;
    private readonly ReadOnlyObservableCollection<IIntellisenseSession>? _legacySessions;

    public IntelliSenseSessions(ITextView view, ICompletionBroker? completionBroker, IAsyncCompletionBroker? asyncCompletionBroker,
        IIntellisenseSessionStackMapService? sessionStacks)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        _view = view;
        _completionBroker = completionBroker;
        _asyncCompletionBroker = asyncCompletionBroker;
        _legacySessions = sessionStacks?.GetStackForTextView(view).Sessions;
        if (_legacySessions is not null)
        {
            ((INotifyCollectionChanged)_legacySessions).CollectionChanged += OnLegacySessionsChanged;
            view.Closed += OnClosed;
        }
    }

    public static void SetHelperItemsVisible(IAsyncCompletionSession session, bool visible, CancellationToken token)
    {
        var wasVisible = session.Properties.TryGetProperty(ShowsHelperItems, out bool shown) && shown;
        if (visible == wasVisible || token.IsCancellationRequested)
        {
            return;
        }

        session.Properties[ShowsHelperItems] = visible;
        if (visible)
        {
            Background.Run(async () =>
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                await Task.Yield();
                if (session.TextView.Properties.TryGetProperty(typeof(IntelliSenseSessions), out IntelliSenseSessions sessions))
                {
                    sessions.DismissNativeCompletion();
                }
            }, "Closing native IntelliSense for the helper's completion list");
        }
    }

    private bool HelperOwnsCompletion()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return !_view.IsClosed &&
               ((_view.Properties.TryGetProperty(typeof(JoinSuggestionController), out JoinSuggestionController joins) && joins.IsOpen) ||
                (SettingsStore.Current.CompletionList && _asyncCompletionBroker?.GetSession(_view) is { } session &&
                 session.Properties.TryGetProperty(ShowsHelperItems, out bool shown) && shown));
    }

    public void DismissNativeCompletion()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_legacySessions is null || !HelperOwnsCompletion())
        {
            return;
        }

        // The broker's GetSessions also wraps the active async session as a legacy session.
        foreach (var session in _legacySessions.OfType<ICompletionSession>().ToArray())
        {
            DismissIfNative(session);
        }
    }

    private static void DismissIfNative(ICompletionSession session)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!session.IsDismissed && session.Properties.ContainsProperty(typeof(IVsCompletionSet)))
        {
            session.Dismiss();
        }
    }

    private void OnLegacySessionsChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (args.Action != NotifyCollectionChangedAction.Add ||
            args.NewItems?[0] is not ICompletionSession session || !HelperOwnsCompletion())
        {
            return;
        }

        Background.Run(async () =>
        {
            // The shim sets IVsCompletionSet and starts the session after the stack push returns.
            await Task.Yield();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            if (HelperOwnsCompletion())
            {
                DismissIfNative(session);
            }
        }, "Closing a late native IntelliSense list");
    }

    private void OnClosed(object? sender, EventArgs args)
    {
        ((INotifyCollectionChanged)_legacySessions!).CollectionChanged -= OnLegacySessionsChanged;
        _view.Closed -= OnClosed;
    }

    public void Dismiss(ITextView view)
    {
        if (_completionBroker?.IsCompletionActive(view) == true)
        {
            _completionBroker.DismissAllSessions(view);
        }

        _asyncCompletionBroker?.GetSession(view)?.Dismiss();
    }

    /// <summary>
    /// Opens the completion list at the caret, as Ctrl+J would; our completion source decides whether it has
    /// anything there. Used after a snippet leaves the caret after "FROM ", which typing alone would not do.
    /// </summary>
    public void OpenCompletion(ITextView view)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_asyncCompletionBroker is null)
        {
            return;
        }

        Completion.SqlCompletionSource.Open(_asyncCompletionBroker, view);
    }

    /// <summary>Starts object completion after a qualifier dot or FROM comma if the editor left no async session.</summary>
    public void OpenObjectCompletionAfterPunctuation(ITextView view, char punctuation)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_asyncCompletionBroker is null || _asyncCompletionBroker.IsCompletionActive(view) || !view.Selection.IsEmpty)
        {
            return;
        }

        var caret = view.Caret.Position.BufferPosition;
        if (caret.Position == 0 || caret.Snapshot[caret.Position - 1] != punctuation)
        {
            return;
        }

        var start = Math.Max(0, caret.Position - CompletionContextAnalyzer.Window);
        var length = caret.Position - start;
        var text = caret.Snapshot.GetText(start, length);
        if (CompletionContextAnalyzer.Analyze(text, length)?.Kind is CompletionKind.Objects or CompletionKind.Procedures)
        {
            Completion.SqlCompletionSource.Open(_asyncCompletionBroker, view, CompletionTriggerReason.Insertion);
        }
    }
}
