using System;

namespace RandomLevel.Core
{
    /// <summary>
    /// Re-entry guard for the button press. A press is either accepted once, or refused with the reason the
    /// caller logs. It never queues presses: a second click while one is still being applied is dropped instead
    /// of changing the level twice.
    /// </summary>
    public sealed class PressGate
    {
        private bool _busy;

        public bool Busy => _busy;

        /// <summary>Takes the gate. False when another press is still being applied.</summary>
        public bool TryEnter()
        {
            if (_busy) return false;
            _busy = true;
            return true;
        }

        /// <summary>Releases the gate; safe to call when it was never taken.</summary>
        public void Exit() => _busy = false;

        /// <summary>Runs <paramref name="body"/> under the gate and always releases it.</summary>
        public bool Run(Func<bool> body, out bool reentered)
        {
            reentered = false;
            if (!TryEnter())
            {
                reentered = true;
                return false;
            }
            try
            {
                return body();
            }
            finally
            {
                Exit();
            }
        }
    }
}
