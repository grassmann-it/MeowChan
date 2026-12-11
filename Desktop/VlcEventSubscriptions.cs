using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;

namespace MeowChan.Desktop;

// The native operation owner serializes registration and teardown. Never detach from a VLC callback.
internal sealed class VlcEventSubscriptions
{
    private readonly List<Action> _detach = new();

    internal void Attach<TEventArgs>(Action<EventHandler<TEventArgs>> attach,
        Action<EventHandler<TEventArgs>> detach, EventHandler<TEventArgs> handler) where TEventArgs : EventArgs
    {
        Action release = () => detach(handler);
        _detach.EnsureCapacity(_detach.Count + 1);
        attach(handler);
        _detach.Add(release);
    }

    internal void DetachAll()
    {
        Exception? firstFailure = null;
        for (int index = _detach.Count - 1; index >= 0; index--)
        {
            Action release = _detach[index];
            _detach.RemoveAt(index);
            try { release(); }
            catch (Exception exception) { firstFailure ??= exception; }
        }
        if (firstFailure != null) ExceptionDispatchInfo.Throw(firstFailure);
    }
}
