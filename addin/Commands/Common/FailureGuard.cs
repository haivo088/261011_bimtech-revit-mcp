using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;

namespace Bimtech.RevitMcp.Commands.Common;

// While active, Revit failures never open a dialog: nobody is at the keyboard to close it, so the
// bridge would hang until timeout. Warnings are recorded and dismissed; errors roll the transaction
// back and are recorded so the command can report them and undo the rest of its work. "Can't keep elements joined"
// only unjoins the elements it names (JoinFailures), listed in Unjoined once their transaction commits
// (TransactionUnjoined): a transaction rolled back leaves those elements joined, so they are not listed.
// Use with "using" around every write: using var guard = new FailureGuard(context.UIApplication.Application);
public sealed class FailureGuard : IDisposable
{
    private const int MaxMessages = 20;
    private const string JoinNotePrefix = "Can't keep elements joined:";
    private readonly Autodesk.Revit.ApplicationServices.Application _application;
    private readonly TransactionUnjoined _unjoined = new();

    public FailureGuard(Autodesk.Revit.ApplicationServices.Application application)
    {
        _application = application;
        _application.FailuresProcessing += OnFailuresProcessing;
        _application.DocumentChanged += OnDocumentChanged;
    }

    public List<string> Warnings { get; } = [];
    public int WarningCount { get; private set; }
    public List<string> Errors { get; } = [];
    public IReadOnlyList<long> Unjoined => _unjoined.Committed;

    private void OnFailuresProcessing(object? sender, FailuresProcessingEventArgs e)
    {
        var accessor = e.GetFailuresAccessor();
        var hasError = false;
        var resolved = false;
        foreach (var failure in accessor.GetFailureMessages())
        {
            var text = failure.GetDescriptionText();
            if (JoinFailures.TryUnjoin(accessor, failure, _unjoined.Staging))
            {
                resolved = true;
                WarningCount++;
            }
            else if (failure.GetSeverity() == FailureSeverity.Warning)
            {
                WarningCount++;
                if (Warnings.Count < MaxMessages && !Warnings.Contains(text)) Warnings.Add(text);
                accessor.DeleteWarning(failure);
            }
            else
            {
                hasError = true;
                if (Errors.Count < MaxMessages) Errors.Add(text);
            }
        }
        if (hasError)
        {
            _unjoined.RollBack();
            e.SetProcessingResult(FailureProcessingResult.ProceedWithRollBack);
        }
        else if (resolved) e.SetProcessingResult(FailureProcessingResult.ProceedWithCommit);
    }

    // Raised once the transaction has ended: only a commit keeps what its failure passes unjoined.
    private void OnDocumentChanged(object? sender, DocumentChangedEventArgs e)
    {
        if (_unjoined.Staging.Count == 0) return;
        if (e.Operation != UndoOperation.TransactionCommitted)
        {
            _unjoined.RollBack();
            return;
        }
        _unjoined.Commit();
        Warnings.RemoveAll(w => w.StartsWith(JoinNotePrefix, StringComparison.Ordinal));
        Warnings.Add(JoinFailures.Describe(_unjoined.Committed));
    }

    public void Dispose()
    {
        _application.FailuresProcessing -= OnFailuresProcessing;
        _application.DocumentChanged -= OnDocumentChanged;
    }
}
