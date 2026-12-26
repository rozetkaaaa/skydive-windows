using System;
using System.Threading;

namespace DeskDiveTray
{
    internal sealed class AudioDuckingMonitor : IDisposable
    {
        private const int IdlePollIntervalMs = 200;
        private const int ActivePollIntervalMs = 120;
        private const int FailureBackoffMs = 1000;
        private const float PeakOnThreshold = 0.035f;
        private const float PeakOffThreshold = 0.018f;
        private const ulong ReleaseHoldMs = 800UL;

        private readonly object _sync = new object();
        private readonly ManualResetEventSlim _stopEvent = new ManualResetEventSlim(false);
        private readonly ManualResetEventSlim _resumeEvent = new ManualResetEventSlim(true);

        // Atomic 2-sided DisposeGate for _stopEvent & _resumeEvent:
        // Starts at 1 (owned by AudioDuckingMonitor until Dispose).
        // Each spawned worker atomically acquires +1 ref before Start and releases it in finally.
        // Handles are disposed strictly when the last side decrements _gateRefs to 0.
        private int _gateRefs = 1;

        private Thread _worker;
        private volatile int _sessionGen;
        private volatile bool _running;
        private volatile bool _paused;
        private volatile bool _disposed;
        private volatile bool _isSpeakerActive;
        private volatile float _lastPeak;

        public event Action<bool> SpeakerActivityChanged;

        public bool IsSpeakerActive
        {
            get { return _isSpeakerActive; }
        }

        public bool IsPaused
        {
            get { return _paused; }
        }

        public float LastPeak
        {
            get { return _lastPeak; }
        }

        private bool TryAddGateRef()
        {
            while (true)
            {
                int cur = Interlocked.CompareExchange(ref _gateRefs, 0, 0);
                if (cur <= 0) return false;
                if (Interlocked.CompareExchange(ref _gateRefs, cur + 1, cur) == cur)
                {
                    return true;
                }
            }
        }

        private void ReleaseGateRef()
        {
            if (Interlocked.Decrement(ref _gateRefs) == 0)
            {
                try { _stopEvent.Dispose(); } catch { }
                try { _resumeEvent.Dispose(); } catch { }
            }
        }

        public void SetPaused(bool paused)
        {
            bool notifyInactive = false;
            lock (_sync)
            {
                if (_disposed || _paused == paused) return;
                _paused = paused;
                if (paused)
                {
                    try { _resumeEvent.Reset(); } catch { }
                    _lastPeak = 0f;
                    if (_isSpeakerActive)
                    {
                        _isSpeakerActive = false;
                        notifyInactive = true;
                    }
                }
                else
                {
                    try { _resumeEvent.Set(); } catch { }
                }
            }

            if (notifyInactive)
            {
                RaiseSpeakerActivityChanged(false);
            }
        }

        public void Start()
        {
            Thread toStart = null;
            lock (_sync)
            {
                if (_disposed || _running) return;
                if (!TryAddGateRef()) return;

                _stopEvent.Reset();
                if (_paused)
                {
                    _resumeEvent.Reset();
                }
                else
                {
                    _resumeEvent.Set();
                }

                int myGen = _sessionGen + 1;
                _sessionGen = myGen;
                _running = true;

                Thread worker = new Thread(delegate() { PollLoop(myGen); });
                worker.IsBackground = true;
                worker.Name = "SkydiveAudioDucking";
                try
                {
                    worker.SetApartmentState(ApartmentState.MTA);
                }
                catch { }
                _worker = worker;
                toStart = worker;
            }

            try
            {
                toStart.Start();
            }
            catch
            {
                lock (_sync)
                {
                    if (_worker == toStart)
                    {
                        _worker = null;
                        _running = false;
                    }
                }
                ReleaseGateRef();
            }
        }

