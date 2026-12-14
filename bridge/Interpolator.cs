using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace FsxCoPilotBridge
{
    public class FlightInterpolator
    {
        private class TimedSample
        {
            public double ReceivedMs;
            public FlightTelemetry State;
        }

        private readonly object _lock = new object();
        private readonly List<TimedSample> _buffer = new List<TimedSample>();
        private readonly Stopwatch _clock = Stopwatch.StartNew();

        private const double InterpolationDelayMs = 70.0;

        public void Reset()
        {
            lock (_lock) { _buffer.Clear(); }
        }

        // Limpa o buffer imediatamente para teleporte / Break Rapido / Mod Menu SNAP
        public void SnapTo(FlightTelemetry state)
        {
            lock (_lock)
            {
                _buffer.Clear();
                double now = _clock.Elapsed.TotalMilliseconds;
                _buffer.Add(new TimedSample { ReceivedMs = now - InterpolationDelayMs, State = state });
            }
        }

        public void Push(FlightTelemetry state, bool snap = false)
        {
            if (snap)
            {
                SnapTo(state);
                return;
            }
            lock (_lock)
            {
                double now = _clock.Elapsed.TotalMilliseconds;
                _buffer.Add(new TimedSample { ReceivedMs = now, State = state });
                if (_buffer.Count > 30)
                {
                    _buffer.RemoveRange(0, _buffer.Count - 30);
                }
            }
        }

        public FlightTelemetry GetLatestRaw()
        {
            lock (_lock) { return _buffer.Count > 0 ? _buffer[_buffer.Count - 1].State : null; }
        }

        public bool TrySample(out FlightTelemetry result)
        {
            lock (_lock)
            {
                if (_buffer.Count == 0) { result = null; return false; }
                if (_buffer.Count == 1) { result = _buffer[0].State; return true; }

                double renderTime = _clock.Elapsed.TotalMilliseconds - InterpolationDelayMs;

                while (_buffer.Count > 2 && _buffer[1].ReceivedMs <= renderTime)
                {
                    _buffer.RemoveAt(0);
                }

                var a = _buffer[0];
                var b = _buffer[1];

                // Teleporte automatico por distancia, altitude ou inversao brusca
                if (Math.Abs(b.State.Lat - a.State.Lat) > 0.03 ||
                    Math.Abs(b.State.Lon - a.State.Lon) > 0.03 ||
                    Math.Abs(b.State.Alt - a.State.Alt) > 1200.0)
                {
                    result = b.State;
                    return true;
                }

                double span = b.ReceivedMs - a.ReceivedMs;
                double t = span > 1.0 ? (renderTime - a.ReceivedMs) / span : 1.0;
                if (t < 0.0) t = 0.0;
                if (t > 1.25) t = 1.25;

                result = LerpState(a.State, b.State, t);
                return true;
            }
        }

        private static double Lerp(double a, double b, double t) => a + (b - a) * t;

        private static double LerpAngleDeg(double a, double b, double t)
        {
            double diff = ((b - a + 540.0) % 360.0) - 180.0;
            return a + diff * t;
        }

        private static FlightTelemetry LerpState(FlightTelemetry a, FlightTelemetry b, double t)
        {
            double c = t > 1.0 ? 1.0 : t;
            return new FlightTelemetry
            {
                Lat = Lerp(a.Lat, b.Lat, t),
                Lon = Lerp(a.Lon, b.Lon, t),
                Alt = Lerp(a.Alt, b.Alt, t),
                Pitch = LerpAngleDeg(a.Pitch, b.Pitch, c),
                Bank = LerpAngleDeg(a.Bank, b.Bank, c),
                Hdg = (LerpAngleDeg(a.Hdg, b.Hdg, c) + 360.0) % 360.0,
                Vx = Lerp(a.Vx, b.Vx, c),
                Vy = Lerp(a.Vy, b.Vy, c),
                Vz = Lerp(a.Vz, b.Vz, c),
                Rx = Lerp(a.Rx, b.Rx, c),
                Ry = Lerp(a.Ry, b.Ry, c),
                Rz = Lerp(a.Rz, b.Rz, c),

                Elv = Lerp(a.Elv, b.Elv, c),
                Ail = Lerp(a.Ail, b.Ail, c),
                Rud = Lerp(a.Rud, b.Rud, c),
                Trim = Lerp(a.Trim, b.Trim, c),
                Thr1 = Lerp(a.Thr1, b.Thr1, c),
                Thr2 = Lerp(a.Thr2, b.Thr2, c),
                Thr3 = Lerp(a.Thr3, b.Thr3, c),
                Thr4 = Lerp(a.Thr4, b.Thr4, c),
                Prop1 = Lerp(a.Prop1, b.Prop1, c),
                Prop2 = Lerp(a.Prop2, b.Prop2, c),
                Prop3 = Lerp(a.Prop3, b.Prop3, c),
                Prop4 = Lerp(a.Prop4, b.Prop4, c),
                Mix1 = Lerp(a.Mix1, b.Mix1, c),
                Mix2 = Lerp(a.Mix2, b.Mix2, c),
                Mix3 = Lerp(a.Mix3, b.Mix3, c),
                Mix4 = Lerp(a.Mix4, b.Mix4, c),

                Title = b.Title,
                Ts = b.Ts
            };
        }
    }
}
