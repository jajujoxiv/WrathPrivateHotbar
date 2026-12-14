using WrathCombo.Services;

// Only the public Wrath IPC contract and its choice of action at the point of use
// are modeled here. The job preset and game's action acceptance remain simulated.
public sealed class RotationFixture
{
    public bool Ready = true, Saved, Refuse, FailQuery, IgnoreWrite, FailWrite, FailRelease;
    public int Registered, Writes, Released;
    public int SetResult;
    public Guid? Lease;
    public bool? Override;
    public bool Enabled => Override ?? Saved;

    internal void RunAutoAction(Simulation game)
    {
        if (!Enabled) return;
        uint request = Service.Configuration.ActionChanging ? TestWrath.Root : TestWrath.Next;
        game.DirectUse(TestWrath.Global(request));
    }
}

public sealed class RotationReader<T>(RotationFixture rotation, string name)
{
    public T InvokeFunc()
    {
        bool result = name switch
        {
            "WrathCombo.IPCReady" => rotation.Ready,
            "WrathCombo.GetAutoRotationState" when !rotation.FailQuery => rotation.Enabled,
            _ => throw new InvalidOperationException(name)
        };
        return (T)(object)result;
    }
}

public sealed class RotationFunction<T1,T2,TResult>(RotationFixture rotation, string name)
{
    public TResult InvokeFunc(T1 first, T2 second)
    {
        if (name == "WrathCombo.RegisterForLease" && first is "WrathPrivateHotbar" && second is "WrathPrivateHotbar")
        {
            rotation.Registered++;
            if (rotation.Refuse) return default!;
            rotation.Lease = Guid.NewGuid();
            return (TResult)(object)rotation.Lease.Value;
        }
        if (name == "WrathCombo.SetAutoRotationState" && first is Guid id && rotation.Lease == id && second is false)
        {
            rotation.Writes++;
            if (rotation.FailWrite) throw new InvalidOperationException(name);
            if (rotation.SetResult == 0 && !rotation.IgnoreWrite) rotation.Override = false;
            return (TResult)(object)rotation.SetResult;
        }
        throw new InvalidOperationException(name);
    }
}

public sealed class RotationAction<T>(RotationFixture rotation, string name)
{
    public void InvokeAction(T first)
    {
        if (name != "WrathCombo.ReleaseControl" || first is not Guid id) throw new InvalidOperationException(name);
        if (id != rotation.Lease) return;
        if (rotation.FailRelease) throw new InvalidOperationException(name);
        rotation.Released++;
        rotation.Override = null;
        rotation.Lease = null;
    }
}
