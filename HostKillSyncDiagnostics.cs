using System;
using System.Threading;

namespace HawCore;

// Bounded, identity-free counters and rate-limited diagnostics for handshake / health.batch / kill
// receive paths. Message strings never contain sender IDs, round IDs or player data.
internal static class HawNetDiagnostics
{
    private const int MaxLogLines = 40;
    private const double MinLogIntervalSeconds = 10.0;
    private static readonly object Gate = new();
    private static int emitted;
    private static double lastEmittedAt = double.NegativeInfinity;

    public static int HandshakeHelloSent;
    public static int HandshakeHelloReceived;
    public static int HandshakeAckAccepted;
    public static int HandshakeReadyAccepted;
    public static int HandshakeIgnored;
    public static int HandshakeRejected;
    public static int HandshakeTimedOut;
    public static int HealthReceived;
    public static int HealthAccepted;
    public static int HealthRejected;
    public static int HealthDuplicate;
    public static int KillReceived;
    public static int KillAccepted;
    public static int KillRejected;
    public static int KillDuplicate;

    public static int Count(ref int counter) => Volatile.Read(ref counter);

    public static void Increment(ref int counter) => Interlocked.Increment(ref counter);

    public static void Log(string message, Action<string>? sink)
    {
        if (sink == null || string.IsNullOrEmpty(message)) return;
        var now = StopwatchSeconds();
        bool write;
        lock (Gate)
        {
            if (emitted >= MaxLogLines || now - lastEmittedAt < MinLogIntervalSeconds)
            {
                write = false;
            }
            else
            {
                emitted++;
                lastEmittedAt = now;
                write = true;
            }
        }
        if (write)
        {
            try { sink("[HawCore] " + message); } catch { }
        }
    }

    private static double StopwatchSeconds() =>
        System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;

    // Test-only: clears rate limiting and counters so isolated runs can assert exact deltas.
    internal static void ResetForTest()
    {
        HandshakeHelloSent = 0;
        HandshakeHelloReceived = 0;
        HandshakeAckAccepted = 0;
        HandshakeReadyAccepted = 0;
        HandshakeIgnored = 0;
        HandshakeRejected = 0;
        HandshakeTimedOut = 0;
        HealthReceived = 0;
        HealthAccepted = 0;
        HealthRejected = 0;
        HealthDuplicate = 0;
        KillReceived = 0;
        KillAccepted = 0;
        KillRejected = 0;
        KillDuplicate = 0;
        lock (Gate)
        {
            emitted = 0;
            lastEmittedAt = double.NegativeInfinity;
        }
    }
}
