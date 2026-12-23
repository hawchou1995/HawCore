using System;
using System.Globalization;

namespace HawChow.EquipmentTimers.Timers;

internal enum StationKind { Ammo, Medical, Tool }

internal readonly record struct StationSnapshot(StationKind Kind, bool Enabled, int Current, int Capacity,
    float ConfiguredCooldown, float CooldownSignal, float HostRemaining, float PrimaryCap, float SecondaryCap = float.NaN);

internal readonly record struct StationView(string Count, string Status, string Cap)
{
    internal bool Visible => Count != null;

    internal string Line(StationKind kind)
    {
        if (!Visible) return null;
        string title = kind == StationKind.Ammo ? "AMMO" : kind == StationKind.Medical ? "MED" : "TOOL";
        string use = string.IsNullOrEmpty(Status) ? Count : Count + " " + Status;
        return string.IsNullOrEmpty(Cap) ? title + " · " + use : title + " · " + use + " · " + Cap;
    }
}

internal struct StationStatus
{
    private const float MaxSampleGap = 1f;
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private bool _sampled, _host, _available;
    private float _lastTime, _signal;
    private double _end;

    internal static bool ObservationExpired(float last, float now) => now < last || now - last > MaxSampleGap;

    internal StationView Observe(StationSnapshot sample, bool isHost, float now)
    {
        if (!sample.Enabled || !float.IsFinite(now) || sample.Capacity <= 0 || sample.Current < 0 || sample.Current > sample.Capacity)
        {
            this = default;
            return default;
        }

        if (_sampled && (_host != isHost || ObservationExpired(_lastTime, now)))
            this = default;

        bool unlimited = sample.Capacity == int.MaxValue;
        bool available = sample.Current > 0 || unlimited;
        bool oneShot = float.IsFinite(sample.ConfiguredCooldown)
            && (sample.ConfiguredCooldown <= 0f || sample.ConfiguredCooldown == 100000f || sample.ConfiguredCooldown == 1000000f);
        bool running = !available && !oneShot && Positive(sample.CooldownSignal);
        string status = string.Empty;
        if (!available)
        {
            status = oneShot ? "EMPTY" : "CD";
            if (running && isHost && Positive(sample.HostRemaining))
                status = "CD " + FormatTime(sample.HostRemaining);
            else if (running && !isHost)
            {
                // The providers replicate the duration, not a start tick or elapsed time. Only the observed edge can arm an estimate.
                if (_sampled && _available)
                {
                    _signal = sample.CooldownSignal;
                    _end = (double)now + _signal;
                }
                else if (sample.CooldownSignal != _signal)
                    _end = 0d;
                if (_end > now)
                    status = "CD ~" + FormatTime(_end - now);
            }
        }
        if (!running || isHost) _end = 0d;
        _sampled = true;
        _available = available;
        _lastTime = now;
        _host = isHost;

        string count = unlimited ? "∞" : sample.Current.ToString(Invariant) + "/" + sample.Capacity.ToString(Invariant);
        return new StationView(count, status, FormatCap(sample));
    }

    private static bool Positive(float value) => float.IsFinite(value) && value > 0f;

    private static string FormatCap(StationSnapshot sample)
    {
        string primary = Percent(sample.PrimaryCap);
        string secondary = sample.Kind == StationKind.Ammo ? Percent(sample.SecondaryCap) : null;
        if (sample.Kind != StationKind.Ammo || (primary != null && primary == secondary))
            return primary == null ? string.Empty : "MAX " + primary;
        if (primary == null) return secondary == null ? string.Empty : "SEC " + secondary;
        return secondary == null ? "PRI " + primary : "PRI " + primary + " / SEC " + secondary;
    }

    private static string Percent(float value) => float.IsFinite(value) && value >= 0f
        ? ((double)value * 100d).ToString("0.#", Invariant) + "%" : null;

    private static string FormatTime(double remaining)
    {
        double whole = Math.Ceiling(remaining);
        return (whole / 60d < 1d ? "0" : Math.Floor(whole / 60d).ToString("0", Invariant))
            + ":" + (whole % 60d).ToString("00", Invariant);
    }
}
