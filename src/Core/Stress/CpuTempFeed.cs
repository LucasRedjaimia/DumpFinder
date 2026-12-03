using System;
using System.Threading;

namespace WinCrashDoctor.Stress
{
    public enum CpuTempState { Off, Starting, Live, NoPawnIo, Declined, Unavailable }

    /// <summary>
    /// CPU temperature and package power during a stress run, taken from the shared <see cref="SensorHub"/> with
    /// its driver-backed sensors (read in-process when elevated, otherwise through one UAC prompt and the hub's
    /// elevated helper, which exits with the test).
    /// </summary>
    public sealed class CpuTempFeed : IDisposable
    {
        private SensorHub.Lease _lease;
        private volatile bool _closed;
        private int _liveTicks;

        public double TempC = double.NaN, PowerW = double.NaN, PeakTempC = double.NaN;

        public CpuTempState State
        {
            get
            {
                switch (SensorHub.Instance.Full)
                {
                    case FullSensorState.Starting: return CpuTempState.Starting;
                    case FullSensorState.NoPawnIo: return CpuTempState.NoPawnIo;
                    case FullSensorState.Declined: return CpuTempState.Declined;
                    case FullSensorState.Unavailable: return CpuTempState.Unavailable;
                    case FullSensorState.Live:
                        if (!double.IsNaN(TempC)) return CpuTempState.Live;
                        return Volatile.Read(ref _liveTicks) < 3 ? CpuTempState.Starting : CpuTempState.Unavailable;
                    default: return _closed ? CpuTempState.Off : CpuTempState.Starting;
                }
            }
        }

        public static CpuTempFeed Start()
        {
            var f = new CpuTempFeed();
            SensorHub.Instance.Ticked += f.OnTick;
            f._lease = SensorHub.Instance.Acquire(true);
            return f;
        }

        private void OnTick()
        {
            if (_closed) return;
            SensorHub hub = SensorHub.Instance;
            if (hub.Full == FullSensorState.Live) Interlocked.Increment(ref _liveTicks);
            SensorValue t = hub.CpuTemp;
            if (t == null || double.IsNaN(t.Value) || t.Value <= 0) return;
            TempC = t.Value;
            SensorValue p = hub.CpuPower;
            PowerW = p != null && p.Value > 0 ? p.Value : double.NaN;
            if (double.IsNaN(PeakTempC) || TempC > PeakTempC) PeakTempC = TempC;
        }

        public void ResetPeak() { PeakTempC = double.IsNaN(TempC) ? double.NaN : TempC; }

        public void Dispose()
        {
            _closed = true;
            SensorHub.Instance.Ticked -= OnTick;
            SensorHub.Lease l = Interlocked.Exchange(ref _lease, null);
            if (l != null) l.Dispose();
        }
    }
}
