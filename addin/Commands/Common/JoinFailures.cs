using Autodesk.Revit.DB;

namespace Bimtech.RevitMcp.Commands.Common;

// "Can't keep elements joined" (e.g. a beam moved or placed so it no longer meets the column or wall it was joined
// to) is an error in Revit, so a write would roll back whole: a create_beams item loses every beam of its type.
// Instead the failure is resolved the way the dialog's "Unjoin Elements" button does: only the elements named in that
// failure are unjoined, everything else stays joined and the write goes on. The unjoined ids are reported so the
// reviewer can check them.
public static class JoinFailures
{
    // True when the failure was resolved by unjoining; its failing element ids are added to unjoined.
    public static bool TryUnjoin(FailuresAccessor accessor, FailureMessageAccessor failure, ICollection<long> unjoined)
    {
        if (failure.GetFailureDefinitionId() != BuiltInFailures.JoinElementsFailures.CannotKeepJoined) return false;
        if (!failure.HasResolutionOfType(FailureResolutionType.DetachElements)) return false;

        var ids = failure.GetFailingElementIds().Select(id => id.Value).ToList();
        failure.SetCurrentResolutionType(FailureResolutionType.DetachElements);
        accessor.ResolveFailure(failure);
        foreach (var id in ids)
            if (!unjoined.Contains(id)) unjoined.Add(id);
        return true;
    }

    public static string Describe(IReadOnlyCollection<long> unjoined) =>
        $"Can't keep elements joined: unjoined only elements {string.Join(", ", unjoined.Take(30))}"
        + (unjoined.Count > 30 ? $" (+{unjoined.Count - 30})" : "") + "; the rest stay joined.";
}
