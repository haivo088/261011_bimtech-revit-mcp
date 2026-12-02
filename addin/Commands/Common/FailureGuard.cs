using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;

namespace Bimtech.RevitMcp.Commands.Common;

// While active, Revit failures never open a dialog: nobody is at the keyboard to close it, so the
// bridge would hang until timeout. Warnings are recorded and dismissed; errors roll the transaction
// back and are recorded so the command can report them and undo the rest of its work. "Can't keep elements joined"
// only unjoins the elements it names (JoinFailures), listed in Unjoined.
// Use with "using" around every write: using var guard = new FailureGuard(context.UIApplication.Application);
public sealed class FailureGuard : IDisposable
{
    private const int MaxMessages = 20;
    private readonly Autodesk.Revit.ApplicationServices.Application _application;

    public FailureGuard(Autodesk.Revit.ApplicationServices.Application application)
    {
        _application = application;
        _application.FailuresProcessing += OnFailuresProcessing;
    }

    public List<string> Warnings { get; } = [];
    public int WarningCount { get; private set; }
    public List<string> Errors { get; } = [];
    public List<long> Unjoined { get; } = [];

    private void OnFailuresProcessing(object? sender, FailuresProcessingEventArgs e)
    {
        var accessor = e.GetFailuresAccessor();
        var hasError = false;
        var resolved = false;
        foreach (var failure in accessor.GetFailureMessages())
        {
            var text = failure.GetDescriptionText();
            if (JoinFailures.TryUnjoin(accessor, failure, Unjoined))
            {
                resolved = true;
                WarningCount++;
                Warnings.RemoveAll(w => w.StartsWith("Can't keep elements joined:", StringComparison.Ordinal));
                Warnings.Add(JoinFailures.Describe(Unjoined));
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
        if (hasError) e.SetProcessingResult(FailureProcessingResult.ProceedWithRollBack);
        else if (resolved) e.SetProcessingResult(FailureProcessingResult.ProceedWithCommit);
    }

    public void Dispose() => _application.FailuresProcessing -= OnFailuresProcessing;
}
