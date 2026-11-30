using System.Text.Json;

namespace Events;

internal enum Acceptance { Accepted, Duplicate, Conflict }

internal sealed record Activation(Guid Cycle, long Sequence, string[] PropertyIds);
internal sealed record Dispatch(Guid Cycle, long Sequence, string PropertyId, WorkItem[]? Remaining = null);
internal sealed record DispatchRecord(Activation? Activation = null, Dispatch? Dispatch = null);

internal sealed class DispatchStore : IDisposable
{
    private readonly object gate = new();
    private readonly Journal journal;
    private readonly Dictionary<Guid, Activation> activations = [];
    private readonly Dictionary<string, Dispatch> pending = new(StringComparer.Ordinal);
    private long sequence;

    public DispatchStore(string path) =>
        journal = new(path, state => Apply(state.Deserialize<DispatchRecord>(Journal.Json)!));

    public Acceptance Accept(Guid cycle, string[] properties)
    {
        lock (gate)
        {
            if (activations.TryGetValue(cycle, out var existing))
                return properties.ToHashSet(StringComparer.Ordinal).SetEquals(existing.PropertyIds)
                    ? Acceptance.Duplicate : Acceptance.Conflict;
            var replaced = properties.Select(property => pending.GetValueOrDefault(property)).OfType<Dispatch>().ToArray();
            var activation = new Activation(cycle, checked(sequence + 1), properties);
            Save(new(Activation: activation));
            foreach (var dispatch in replaced)
                Write(dispatch, new("activation", "superseded", Detail: cycle));
            foreach (var property in properties)
                Write(new(cycle, activation.Sequence, property), new("activation", "accepted"));
            return Acceptance.Accepted;
        }
    }

    public Dispatch[] Pending()
    {
        lock (gate)
            return pending.Values.OrderBy(item => item.Sequence).ToArray();
    }

    public bool IsCurrent(Dispatch dispatch)
    {
        lock (gate)
            return IsPending(dispatch);
    }

    public bool Update(Dispatch dispatch)
    {
        lock (gate)
        {
            if (!IsPending(dispatch))
                return false;
            Save(new(Dispatch: dispatch));
            return true;
        }
    }

    public void Write(Dispatch dispatch, Evidence evidence, WorkItem? work = null) =>
        journal.Write(dispatch.Cycle, dispatch.PropertyId, work?.Source.Publication.ChannelCode,
            work?.OperationId, evidence, dispatch.Sequence);

    private bool IsPending(Dispatch dispatch) =>
        pending.GetValueOrDefault(dispatch.PropertyId)?.Sequence == dispatch.Sequence;

    private void Save(DispatchRecord record)
    {
        journal.Save(record);
        Apply(record);
    }

    private void Apply(DispatchRecord record)
    {
        if (record.Activation is { } activation)
        {
            activations.Add(activation.Cycle, activation);
            sequence = activation.Sequence;
            foreach (var property in activation.PropertyIds)
                pending[property] = new(activation.Cycle, activation.Sequence, property);
        }

        if (record.Dispatch is { } dispatch)
        {
            if (dispatch.Remaining is { Length: 0 })
                pending.Remove(dispatch.PropertyId);
            else
                pending[dispatch.PropertyId] = dispatch;
        }
    }

    public void Dispose() => journal.Dispose();
}
