using System;
using System.Threading;

namespace ChinaClock
{
    // Both executables hold this mutex for a complete agenda.txt read/modify/write.
    internal sealed class AgendaFileLock : IDisposable
    {
        private const string Name = "Local\\ChinaClock_AgendaFile";
        private Mutex _mutex;

        private AgendaFileLock(Mutex mutex) { _mutex = mutex; }

        internal static IDisposable TryAcquire(out bool acquired, out bool abandoned)
        {
            acquired = false;
            abandoned = false;
            Mutex mutex = null;
            try
            {
                mutex = new Mutex(false, Name);
                acquired = mutex.WaitOne(2000);
            }
            catch (AbandonedMutexException)
            {
                acquired = true;
                abandoned = true;
            }
            catch { }

            if (acquired) return new AgendaFileLock(mutex);
            if (mutex != null) mutex.Dispose();
            return null;
        }

        public void Dispose()
        {
            Mutex mutex = _mutex;
            if (mutex == null) return;
            _mutex = null;
            try { mutex.ReleaseMutex(); }
            catch { }
            finally { mutex.Dispose(); }
        }
    }
}
