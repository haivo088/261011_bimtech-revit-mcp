namespace Bimtech.RevitMcp.Commands.Common;

// Elements unjoined by "Can't keep elements joined", tracked per transaction. A failure pass collects the ids in
// Staging (given to JoinFailures.TryUnjoin); they reach Committed only when that transaction commits. A transaction
// that rolls back drops what it staged, so the report never names elements that are in fact still joined.
// No Revit types: unit-tested.
public sealed class TransactionUnjoined
{
    private readonly List<long> _committed = [];

    public List<long> Staging { get; } = [];
    public IReadOnlyList<long> Committed => _committed;

    public void Commit()
    {
        foreach (var id in Staging)
            if (!_committed.Contains(id)) _committed.Add(id);
        Staging.Clear();
    }

    public void RollBack() => Staging.Clear();
}
