using System.Threading;

namespace Automata.Core.Threading
{
    /// <summary>
    /// Many readers or one writer, built on Monitor only (the mod whitelist has no ReaderWriterLockSlim). Writers are
    /// preferred: once one waits, new readers wait too, so block events on the main thread aren't starved by searches.
    /// Uncontended enter / exit is one short Monitor section each.
    /// </summary>
    public sealed class ReadWriteGate
    {
        private readonly object sync = new object();
        private int readers;          // active readers
        private bool writing;
        private int writersWaiting;

        public void EnterRead()
        {
            lock (sync)
            {
                while (writing || writersWaiting > 0) Monitor.Wait(sync);
                readers++;
            }
        }

        public void ExitRead()
        {
            lock (sync)
            {
                if (--readers == 0 && writersWaiting > 0) Monitor.PulseAll(sync);
            }
        }

        public void EnterWrite()
        {
            lock (sync)
            {
                writersWaiting++;
                while (writing || readers > 0) Monitor.Wait(sync);
                writersWaiting--;
                writing = true;
            }
        }

        public void ExitWrite()
        {
            lock (sync)
            {
                writing = false;
                Monitor.PulseAll(sync);
            }
        }
    }
}