        public void Stop()
        {
            Thread toJoin = null;
            bool notifyInactive = false;
            lock (_sync)
            {
                if (!_running) return;
                _running = false;
                _sessionGen = _sessionGen + 1;
                try { _stopEvent.Set(); } catch { }
                try { _resumeEvent.Set(); } catch { }
                toJoin = _worker;
                _worker = null;
                _lastPeak = 0f;
                if (_isSpeakerActive)
                {
                    _isSpeakerActive = false;
                    notifyInactive = !_disposed;
                }
            }

            if (toJoin != null && toJoin != Thread.CurrentThread)
            {
                try { toJoin.Join(400); } catch { }
            }

            if (notifyInactive)
            {
                RaiseSpeakerActivityChanged(false);
            }
        }

        private void PollLoop(int myGen)
        {
            try
            {
                ulong lastActiveTick = 0UL;
                int consecutiveFailures = 0;

                while (_running && !_disposed && _sessionGen == myGen)
                {
                    if (_paused)
                    {
                        try
                        {
                            _resumeEvent.Wait();
                        }
                        catch
                        {
                            break;
                        }
                        if (!_running || _disposed || _sessionGen != myGen) break;
                        if (_paused) continue;

                        lastActiveTick = 0UL;
                        consecutiveFailures = 0;
                    }

                    float peak = -1f;
                    try
                    {
                        peak = NativeMethods.TryGetSystemAudioPeak();
                    }
                    catch
                    {
                        peak = -1f;
                    }

                    if (!_running || _disposed || _sessionGen != myGen) break;
                    if (_paused) continue;

                    ulong now = NativeMethods.GetTickCount64();
                    int waitMs;
                    bool shouldRaise = false;
                    bool raiseValue = false;

                    lock (_sync)
                    {
                        if (!_running || _disposed || _sessionGen != myGen) break;
                        if (_paused) continue;

                        if (peak < 0f)
                        {
                            consecutiveFailures++;
                            waitMs = (consecutiveFailures >= 3)
                                ? FailureBackoffMs
                                : (_isSpeakerActive ? ActivePollIntervalMs : IdlePollIntervalMs);
                            if (_isSpeakerActive && (now < lastActiveTick || (now - lastActiveTick) >= ReleaseHoldMs))
                            {
                                _isSpeakerActive = false;
                                _lastPeak = 0f;
                                shouldRaise = true;
                                raiseValue = false;
                            }
                        }
                        else
                        {
                            consecutiveFailures = 0;
                            _lastPeak = peak;
                            float activeThreshold = _isSpeakerActive ? PeakOffThreshold : PeakOnThreshold;
                            if (peak > activeThreshold)
                            {
                                lastActiveTick = now;
                                if (!_isSpeakerActive)
                                {
                                    _isSpeakerActive = true;
                                    shouldRaise = true;
                                    raiseValue = true;
                                }
                            }
                            else if (_isSpeakerActive)
                            {
                                if (now < lastActiveTick || (now - lastActiveTick) >= ReleaseHoldMs)
                                {
                                    _isSpeakerActive = false;
                                    shouldRaise = true;
                                    raiseValue = false;
                                }
                            }

                            waitMs = _isSpeakerActive ? ActivePollIntervalMs : IdlePollIntervalMs;
                        }
                    }

                    if (shouldRaise)
                    {
                        RaiseSpeakerActivityChanged(raiseValue);
                    }

                    try
                    {
                        if (_stopEvent.Wait(waitMs))
                        {
                            break;
                        }
                    }
                    catch
                    {
                        break;
                    }
                }
            }
            finally
            {
                ReleaseGateRef();
            }
        }

        private void RaiseSpeakerActivityChanged(bool active)
        {
            if (_disposed) return;
            Action<bool> handler = SpeakerActivityChanged;
            if (handler != null)
            {
                try { handler(active); } catch { }
            }
        }

        public void Dispose()
        {
            Thread toJoin = null;
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                _running = false;
                _sessionGen = _sessionGen + 1;
                try { _stopEvent.Set(); } catch { }
                try { _resumeEvent.Set(); } catch { }
                toJoin = _worker;
                _worker = null;
                _lastPeak = 0f;
                _isSpeakerActive = false;
            }

            if (toJoin != null && toJoin != Thread.CurrentThread)
            {
                try { toJoin.Join(400); } catch { }
            }

            try { NativeMethods.ReleaseCachedAudioPeakMeter(); } catch { }

            ReleaseGateRef();
        }
    }
}
