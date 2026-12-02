using System;
using System.Threading;
using System.Threading.Tasks;

namespace MeowChan;

public sealed partial class Registry
{
    // A holder or pending waiter keeps the semaphore alive while the registry closes to new work.
    private sealed class OperationGate : IDisposable
    {
        private readonly object _sync = new();
        private readonly SemaphoreSlim _semaphore = new(1, 1);
        private int _users;
        private bool _closing;

        internal async Task<IDisposable> EnterAsync(CancellationToken token)
        {
            await WaitAsync(token).ConfigureAwait(false);
            return new Permit(this);
        }

        private sealed class Permit(OperationGate gate) : IDisposable
        {
            public void Dispose() => gate.Release();
        }

        internal Task WaitAsync(CancellationToken token = default)
        {
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_closing, typeof(Registry));
                Task wait = _semaphore.WaitAsync(token);
                _users++;
                return wait.IsCompletedSuccessfully ? wait : FinishWaitAsync(wait);
            }
        }

        private async Task FinishWaitAsync(Task wait)
        {
            try { await wait.ConfigureAwait(false); }
            catch
            {
                lock (_sync) RetireUser();
                throw;
            }
        }

        internal void Release()
        {
            lock (_sync)
            {
                _semaphore.Release();
                RetireUser();
            }
        }

        private void RetireUser()
        {
            if (--_users == 0 && _closing) _semaphore.Dispose();
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_closing) return;
                _closing = true;
                if (_users == 0) _semaphore.Dispose();
            }
        }
    }
}
